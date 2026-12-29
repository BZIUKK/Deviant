using System.Numerics;
using System.Reflection;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Archives;
using Deviant.Browser;
using Deviant.Formats.Narrative;
using Deviant.Formats.Scenes;

internal static class AuthoredPathChecks
{
    const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    internal static async Task RunAsync(ArchiveSnapshot snapshot,AssetMemoryBudget budget,SettledSceneCatalogEvidence evidence,
        CancellationToken token,Action<bool,string> check)
    {
        const ulong childGuid=0x3083530B5E2BA5C6,rootGuid=0x674236051278EB15;
        long before=budget.UsedBytes;
        var id=new ResourceIdentity(snapshot.IndexContentId,516);
        var row=snapshot.RequireRecord(516);
        check(row.Type==19000&&row.Id==6828,"exact admitted authored group");
        var resolver=new ArchiveResourceResolver(snapshot);
        using(var scratch=budget.Reserve(row.StoredSize*2+GameObjectRegistryReader.MaximumGroupDecodeBytes,"authored path fixture decode"))
        using(var registry=(SceneGameObjectRegistryIndex)Activator.CreateInstance(typeof(SceneGameObjectRegistryIndex),Private,null,[snapshot,budget],null)!)
        {
            var raw=await resolver.ReadAsync(id,0,checked((int)row.StoredSize),token);
            var group=GameObjectRegistryReader.ReadGroup(raw,id,evidence.Revision,row.Id,new(row.VolumeName,row.Offset,row.StoredSize),token);
            var child=group.Objects.Single(o=>o.Guid==childGuid);
            check(group.Source.PayloadSha256=="6110aebdcaf0ba1363de1f5501bc5f006ab370d05c32fe75a561d425b31f149e"&&
                child.AuthoredPath is {MeshGuid:rootGuid,Entries.Count:3} path&&child.AuthoredPathStatus==GameObjectAuthoredPathStatus.Qualified&&
                path.Entries.Select(e=>(e.Type,e.Id)).SequenceEqual(new (uint,uint)[]{(2064,12095),(2207,34332),(2207,34333)}),
                "actual complete authored uppercase path in exact group");
            // The production root resolver is deliberately restricted to the previously qualified native 2667.
            // It checks the dependency sidecar and exact root COM_CONT table via normal source admission.
            var bind=typeof(SceneGameObjectRegistryIndex).GetMethod("BindSceneRootsAsync",Private)!;
            await (Task)bind.Invoke(registry,[new HashSet<uint>{2667},resolver,token])!;
            var roots=(Dictionary<uint,GameObjectSceneRoot>)typeof(SceneGameObjectRegistryIndex).GetField("sceneRoots",Private)!.GetValue(registry)!;
            var root=roots.Single().Value;
            check(root.Catalog.Ordinal==64904&&root.Scene.Ordinal==64905&&root.CatalogId==2667,"actual independently verified exact registry mesh root");
            registry.EnsureCurrent(snapshot);
            using var source=await NativeContainerLease.OpenMetadataAsync(snapshot,new(snapshot.IndexContentId,64909),budget,token,true);
            var directory=source.Directory;
            var records=directory.Objects.Where(f=>f.NativeType==NodeRecordReader.NativeType)
                .Select(f=>new NodeRecordReader().Read(f,source.Revision,source.PhysicalExtents,token:token).Value).OfType<SceneNodeRecord>().ToArray();
            var graph=new SceneHierarchyBuilder().Build(directory,records,token:token);
            SceneAuthoredPathResult Project(GameObjectRegistryGroup? g=null,SettledSceneCatalogEvidence? e=null,NativeObjectDirectoryDocument? d=null,SceneHierarchy? h=null,GameObjectSceneRoot? r=null)=>
                SceneAuthoredPathProjection.Project(g??group,childGuid,r??root,e??evidence,d??directory,h??graph,source.PhysicalExtents,token);
            var actual=Project();
            check(actual is {Status:SceneAuthoredPathStatus.QualifiedObservedPath,Receipt:{ } receipt}&&
                receipt.Terminal.MemberPath=="dc-object/334/2064/12095"&&receipt.Node.MemberPath=="dc-object/333/2002/394738"&&
                receipt.InstancePath.Select(i=>i.MemberPath).SequenceEqual(new[]{"dc-object/2/2207/34333","dc-object/4/2207/34332"})&&
                !receipt.ObservedScopeComplete,"actual exact full reversed path and terminal NODE, incomplete scope remains explicit");
            var local=graph.Nodes.Single(n=>n.Identity==actual.Receipt!.Node);
            check(SceneTransformMath.TryRead(local.WorldTransform!,out var localWorld)&&localWorld.Translation==new Vector3(0,0,75)&&
                actual.Receipt!.StoredWorld==localWorld*evidence.Candidates.Single(c=>c.InstancePath.Count==2).ContainerWorld!.Value*
                    evidence.Candidates.Single(c=>c.InstancePath.Count==1).ContainerWorld!.Value,"actual independently composed full matrices");
            Console.WriteLine($"AUTHORED PATH world={actual.Receipt!.StoredWorld} root={root.CatalogTableExtent.PayloadSha256} dep={root.DependencySha256} terminal={source.PhysicalExtents.Single().PayloadSha256}");
            check(Project(e:evidence with {Candidates=[]}).Status==SceneAuthoredPathStatus.Missing,"missing observed instance refuses projection");
            check(Project(e:evidence with {Candidates=[..evidence.Candidates,evidence.Candidates[0]]}).Status==SceneAuthoredPathStatus.Ambiguous,"duplicate observed instance refuses projection");
            check(Project(e:evidence with {Candidates=evidence.Candidates.Select(c=>c.InstancePath.Count==2?c with {World=Matrix4x4.CreateTranslation(float.NaN,0,0)}:c).ToArray()}).Status==SceneAuthoredPathStatus.Malformed,"invalid composed instance transform refused");
            var terminal=directory.Objects.Single(f=>f.NativeType==2064&&f.NativeId==12095);
            var node=directory.Objects.Single(f=>f.NativeType==2002&&f.NativeId==394738);
            check(Project(d:directory with {Objects=directory.Objects.Where(x=>x!=terminal).ToArray()}).Status==SceneAuthoredPathStatus.Missing,"missing exact terminal refused");
            check(Project(d:directory with {Objects=[..directory.Objects,terminal]}).Status==SceneAuthoredPathStatus.Ambiguous,"duplicate exact terminal refused");
            check(Project(d:directory with {Objects=[..directory.Objects,node]}).Status==SceneAuthoredPathStatus.Ambiguous,"duplicate exact NODE refused");
            check(Project(h:graph with {Nodes=graph.Nodes.Where(n=>n.Identity!=node.Identity).ToArray()}).Status==SceneAuthoredPathStatus.Missing,"missing hierarchy NODE refused");
            check(Project(g:group with {Objects=[..group.Objects,child]}).Status==SceneAuthoredPathStatus.Ambiguous,"duplicate full child GUID refused");
            check(Project(r:root with {Scene=new(snapshot.IndexContentId,1)}).Status==SceneAuthoredPathStatus.Foreign,"foreign scene root refused");
            check(Project(e:evidence with {Revision=evidence.Revision with {PhysicalSourceStamp="foreign"}}).Status==SceneAuthoredPathStatus.Foreign,"foreign revision refused");
            source.EnsureUnchanged();registry.EnsureCurrent(snapshot);
        }
        check(budget.UsedBytes==before,"authored fixture admission leases released");
    }
}
