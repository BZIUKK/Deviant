using System.Security.Cryptography;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Narrative;

namespace Deviant.Browser;

/// <summary>One exact retained cutscene selection. Candidate eligibility is not actual pose qualification.</summary>
public sealed class CinematicSequenceRequest
{
    public CinematicCutsceneEntry Entry { get; }
    public IReadOnlyList<AuthoredCinematicClipRequest> Candidates { get; }
    private CinematicSequenceRequest(CinematicCutsceneEntry entry,IReadOnlyList<AuthoredCinematicClipRequest> candidates){Entry=entry;Candidates=candidates;}
    public static bool CanAttempt(CinematicCutsceneEntry entry,CinematicRegistryRoleIndex registry,CinematicRigCompatibilityIndex compatibility)=>
        entry.Complete&&entry.QualifiedActions<=512&&entry.ExactIndexedAnimations.Count==entry.QualifiedAnimationActions&&
        entry.ExactIndexedAnimations.Where(a=>AuthoredCinematicClipRequest.CanAttempt(registry.ForAction(a),compatibility.ForAction(a,registry))).Select(a=>a.Keys.Primary).Distinct().Take(2).Count()==2;
    public static CinematicSequenceRequest Create(ArchiveSnapshot source,MovieCinematicBulkIndex cinematic,CinematicRegistryRoleIndex registry,CinematicRigCompatibilityIndex compatibility,CinematicCutsceneEntry entry)
    {
        if(!cinematic.Cutscenes.Any(e=>ReferenceEquals(e,entry))||!CanAttempt(entry,registry,compatibility))throw new InvalidDataException("Two exact stored character roles are not available in this cutscene.");
        var candidates=entry.ExactIndexedAnimations.Where(a=>AuthoredCinematicClipRequest.CanAttempt(registry.ForAction(a),compatibility.ForAction(a,registry)))
            .Select(a=>AuthoredCinematicClipRequest.Create(source,cinematic,registry,compatibility,a,true,entry)).ToArray();
        return new(entry,Array.AsReadOnly(candidates));
    }
}

