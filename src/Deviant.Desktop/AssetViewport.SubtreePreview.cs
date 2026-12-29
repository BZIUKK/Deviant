using System.IO;
using System.Numerics;
using System.Windows;
using Deviant.Assets;
using Deviant.Browser;
using HelixToolkit.SharpDX;
using HelixToolkit.Wpf.SharpDX;

namespace Deviant.Desktop;

/// <summary>All staged resources are acquired before publication. A synchronous setter failure restores every
/// participant, including the failing one, and verifies the rollback before the host may resume.</summary>
internal static class SceneSubtreePublication
{
    internal static IDisposable[] ReserveAll(Func<IDisposable>[] factories)
    {
        var leases=new List<IDisposable>(factories.Length);
        try{foreach(var factory in factories)leases.Add(factory());return leases.ToArray();}
        catch{for(int i=leases.Count-1;i>=0;i--)leases[i].Dispose();throw;}
    }
    internal static void PublishAll(Action[] apply,Action[] restore,Func<bool> verifyNew,Func<bool> verifyOld)
    {
        if(apply.Length!=restore.Length)throw new ArgumentException("Publication participant mismatch.");
        try
        {
            foreach(var set in apply)set();
            if(!verifyNew())throw new InvalidOperationException("Published subtree preimage/readback mismatch.");
        }
        catch(Exception error)
        {
            bool reliable=true;
            for(int i=restore.Length-1;i>=0;i--)try{restore[i]();}catch{reliable=false;}
            try{reliable&=verifyOld();}catch{reliable=false;}
            throw new SubtreePublicationException(reliable,error);
        }
    }
}
internal sealed class SubtreePublicationException(bool rollbackVerified,Exception inner):
    InvalidOperationException(rollbackVerified?"Subtree publication failed; originals restored.":"Subtree publication rollback could not be verified.",inner)
{internal bool RollbackVerified{get;}=rollbackVerified;}

public partial class AssetViewport
{
    private SceneSubtreePreviewPlan? activeSubtreePreview;
    internal bool HasTemporaryPreview=>previewOccurrenceKey is not null||activeSubtreePreview is not null;
    internal SceneSubtreePreviewPlan? ActiveSubtreePreview=>activeSubtreePreview;
    private const long MaximumSubtreeStagedBytes=16L*1024*1024;
    private sealed record SubtreePart(int Index,Part Before,Part After,Matrix4x4[] OldMatrices,Matrix4x4[] NewMatrices,Guid[] VisibleIds,InstanceParameter[] Parameters);

