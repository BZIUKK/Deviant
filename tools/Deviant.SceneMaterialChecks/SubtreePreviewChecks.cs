using System.IO;
using System.Numerics;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Catalog;
using Deviant.Core;

internal static class SubtreePreviewChecks
{
    public static async Task<int> RunAsync(string index,string scratch)
    {
        try
        {
            SQLitePCL.Batteries_V2.Init();
            using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(4));var token=stop.Token;
            var archive=await new ArchiveReader().OpenAsync(index,cancellationToken:token);
            if(archive.IndexContentId!="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4")
                throw new InvalidOperationException("Unexpected actual archive revision.");
            var budget=new AssetMemoryBudget(2L*1024*1024*1024);
            using var cache=new CacheManager(Path.Combine(scratch,"settings"),new CacheSettings(Path.Combine(scratch,"cache"),256L*1024*1024));
            var aliases=new AliasStore(Path.Combine(scratch,"library"));
            await using var shared=new CatalogReferenceProvider(archive,budget);
            await using var catalogs=new TextureCatalogSession(archive,new(archive.IndexContentId,archive.PhysicalSourceStamp),referenceProvider:shared);
            using var pause=catalogs.PauseBackgroundDiscovery();
            await using var textures=new NativeTextureSession(catalogs);
            await using var scenes=await SceneCatalogSession.OpenAsync(archive,cache,aliases,token:token);
            var models=new NativeModelSession(textures,budget);
            await using var renderer=new SceneRenderSession(archive,models,budget,null);
            int passes=0;
            void Check(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);Console.WriteLine("PASS "+reason);passes++;}
            void Reject(Action action,string reason){try{action();}catch(InvalidDataException){Check(true,reason);return;}catch(ArgumentException){Check(true,reason);return;}throw new InvalidOperationException(reason);}
            var move=new Vector3(.25f,-.125f,.5f);var rotate=new Vector3(5,-7,17);var scale=new Vector3(1.1f,.95f,1.02f);
            int actual=0;
            foreach(long ordinal in new[]{64905L,136772L,2343L})
            {
                token.ThrowIfCancellationRequested();var section=await scenes.LoadAsync(new(archive.IndexContentId,ordinal),token);
                var branch=section.Result.Value!.CatalogInstances.First();
                using var source=await renderer.LoadAsync(new(section,branch.Identity,new(new(-1),new(1)),SceneRenderScope.Scene){AllowLargeData=true,MaximumPreviewDimension=64},token:token);
                Console.WriteLine($"SCENE {ordinal} {section.Descriptor.Label} tested={source.Coverage.TestedOccurrences} included={source.Coverage.IncludedOccurrences} actual={source.Occurrences.Count} hierarchy={source.Hierarchy.Count} issues={string.Join(",",source.Issues.Select(i=>i.Code).Distinct())}");
                await renderer.VerifyResidentAsync(source,token);
                var original=source.Occurrences.ToDictionary(r=>r.Key,r=>(r.World,r.WorldBounds));
                var parentKeys=source.Hierarchy.Where(n=>n.ParentKey is not null).Select(n=>n.ParentKey!).ToHashSet(StringComparer.Ordinal);
                SceneSubtreePreviewPlan? plan=null;var refused=new Dictionary<string,int>();
                foreach(var candidate in source.Hierarchy.Where(n=>parentKeys.Contains(n.Key)).OrderBy(n=>n.Key,StringComparer.Ordinal).Take(512))
                {
                    try
                    {
                        var proposed=SceneSubtreePreviewPlanner.Create(source,source.Revision,candidate.Key,move,rotate,scale,token);
                        if(proposed.Entries.Length>=2){plan=proposed;break;}
                    }
                    catch(InvalidDataException error){refused[error.Message]=refused.GetValueOrDefault(error.Message)+1;}
                }
                if(ordinal==64905)
                {
                    Synthetic(source.Meshes.Values.First(),Check,Reject,token);
                    Check(plan is null&&refused.GetValueOrDefault("Rendered subtree occurrence cap.")>0,"actual CYCLO over-cap parents refused without relaxing limit");
                    Console.WriteLine("CYCLO refused: "+string.Join(" | ",refused.Select(p=>$"{p.Value} {p.Key}")));
                    continue;
                }
                if(plan is null)throw new InvalidOperationException("No verified multi-occurrence actual subtree: "+string.Join(" | ",refused.Select(p=>$"{p.Value} {p.Key}")));
                actual++;
                Console.WriteLine($"SUBTREE {ordinal} selected={plan.SelectedKey}; descendants={plan.Entries.Length}; pivot={plan.SelectedWorld.Translation}; distinctGeometry={plan.Entries.Select(e=>e.GeometryKey).Distinct().Count()}");
                Check(plan.Entries.Length>=2&&plan.Entries.Length<=SceneSubtreePreviewPlanner.MaximumOccurrences&&
                    plan.Entries.All(e=>e.InstancePath.SequenceEqual(plan.InstancePath)),"actual exact bounded same-instance subtree");
                Check(plan.Entries.All(e=>e.BeforeWorld==original[e.Key].World&&e.BeforeBounds==original[e.Key].WorldBounds&&e.AfterWorld==e.BeforeWorld*plan.Delta),"actual single common world delta and exact original reset words");
                var pivot=plan.SelectedWorld.Translation;
                Check(plan.Entries.All(e=>Vector3.Distance(e.AfterWorld.Translation,Independent(e.BeforeWorld.Translation,pivot,move,rotate,scale))<.001f),"independent sequential world pivot/scale/rotation/translation");
                Check(plan.Entries.All(e=>Corners(e.BeforeBounds).All(p=>Inside(Independent(p,pivot,move,rotate,scale),e.AfterBounds,.001f))),"all independently transformed original bounds corners contained");
                Check(source.Occurrences.All(r=>original[r.Key]==(r.World,r.WorldBounds))&&SceneSubtreePreviewPlanner.IsCurrent(plan,source,source.Revision,token),"actual source and unrelated siblings remain bitwise unchanged/current");
                var noOp=SceneSubtreePreviewPlanner.Create(source,source.Revision,plan.SelectedKey,Vector3.Zero,Vector3.Zero,Vector3.One,token);
                Check(noOp.Entries.All(e=>e.BeforeWorld==e.AfterWorld&&e.BeforeBounds==e.AfterBounds),"actual no-op preserves exact original matrices and bounds");
                Check(!SceneSubtreePreviewPlanner.IsCurrent(plan,source,new("foreign","revision"),token),"actual stale revision refused");

            }
            Check(actual==2,"two independently selected real scene subtrees; CPU only");
            Console.WriteLine($"SUBTREE PLAN checks={passes} peak={budget.PeakBytes}; no GPU or native writes");
            return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }

    private static void Synthetic(RenderMesh existing,Action<bool,string> check,Action<Action,string> reject,CancellationToken token)
    {
        var rev=new SourceRevision("fixture","physical");var budget=new AssetMemoryBudget(32L*1024*1024);
        ResourceIdentity Id(int ordinal,uint type,uint id)=>new(rev.IndexContentId,ordinal,$"dc-object/0/{type}/{id}");
        var ownerA=Id(1,2207,1);var ownerB=Id(1,2207,2);var extraOwner=Id(2,2207,3);
        var parent=Id(2,2002,10);var n1=Id(2,2002,11);var n2=Id(2,2002,12);
        var e1=Id(2,2009,101);var e2=Id(2,2009,102);
        var mesh=existing with{Identity=Id(2,2130,1),MaterialsByPrimitive=null};
        string Key(IReadOnlyList<ResourceIdentity> path,ResourceIdentity id)=>string.Join(">",path.Select(p=>p.Key).Append(id.Key));
        var a=new[]{ownerA};var b=new[]{ownerB};var nested=new[]{ownerA,extraOwner};
        var p=Matrix4x4.CreateTranslation(10,0,0);var left=Matrix4x4.CreateTranslation(11,0,0);var right=Matrix4x4.CreateTranslation(12,0,0);
        RenderOccurrence O(ResourceIdentity[] path,ResourceIdentity node,ResourceIdentity entity,Matrix4x4 world)=>
            new(Key(path,entity),entity,node,"fixture",mesh.Key,world,new(world.Translation,world.Translation+Vector3.One),path);
        RenderHierarchyNode N(ResourceIdentity[] path,ResourceIdentity node,ResourceIdentity? parentId,ResourceIdentity? entity,Matrix4x4 world)=>
            new(Key(path,node),parentId is null?null:Key(path,parentId),node,"fixture",Matrix4x4.Identity,world,entity is null?null:Key(path,entity),[]);
        var rows=new[]{O(a,n1,e1,left),O(a,n2,e2,right),O(b,n1,e1,left),O(b,n2,e2,right)};
        var tree=new[]{N(a,parent,null,null,p),N(a,n1,parent,e1,left),N(a,n2,parent,e2,right),
            N(b,parent,null,null,p),N(b,n1,parent,e1,left),N(b,n2,parent,e2,right)};
        RenderAssetSnapshot Snapshot(IReadOnlyList<RenderOccurrence>? o=null,IReadOnlyList<RenderHierarchyNode>? h=null,
            RenderCoverage? coverage=null,IReadOnlyList<RenderIssue>? issues=null,string? incomplete=null,bool omitMesh=false)=>
            new(rev,omitMesh?new Dictionary<string,RenderMesh>():new Dictionary<string,RenderMesh>{{mesh.Key,mesh}},o??rows,
                new Dictionary<ResourceIdentity,RenderMaterial>(),new(new(-50),new(50)),issues??[],h??tree,
                coverage??new((o??rows).Count,(o??rows).Count,0,(o??rows).Count,2,2),[new("fixture",0,64)],budget){IncompletePreviewReason=incomplete};
        SceneSubtreePreviewPlan Create(RenderAssetSnapshot s)=>SceneSubtreePreviewPlanner.Create(s,rev,Key(a,parent),Vector3.Zero,new(0,0,90),Vector3.One,token);
        using var source=Snapshot();var plan=Create(source);
        check(plan.Entries.Length==2&&plan.Entries.All(e=>e.InstancePath.SequenceEqual(a))&&plan.Entries.All(e=>e.GeometryKey==mesh.Key),
            "shared source NODE/mesh in different owner path stays isolated");
        check(Vector3.Distance(plan.Entries.Single(e=>e.Node==n1).AfterWorld.Translation,new(10,1,0))<1e-4f&&
            Vector3.Distance(plan.Entries.Single(e=>e.Node==n2).AfterWorld.Translation,new(10,2,0))<1e-4f,
            "parent pivot rotates both descendants together, not each leaf origin");
        check(rows[2].World==left&&rows[3].World==right&&SceneSubtreePreviewPlanner.IsCurrent(plan,source,rev,token),"shared mesh sibling original and exact source unchanged");
        using var clone=Snapshot();check(!SceneSubtreePreviewPlanner.IsCurrent(plan,clone,rev,token),"same-revision foreign snapshot refused");
        var original=rows[0];rows[0]=original with{World=Matrix4x4.CreateTranslation(111,0,0)};
        check(!SceneSubtreePreviewPlanner.IsCurrent(plan,source,rev,token),"mutated current source rows refused");rows[0]=original;
        check(SceneSubtreePreviewPlanner.IsCurrent(plan,source,rev,token),"exact restored preimage revalidates");
        using(var invalid=Snapshot(rows.Where(r=>r.Key!=rows[1].Key).ToArray()))reject(()=>Create(invalid),"missing descendant occurrence refused");
        using(var invalid=Snapshot(h:tree.Where(n=>n.Key!=Key(a,n2)).ToArray()))reject(()=>Create(invalid),"missing descendant NODE refused");
        using(var invalid=Snapshot(h:[..tree,tree[0]]))reject(()=>Create(invalid),"duplicate hierarchy key refused");
        using(var invalid=Snapshot(o:[..rows,rows[0]]))reject(()=>Create(invalid),"duplicate occurrence key refused");
        using(var invalid=Snapshot(h:tree.Select(n=>n.Key==Key(a,n2)?n with{ParentKey="missing"}:n).ToArray()))reject(()=>Create(invalid),"disconnected missing owner parent refused");
        using(var invalid=Snapshot(h:tree.Select(n=>n.Key==Key(a,parent)?n with{ParentKey=Key(a,n1)}:n).ToArray()))reject(()=>Create(invalid),"cyclic owner hierarchy refused");
        using(var invalid=Snapshot(o:[..rows,O(nested,n1,e1,left)],h:[..tree,N(nested,n1,null,e1,left)]))reject(()=>Create(invalid),"nested catalog owner extension refused without qualified parent edge");
        using(var invalid=Snapshot(o:rows.Select(r=>r.Key==rows[1].Key?r with{SourceVisible=false}:r).ToArray()))reject(()=>Create(invalid),"hidden descendant refused");
        using(var invalid=Snapshot(o:rows.Select(r=>r.Key==rows[1].Key?r with{SourceVisibilityKnown=false}:r).ToArray()))reject(()=>Create(invalid),"unknown descendant visibility refused");
        using(var invalid=Snapshot(coverage:new(5,4,1,4,2,2)))reject(()=>Create(invalid),"outside/omitted coverage refused");
        using(var optional=Snapshot(issues:[new(parent,"UnsupportedConvertedTextureChunk","optional texture")]))check(Create(optional).Entries.Length==2,"exact optional texture diagnostic does not discard complete geometry");
        using(var invalid=Snapshot(issues:[new(parent,"MeshNodeMissing","fixture")]))reject(()=>Create(invalid),"unqualified structural diagnostic refused");
        using(var invalid=Snapshot(issues:[new(parent,"UnexpectedLayoutProblem","fixture")]))reject(()=>Create(invalid),"other unknown diagnostic remains refused");
        using(var invalid=Snapshot(incomplete:"partial"))reject(()=>Create(invalid),"partial render source refused");
        using(var invalid=Snapshot(omitMesh:true))reject(()=>Create(invalid),"missing source mesh refused");
        reject(()=>SceneSubtreePreviewPlanner.Create(source,rev,Key(a,parent),new(float.NaN),Vector3.Zero,Vector3.One,token),"nonfinite transform refused");
        reject(()=>SceneSubtreePreviewPlanner.Create(source,rev,Key(a,parent),Vector3.Zero,Vector3.Zero,new(0,1,1),token),"nonpositive scale refused");
        var manyRows=Enumerable.Range(0,SceneSubtreePreviewPlanner.MaximumOccurrences+1).Select(i=>O(a,Id(2,2002,(uint)(1000+i)),Id(2,2009,(uint)(2000+i)),left)).ToArray();
        var manyTree=new[]{N(a,parent,null,null,p)}.Concat(manyRows.Select(r=>N(a,r.Node,parent,r.Entity,r.World))).ToArray();
        using(var invalid=Snapshot(manyRows,manyTree))reject(()=>Create(invalid),"subtree occurrence cap refuses silent truncation");
        using(var cancelled=new CancellationTokenSource()){cancelled.Cancel();try{SceneSubtreePreviewPlanner.Create(source,rev,Key(a,parent),Vector3.Zero,Vector3.Zero,Vector3.One,cancelled.Token);throw new InvalidOperationException("Cancel failed");}catch(OperationCanceledException){check(true,"cancel no plan publication");}}
        var retired=Snapshot();var retiredPlan=Create(retired);retired.Dispose();
        check(!SceneSubtreePreviewPlanner.IsCurrent(retiredPlan,retired,rev,token),"retired snapshot refuses stale plan");
        check(budget.UsedBytes==0,"detached planner scratch reservations released");
    }

    private static Vector3 Independent(Vector3 point,Vector3 pivot,Vector3 move,Vector3 rotate,Vector3 scale)
    {
        var v=(point-pivot)*scale;var r=rotate*MathF.PI/180f;
        static (float,float) Rotate(float a,float b,float x)=>(a*MathF.Cos(x)-b*MathF.Sin(x),a*MathF.Sin(x)+b*MathF.Cos(x));
        (v.Y,v.Z)=Rotate(v.Y,v.Z,r.X);(v.Z,v.X)=Rotate(v.Z,v.X,r.Y);(v.X,v.Y)=Rotate(v.X,v.Y,r.Z);
        return v+pivot+move;
    }
    private static IEnumerable<Vector3> Corners(GeometryBounds b)
    {for(int i=0;i<8;i++)yield return new((i&1)==0?b.Minimum.X:b.Maximum.X,(i&2)==0?b.Minimum.Y:b.Maximum.Y,(i&4)==0?b.Minimum.Z:b.Maximum.Z);}
    private static bool Inside(Vector3 p,GeometryBounds b,float t)=>p.X>=b.Minimum.X-t&&p.X<=b.Maximum.X+t&&p.Y>=b.Minimum.Y-t&&p.Y<=b.Maximum.Y+t&&p.Z>=b.Minimum.Z-t&&p.Z<=b.Maximum.Z+t;
}