/// <summary>Two isolated authored character poses within one exact common action interval; not scene placement.</summary>
public sealed class CinematicSequenceSession : IDisposable
{
    public sealed class Actor : IDisposable
    {
        public AuthoredCinematicClipRequest Request {get;}
        public RenderAssetSnapshot Model {get;}
        public CompatibleArchiveClipSession Clip {get;}
        public AuthoredCinematicSegment Segment {get;}
        internal Actor(AuthoredCinematicClipRequest request,RenderAssetSnapshot model,CompatibleArchiveClipSession clip,AuthoredCinematicSegment segment)
        {Request=request;Model=model;Clip=clip;Segment=segment;}
        public string Label=>Request.Role.DeclarationLabel??Request.Action.RoleName;
        public void Dispose(){Clip.Dispose();Model.Dispose();}
    }
    public sealed class Frame : IDisposable
    {
        public double TimelineSeconds {get;}
        public IReadOnlyList<float> SourceSeconds {get;}
        public IReadOnlyList<ModelAnimationFrame> Poses {get;}
        public CinematicTimelinePreview.Frame? Timeline {get;}
        public CinematicTimelinePreview.StoredFrame? Stored {get;}
        public bool HasQualifiedActors=>Poses.Count==2;
        internal Frame(double time,float[] source,ModelAnimationFrame[] poses,CinematicTimelinePreview.Frame? timeline,CinematicTimelinePreview.StoredFrame? stored)
        {TimelineSeconds=time;SourceSeconds=Array.AsReadOnly(source);Poses=Array.AsReadOnly(poses);Timeline=timeline;Stored=stored;}
        public void Dispose(){foreach(var pose in Poses)pose.Dispose();}
    }
    public IReadOnlyList<Actor> Actors {get;}
    public string Name {get;}
    public double Start {get;}
    public double End {get;}
    public double Duration=>End-Start;
    public double KnownStart=>timeline?.KnownStart??Start;
    public double KnownEnd=>timeline?.KnownEnd??End;
    public double KnownDuration=>KnownEnd-KnownStart;
    public bool HasStoredClock=>timeline is not null;
    public int UnspecifiedEnds=>timeline?.UnspecifiedEnds??0;
    private readonly CinematicTimelinePreview? timeline;
    private IDisposable? retention;
    private CinematicSequenceSession(string name,Actor[] actors,double start,double end,CinematicTimelinePreview? timeline,IDisposable retention)
    {Name=name;Actors=Array.AsReadOnly(actors);Start=start;End=end;this.timeline=timeline;this.retention=retention;}
    public static async Task<CinematicSequenceSession> OpenAsync(ArchiveSnapshot source,CinematicSequenceRequest request,ICatalogReferenceProvider provider,NativeModelSession models,AssetMemoryBudget budget,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();var entry=request.Entry;var revision=new SourceRevision(source.IndexContentId,source.PhysicalSourceStamp);
        if(entry.Revision!=revision||!ReferenceEquals(provider.SharedMemoryBudget,budget)||!ReferenceEquals(models.MemoryBudget,budget)||provider.Revision!=revision||models.Revision!=revision||entry.ExactIndexedAnimations.Count!=entry.QualifiedAnimationActions)
            throw new InvalidDataException("Sequence source or budget mismatch.");
        var row=source.Records[(int)entry.Script.Ordinal];if(row.Type!=4288||row.StoredSize>MovieTimelineReader.MaximumBulkInputBytes||entry.TrailerStart>row.StoredSize||entry.ListEnd>entry.TrailerStart)throw new InvalidDataException("Selected sequence extent unavailable.");
        (AuthoredCinematicClipRequest Request,AuthoredCinematicSegmentSpec Spec)[] candidates;
        using(var pin=ArchiveSourceSession.Acquire(source,(size,category)=>budget.Reserve(size,category)))
        using(var scratch=budget.Reserve(checked(row.StoredSize*4+16L*1024*1024),"sequence exact list proof"))
        {
            var bytes=await new ArchiveResourceResolver(source).ReadAsync(entry.Script,0,checked((int)row.StoredSize),token).ConfigureAwait(false);
            if(Hash(bytes)!=entry.ScriptSha256||Hash(bytes.AsSpan(entry.TrailerStart))!=entry.TrailerSha256)throw new InvalidDataException("Sequence script proof changed.");
            var doc=new MovieTimelineReader().DecodePrefix(row.Type,bytes,entry.ListStart,entry.ListEnd,token);
            if(!doc.Complete||doc.ListSha256!=entry.ListSha256||doc.ListEnd!=entry.ListEnd||doc.Actions.Count!=entry.QualifiedActions)throw new InvalidDataException("Sequence list proof changed.");
            var selected=new List<(AuthoredCinematicClipRequest,AuthoredCinematicSegmentSpec)>();
            foreach(var candidate in request.Candidates)
            {
                token.ThrowIfCancellationRequested();var action=doc.Actions.SingleOrDefault(a=>a.StartOffset==candidate.Action.ActionStart&&a.EndOffset==candidate.Action.ActionEnd&&a.AnimationReference==candidate.Action.RawClip&&a.StoredAliasKeys==candidate.Action.Keys&&Hash(a.EncodedAction.Span)==candidate.Action.ActionSha256);
                if(action is null||AuthoredCinematicSegmentSpec.FromAction(action) is not {} spec)continue;
                // An overlapping other animation on this same primary role is not a uniquely resolved performer state.
                var conflicts=doc.Actions.Where(a=>a.Index!=action.Index&&a.AnimationReference is not null&&a.StoredAliasKeys?.Primary==candidate.Action.Keys.Primary)
                    .Any(a=>a.PhysicalTiming.StartSeconds is not double start||a.PhysicalTiming.EndSeconds is not double end||start<spec.Clock.EndSeconds&&end>spec.Clock.StartSeconds);
                if(!conflicts)selected.Add((candidate,spec));
            }
            candidates=selected.OrderBy(c=>c.Item2.Clock.StartSeconds).ThenBy(c=>c.Item1.Action.ActionStart).ToArray();
        }
        var pairs=(from a in candidates from b in candidates where a.Request.Action.ActionStart<b.Request.Action.ActionStart&&a.Request.Action.Keys.Primary!=b.Request.Action.Keys.Primary&&a.Request.Role.ObjectGuid!=b.Request.Role.ObjectGuid
            let start=Math.Max(a.Spec.Clock.StartSeconds!.Value,b.Spec.Clock.StartSeconds!.Value)
            let end=Math.Min(a.Spec.Clock.EndSeconds!.Value,b.Spec.Clock.EndSeconds!.Value)
            where end>start select (a,b,start,end)).OrderBy(p=>p.start).ThenBy(p=>p.a.Request.Action.ActionStart).ThenBy(p=>p.b.Request.Action.ActionStart).Take(4).ToArray();
        if(pairs.Length==0)throw new InvalidDataException("No two distinct exact character roles have an unambiguous common stored interval.");
        var retention=budget.Reserve(16*1024,"two-actor cutscene session metadata");
        try
        {
            string? failure=null;
            foreach(var pair in pairs)
            {
                Actor? first=null,second=null;CinematicTimelinePreview? timeline=null;
                try
                {
                    first=await OpenActorAsync(source,pair.a.Request,provider,models,budget,token).ConfigureAwait(false);
                    second=await OpenActorAsync(source,pair.b.Request,provider,models,budget,token).ConfigureAwait(false);
                    var start=Math.Max(first.Segment.TimelineStart,second.Segment.TimelineStart);var end=Math.Min(first.Segment.TimelineEnd,second.Segment.TimelineEnd);
                    if(start!=pair.start||end!=pair.end)throw new InvalidDataException("Qualified occurrence clocks changed.");
                    timeline=await CinematicTimelinePreview.TryOpenAsync(source,entry,first.Request.Action,budget,token).ConfigureAwait(false);
                    var owned=new CinematicSequenceSession(entry.DisplayName,[first,second],start,end,timeline,retention);
                    // Prove both actual pose frames before returning any session to the renderer.
                    using(var frame=owned.Sample(0,token)){}using(var frame=owned.Sample(owned.Duration*.5,token)){}
                    first=null;second=null;timeline=null;return owned;
                }
                catch(Exception e) when(e is InvalidDataException or IOException){failure=e.Message;}
                finally{timeline?.Dispose();second?.Dispose();first?.Dispose();}
            }
            throw new InvalidDataException("No two compatible overlapping actor poses qualified in the bounded candidates. "+failure);
        }
        catch{retention.Dispose();throw;}
    }
    private static async Task<Actor> OpenActorAsync(ArchiveSnapshot source,AuthoredCinematicClipRequest request,ICatalogReferenceProvider provider,NativeModelSession models,AssetMemoryBudget budget,CancellationToken token)
    {
        var spec=await request.RevalidateAsync(source,budget,token).ConfigureAwait(false)??throw new InvalidDataException("Stored actor interval unavailable.");
        CompatibleArchiveClipSelector selector;
        using(var inline=await NativeInlineAnimationClipSession.OpenAsync(source,request.Clip,request.Action.RawClip.Id,budget,token:token).ConfigureAwait(false))selector=request.Selector with{InlineSha256=inline.Extent.PayloadSha256};
        using var container=await NativeContainerLease.OpenMetadataAsync(source,request.Evidence.Pair.Container,budget,token).ConfigureAwait(false);
        if(Hash(container.Directory.RawDirectory)!=request.Role.Model!.DirectorySha256)throw new InvalidDataException("Exact actor rig directory changed.");
        var frame=container.Directory.FindNative(2013,request.Evidence.Pair.RigId).SingleOrDefault()??throw new InvalidDataException("Exact actor rig unavailable.");
        if(frame.Identity!=request.SourceRig)throw new InvalidDataException("Selected actor rig differs.");
        using var refs=await provider.ReadAsync(request.Catalog,token).ConfigureAwait(false);
        var descriptor=new AssetDescriptor(frame.Identity,request.Revision,"Characters",request.DisplayName,null,AssetAvailability.Available,AssetCompleteness.Partial,AssetCapabilities.Preview,[],container.SourceExtents);
        var binding=new CharacterModelBindingReader().Read(container,descriptor,request.Catalog,refs.Result,new(),token);
        if(binding.Diagnostic is not null||binding.SelectedIdentity!=request.SourceRig||binding.CatalogIdentity!=request.Catalog)throw new InvalidDataException(binding.Diagnostic??"Actor model binding changed.");
        var detail=binding.Lods.FirstOrDefault(l=>l.Selection is not null&&l.Diagnostic is null)??throw new InvalidDataException("Actor mesh detail unavailable.");
        using var rigSession=await NativeSkeletonBindingSession.FromContainerAsync(container,binding,request.Revision,token).ConfigureAwait(false);using var rig=rigSession.AcquireLease();
        RenderAssetSnapshot? model=null;CompatibleArchiveClipSession? clip=null;
        try
        {
            model=await models.LoadSnapshotAsync(container,request.Catalog,[detail.Selection!],token:token,maximumPreviewDimension:128,bindRig:rig).ConfigureAwait(false);
            var mesh=model.Meshes.Values.Single(m=>m.Identity==detail.MeshDataIdentity&&m.GroupIndex==detail.GroupIndex);
            clip=await CompatibleArchiveClipSession.OpenAsync(source,binding,mesh,selector,budget,token).ConfigureAwait(false);
            if(clip.Descriptor.Identity!=request.Clip||clip.Binding.SkeletonIdentity!=request.SourceRig||clip.Selector!=selector)throw new InvalidDataException("Actor motion source differs.");
            var segment=spec.Bind(clip.Binding.Timing)??throw new InvalidDataException("Actor direct motion could not bind its exact occurrence.");
            var result=new Actor(request,model,clip,segment);model=null;clip=null;return result;
        }
        finally{clip?.Dispose();model?.Dispose();}
    }
    public Frame Sample(double elapsed,CancellationToken token=default)
    {
        ObjectDisposedException.ThrowIf(retention is null,this);token.ThrowIfCancellationRequested();
        if(!double.IsFinite(elapsed)||elapsed<0||elapsed>Duration)throw new ArgumentOutOfRangeException(nameof(elapsed));
        return SampleAt(Math.Min(Start+elapsed,Math.BitDecrement(End)),token);
    }
    /// <summary>Whole known stored clock; outside the proven actor interval publish no poses.</summary>
    public Frame SampleStoredClock(double elapsed,CancellationToken token=default)
    {
        ObjectDisposedException.ThrowIf(retention is null,this);token.ThrowIfCancellationRequested();
        if(!double.IsFinite(elapsed)||elapsed<0||elapsed>KnownDuration)throw new ArgumentOutOfRangeException(nameof(elapsed));
        double actorStart=Start-KnownStart,actorEnd=End-KnownStart;
        double time=elapsed==actorStart?Start:elapsed==actorEnd?End:elapsed==KnownDuration?KnownEnd:Math.Clamp(KnownStart+elapsed,KnownStart,KnownEnd);
        if(elapsed>=actorStart&&elapsed<actorEnd)return SampleAt(Math.Clamp(time,Start,Math.BitDecrement(End)),token);
        foreach(var actor in Actors){token.ThrowIfCancellationRequested();actor.Clip.EnsureUnchanged();}
        var stored=timeline?.SampleStored(time);token.ThrowIfCancellationRequested();
        return new(time,[],[],null,stored);
    }
    private Frame SampleAt(double time,CancellationToken token)
    {
        var poses=new List<ModelAnimationFrame>();var times=new List<float>();
        try
        {
            foreach(var actor in Actors){token.ThrowIfCancellationRequested();actor.Clip.EnsureUnchanged();var local=actor.Segment.SourceSeconds(time-actor.Segment.TimelineStart);times.Add(local);poses.Add(actor.Clip.CreateFrame(local,true,token));}
            token.ThrowIfCancellationRequested();foreach(var actor in Actors)actor.Clip.EnsureUnchanged();
            return new(time,times.ToArray(),poses.ToArray(),timeline?.Sample(Actors[0].Segment,time-Actors[0].Segment.TimelineStart),timeline?.SampleStored(time));
        }
        catch{foreach(var pose in poses)pose.Dispose();throw;}
    }
    private static string Hash(ReadOnlySpan<byte> bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    public void Dispose(){if(Interlocked.Exchange(ref retention,null) is not {} lease)return;try{timeline?.Dispose();foreach(var actor in Actors)actor.Dispose();}finally{lease.Dispose();}}
}