    /// <summary>Internal only: no command, native writes, or UI enablement. After publication the operation
    /// is not cancellable; a real completed frame or full retirement must settle the transaction.</summary>
    internal async Task SetSubtreePreviewAsync(RenderAssetSnapshot source,SceneSubtreePreviewPlan plan,bool reset,CancellationToken token)
    {
        Dispatcher.VerifyAccess();token.ThrowIfCancellationRequested();
        if(!await loadGate.WaitAsync(0,token))throw new InvalidOperationException("Finish current viewport processing before previewing a subtree.");
        IDisposable[] admissions=[];var staged=new List<SubtreePart>();IRenderHost? host=null;bool paused=false,published=false;
        EventHandler? rendered=null;Func<bool>? verifyRestored=null;
        var oldPlan=activeSubtreePreview;var current=generation;var owner=service;
        bool MaterialIdle()=>!materialResidencyRunning&&Volatile.Read(ref materialResidencyDirty)==0&&Volatile.Read(ref materialFramesPending)==0&&cameraPriorityTimer?.IsEnabled!=true;
        try
        {
            if(disposed||owner is null||!MaterialIdle()||renderException is not null||!ReferenceEquals(snapshot,source)||
                !ReferenceEquals(materialResidencySource,source)||materialDeviceGeneration!=owner.DeviceGeneration||
                previewOccurrenceKey is not null||(reset?!ReferenceEquals(oldPlan,plan):oldPlan is not null)||
                !SceneSubtreePreviewPlanner.IsCurrent(plan,source,source.Revision,token))
                throw new InvalidOperationException("Exact current subtree preview source unavailable; reset the previous preview first.");
            if(plan.Entries.All(e=>e.BeforeWorld==e.AfterWorld&&e.BeforeBounds==e.AfterBounds))return;
            using var held=source.AcquireLease();
            var device=owner.DeviceGeneration;
            host=RenderView.RenderHost;
            bool HostCurrent()=>!disposed&&renderException is null&&generation==current&&ReferenceEquals(snapshot,source)&&
                ReferenceEquals(materialResidencySource,source)&&ReferenceEquals(service,owner)&&owner.DeviceGeneration==device&&
                ReferenceEquals(RenderView.RenderHost,host)&&RenderView.IsLoaded&&RenderView.IsVisible&&
                !RenderView.EnableSwapChainRendering&&ReferenceEquals(FindCanvas(RenderView)?.RenderHost,host);
            if(host is null||!HostCurrent()||deferredHost is not null||!host.IsRendering||host.IsBusy||host.RenderContext is not {} context)
                throw new InvalidOperationException("An idle, visible exact DPFCanvas host is required for a subtree preview.");
            var priorStamp=context.TimeStamp;
            var originals=new Dictionary<string,RenderOccurrence>(StringComparer.Ordinal);
            var replacements=new Dictionary<string,RenderOccurrence>(StringComparer.Ordinal);
            foreach(var entry in plan.Entries)
            {
                token.ThrowIfCancellationRequested();
                if(!occurrences.TryGetValue(entry.Key,out var row)||row.Entity!=entry.Entity||row.Node!=entry.Node||
                    row.GeometryKey!=entry.GeometryKey||!row.InstancePath.SequenceEqual(entry.InstancePath)||!row.SourceVisibilityKnown||
                    !row.SourceVisible||!visibility.IsVisible(row.Key)||row.World!=(reset?entry.AfterWorld:entry.BeforeWorld)||
                    row.WorldBounds!=(reset?entry.AfterBounds:entry.BeforeBounds))
                    throw new InvalidOperationException("A selected subtree occurrence is no longer exactly resident and visible.");
                originals.Add(row.Key,row);replacements.Add(row.Key,row with{World=reset?entry.BeforeWorld:entry.AfterWorld,
                    WorldBounds=reset?entry.BeforeBounds:entry.AfterBounds});
            }
            long totalCpu=0,totalGpu=0;
            var candidateParts=new List<(int Index,Part Part)>();
            foreach(var group in plan.Entries.GroupBy(e=>e.GeometryKey))
            {
                token.ThrowIfCancellationRequested();
                if(!source.Meshes.TryGetValue(group.Key,out var mesh))throw new InvalidOperationException("Exact subtree geometry unavailable.");
                var expected=mesh.Geometry.Primitives.SelectMany(p=>(p.Submeshes.Count>0?p.Submeshes:[new GeometrySubmesh(p.Key,0,p.Indices.Count,[])])
                    .Select(s=>(Primitive:p.Key,Submesh:s.Key,s.FirstIndex,s.IndexCount))).OrderBy(x=>x.Primitive).ThenBy(x=>x.Submesh).ThenBy(x=>x.FirstIndex).ThenBy(x=>x.IndexCount).ToArray();
                var matching=parts.Select((part,i)=>(Part:part,Index:i)).Where(p=>p.Part.GeometryKey==group.Key).ToArray();
                var actual=matching.Select(p=>(p.Part.PrimitiveKey,p.Part.Submesh?.Key??"",p.Part.Submesh?.FirstIndex??-1,p.Part.Submesh?.IndexCount??-1))
                    .OrderBy(x=>x.PrimitiveKey).ThenBy(x=>x.Item2).ThenBy(x=>x.Item3).ThenBy(x=>x.Item4).ToArray();
                if(expected.Length==0||!expected.SequenceEqual(actual))
                    throw new InvalidOperationException("Not every exact subtree primitive/submesh is resident.");
                var groupKeys=group.Select(e=>e.Key).ToHashSet(StringComparer.Ordinal);
                foreach(var item in matching)
                {
                    token.ThrowIfCancellationRequested();var part=item.Part;
                    if(part.Model.Visibility!=Visibility.Visible||!IsLayerVisible(part)||part.MaterialLease is not {SuppressCoverage:false,IsUnavailable:false}||
                        !part.Model.IsHitTestVisible||part.Occurrences.Count!=part.Identifiers.Count||
                        groupKeys.Any(key=>part.Occurrences.Count(r=>r.Key==key)!=1))
                        throw new InvalidOperationException("A selected subtree part has hidden, suppressed or missing coverage.");
                    totalCpu=checked(totalCpu+part.Occurrences.Count*384L);totalGpu=checked(totalGpu+part.Occurrences.Count*104L);
                    if(totalCpu+totalGpu>MaximumSubtreeStagedBytes)throw new InvalidOperationException("Subtree staged instance allocation cap.");
                    candidateParts.Add((item.Index,part));
                }
            }
            if(candidateParts.Count==0)throw new InvalidOperationException("No exact subtree render parts.");
            owner.EnsureResourceAdmission(source.MemoryBudget,totalCpu,totalGpu);
            admissions=SceneSubtreePublication.ReserveAll(candidateParts.Select(item=>(Func<IDisposable>)(()=>
            {
                long cpuBytes=checked(item.Part.Occurrences.Count*384L),gpuBytes=checked(item.Part.Occurrences.Count*104L);
                var cpu=source.MemoryBudget.Reserve(cpuBytes,"subtree instance upload copies");
                try{return new StreamedInstanceAllocation(this,item.Part.Model,cpu,owner.ReserveGpu(gpuBytes,"subtree instance buffers"),cpuBytes+gpuBytes);}
                catch{cpu.Dispose();throw;}
            })).ToArray());
            // All staged CPU/GPU allocations are now admitted; no arrays are built before this point.
            foreach(var item in candidateParts)
            {
                    token.ThrowIfCancellationRequested();var part=item.Part;
                    var old=part.Model.Instances?.ToArray()??throw new InvalidOperationException("Subtree instance matrices unavailable.");
                    var ids=part.Model.InstanceIdentifiers?.ToArray()??throw new InvalidOperationException("Subtree instance IDs unavailable.");
                    var parameters=part.Model.InstanceParamArray?.ToArray()??throw new InvalidOperationException("Subtree instance tint parameters unavailable.");
                    var visible=Enumerable.Range(0,part.Occurrences.Count).Where(i=>visibility.IsVisible(part.Occurrences[i].Key)).ToArray();
                    if(old.Length!=visible.Length||ids.Length!=visible.Length||parameters.Length!=visible.Length)
                        throw new InvalidOperationException("Subtree visible instance table changed.");
                    for(int i=0;i<visible.Length;i++)
                    {
                        int j=visible[i];var row=part.Occurrences[j];
                        if(ids[i]!=part.Identifiers[j]||!instanceKeys.TryGetValue(ids[i],out var key)||key!=row.Key||
                            !occurrences.TryGetValue(row.Key,out var live)||live.World!=row.World||live.WorldBounds!=row.WorldBounds||
                            old[i]!=ViewportGeometry.NativeMatrix(row.World))
                            throw new InvalidOperationException("Subtree existing instance preimage/GUID mismatch.");
                    }
                    var afterRows=part.Occurrences.Select(row=>replacements.GetValueOrDefault(row.Key)??row).ToArray();
                    var after=part with{Occurrences=afterRows};
                    var next=visible.Select(i=>ViewportGeometry.NativeMatrix(afterRows[i].World)).ToArray();
                    staged.Add(new(item.Index,part,after,old,next,ids,parameters));
            }
            leases.EnsureCapacity(leases.Count+staged.Count);streamedInstanceAllocations.EnsureCapacity(streamedInstanceAllocations.Count+staged.Count);
            token.ThrowIfCancellationRequested();
            if(!HostCurrent()||!MaterialIdle()||deferredHost is not null||!host.IsRendering||host.IsBusy)throw new InvalidOperationException("Subtree host changed before publication.");
            var completion=new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
            rendered=(_,_)=>
            {
                try
                {
                    if(!Dispatcher.CheckAccess()||!HostCurrent()||host.RenderContext is not {} frame||frame.TimeStamp<=priorStamp)
                        throw new InvalidOperationException("No exact newer subtree render frame.");
                    completion.TrySetResult(frame.TimeStamp);
                }
                catch(Exception error){completion.TrySetException(error);}
            };
            var apply=staged.Select(update=>(Action)(()=>update.Before.Model.Instances=update.NewMatrices)).ToList();
            var restore=staged.Select(update=>(Action)(()=>update.Before.Model.Instances=update.OldMatrices)).ToList();
            apply.Add(()=>{foreach(var row in replacements)occurrences[row.Key]=row.Value;foreach(var update in staged)parts[update.Index]=update.After;activeSubtreePreview=reset?null:plan;});
            restore.Add(()=>{foreach(var row in originals)occurrences[row.Key]=row.Value;foreach(var update in staged)parts[update.Index]=update.Before;activeSubtreePreview=oldPlan;});
            bool Verify(bool after)
            {
                var rows=after?replacements:originals;
                return HostCurrent()&&staged.All(u=>ReferenceEquals(parts[u.Index],after?u.After:u.Before)&&
                    u.Before.Model.Instances!.SequenceEqual(after?u.NewMatrices:u.OldMatrices)&&u.Before.Model.InstanceIdentifiers!.SequenceEqual(u.VisibleIds)&&
                    u.Before.Model.InstanceParamArray!.SequenceEqual(u.Parameters)&&u.Before.Model.Visibility==Visibility.Visible&&
                    u.Before.Model.IsHitTestVisible&&ReferenceEquals(u.Before.Model.Material,u.Before.MaterialLease!.Material))&&
                    rows.All(r=>ReferenceEquals(occurrences.GetValueOrDefault(r.Key),r.Value))&&
                    ReferenceEquals(activeSubtreePreview,after?(reset?null:plan):oldPlan);
            }
            verifyRestored=()=>Verify(false);
            using(Dispatcher.DisableProcessing())
            {
                paused=true;host.IsRendering=false;
                if(!HostCurrent()||!MaterialIdle()||deferredHost is not null||host.IsRendering||host.IsBusy)throw new InvalidOperationException("Subtree render host pause did not establish an idle fence.");
                SceneSubtreePublication.PublishAll(apply.ToArray(),restore.ToArray(),()=>Verify(true),()=>Verify(false));
                published=true;
                RenderView.OnRendered+=rendered;
                paused=false;host.IsRendering=true;
            }
            // Cancellation after publication never aborts half of a committed transaction.
            RenderView.InvalidateRender();var elapsed=System.Diagnostics.Stopwatch.StartNew();
            while(!completion.Task.IsCompleted)
            {
                if(!HostCurrent()||elapsed.Elapsed>TimeSpan.FromSeconds(5))throw new InvalidOperationException("Subtree frame could not be verified.");
                await Task.Delay(30);RenderView.InvalidateRender();
            }
            await completion.Task;
            if(!HostCurrent()||!Verify(true))throw new InvalidOperationException("Subtree publication changed before frame settlement.");
            var retired=new List<StreamedInstanceAllocation>();
            for(int i=0;i<staged.Count;i++)
            {
                var model=staged[i].Before.Model;var allocation=(StreamedInstanceAllocation)admissions[i];
                if(streamedInstanceAllocations.TryGetValue(model,out var previous))retired.Add(previous);
                streamedInstanceAllocations[model]=allocation;leases.Add(allocation);allocation.Committed=true;
            }
            foreach(var old in retired){old.Dispose();leases.Remove(old);}
            MarkMaterialResidencyDirty();
        }
        catch(Exception error)
        {
            bool uncertain=published||error is SubtreePublicationException{RollbackVerified:false};
            if(error is SubtreePublicationException{RollbackVerified:true})
            {
                // Original model properties alone do not settle the restored upload. Resume only
                // to witness an actual newer owning frame, otherwise retire under the same gate.
                bool restored=false;
                if(paused&&host is not null&&ReferenceEquals(RenderView.RenderHost,host)&&owner is not null&&owner.DeviceGeneration==materialDeviceGeneration&&host.RenderContext is {} oldFrame)
                {
                    var stamp=oldFrame.TimeStamp;var done=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    EventHandler rollback=(_,_)=>done.TrySetResult(Dispatcher.CheckAccess()&&generation==current&&ReferenceEquals(snapshot,source)&&ReferenceEquals(RenderView.RenderHost,host)&&owner.DeviceGeneration==materialDeviceGeneration&&host.RenderContext is {} frame&&frame.TimeStamp>stamp);
                    RenderView.OnRendered+=rollback;
                    try
                    {
                        host.IsRendering=true;paused=false;RenderView.InvalidateRender();var limit=System.Diagnostics.Stopwatch.StartNew();
                        while(!done.Task.IsCompleted&&limit.Elapsed<TimeSpan.FromSeconds(5)){await Task.Delay(30);RenderView.InvalidateRender();}
                        restored=done.Task.IsCompletedSuccessfully&&done.Task.Result&&verifyRestored?.Invoke()==true;
                    }
                    catch{restored=false;}
                    finally{RenderView.OnRendered-=rollback;}
                }
                uncertain=!restored;
            }
            if(uncertain)
            {
                // Never present a potentially partial frame. Retire the own viewport under its gate.
                if(host is not null&&ReferenceEquals(RenderView.RenderHost,host)){host.IsRendering=false;paused=true;}
                ++generation;loadCancellation?.Cancel();
                try
                {
                    ClearScene();
                    if(host is not null&&ReferenceEquals(RenderView.RenderHost,host)&&RenderView.IsVisible&&owner?.DeviceGeneration==materialDeviceGeneration)
                    {host.IsRendering=true;paused=false;}
                }
                finally{renderException=error;StatusText.Text="Subtree preview could not be verified; scene retired.";RenderFailed?.Invoke(this,error);}
            }
            else if(paused&&host is not null&&ReferenceEquals(RenderView.RenderHost,host)&&owner is not null&&owner.DeviceGeneration==materialDeviceGeneration)
            {host.IsRendering=true;paused=false;}
            throw;
        }
        finally
        {
            if(rendered is not null)RenderView.OnRendered-=rendered;
            foreach(var admission in admissions.Cast<StreamedInstanceAllocation>())if(!admission.Committed)admission.Dispose();
            loadGate.Release();
        }
    }
}