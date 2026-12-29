using System.Numerics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Deviant.Desktop;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Archives;
using Deviant.Browser;
using Deviant.Formats.Narrative;
using Deviant.Formats.Scenes;

internal static class AuthoredPathChecks
{
    const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    internal sealed record Prepared(GameObjectRegistryGroup Group,SceneGameObjectRegistryIndex Registry,GameObjectSceneRoot Root,
        SceneScriptGameObjectLink Link,SceneAuthoredCaptureManifest Manifest,CinematicAuthoredPathLedger RoleLedger,CinematicAuthoredPathResult RolePath,IDisposable Reservation):IDisposable
    {
        public void Dispose(){Registry.Dispose();RoleLedger.Dispose();Reservation.Dispose();}
    }
    internal static async Task<Prepared> PrepareAsync(ArchiveSnapshot snapshot,AssetMemoryBudget budget,SceneLoadedSection section,
        CancellationToken token,Action<bool,string> check)
    {
        const ulong childGuid=0x3083530B5E2BA5C6,rootGuid=0x674236051278EB15;
        var rev=section.Result.Revision;
        var id=new ResourceIdentity(snapshot.IndexContentId,516);var row=snapshot.RequireRecord(516);
        check(row.Type==19000&&row.Id==6828,"exact admitted authored group");
        var resolver=new ArchiveResourceResolver(snapshot);
        GameObjectRegistryGroup group;
        using(var scratch=budget.Reserve(row.StoredSize*2+GameObjectRegistryReader.MaximumGroupDecodeBytes,"authored path fixture decode"))
        {
            var raw=await resolver.ReadAsync(id,0,checked((int)row.StoredSize),token);
            group=GameObjectRegistryReader.ReadGroup(raw,id,rev,row.Id,new(row.VolumeName,row.Offset,row.StoredSize),token);
        }
        var child=group.Objects.Single(o=>o.Guid==childGuid);
        check(group.Source.PayloadSha256=="6110aebdcaf0ba1363de1f5501bc5f006ab370d05c32fe75a561d425b31f149e"&&
            child.AuthoredPath is {MeshGuid:rootGuid,Entries.Count:3} path&&child.AuthoredPathStatus==GameObjectAuthoredPathStatus.Qualified&&
            path.Entries.Select(e=>(e.Type,e.Id)).SequenceEqual(new (uint,uint)[]{(2064,12095),(2207,34332),(2207,34333)}),
            "actual complete authored uppercase path in exact group");
        var retained=budget.Reserve(checked(64L*1024+group.Objects.Count*1024L),"retained authored fixture");
        var registry=(SceneGameObjectRegistryIndex)Activator.CreateInstance(typeof(SceneGameObjectRegistryIndex),Private,null,[snapshot,budget],null)!;
        var roleLedger=new CinematicAuthoredPathLedger(budget);
        try
        {
            // The production root resolver is restricted to the same already qualified native 2667.
            var bind=typeof(SceneGameObjectRegistryIndex).GetMethod("BindSceneRootsAsync",Private)!;
            await (Task)bind.Invoke(registry,[new HashSet<uint>{2667},resolver,token])!;
            var roots=(Dictionary<uint,GameObjectSceneRoot>)typeof(SceneGameObjectRegistryIndex).GetField("sceneRoots",Private)!.GetValue(registry)!;
            var root=roots.Single().Value;
            check(root.Catalog.Ordinal==64904&&root.Scene.Ordinal==64905&&root.CatalogId==2667,"actual independently verified exact registry mesh root");
            registry.EnsureCurrent(snapshot);
            var declaration=group.Objects.Single(o=>o.Guid==rootGuid);
            // Fixture envelope of previously qualified alias; no new script/collection reads.
            var alias=new MovieAliasEntry(1,"FunFairCycloA - Alias",1){NestedKey=new(MovieAliasNestedKeyStatus.Unique,childGuid,1)
                {Context=new(MovieAliasTargetContextStatus.Text,0,"",1)}};
            var link=new SceneScriptGameObjectLink(new(snapshot.IndexContentId,232170),rev,new string('a',64),0,new string('b',64),
                alias,GameObjectRegistryStatus.Unique,child,group,null,declaration,root);
            var manifest=SceneAuthoredCaptureManifest.Create([link],root.Scene,rev,token)!;
            check(manifest is {PrefixCount:2,TerminalCount:1,Partial:false},"actual current manifest built before fresh scene traversal");
            // Normal exact read of the already-qualified CYCLO collection33/725 only.
            // The fixture graph is scoped to the verified declaration + collection,
            // not a fresh global registry uniqueness census.
            var collectionRow=snapshot.RequireRecord(33);
            check(collectionRow.Type==19001&&collectionRow.Id==725,"exact admitted authored role collection");
            GameObjectRegistryCollection collection;
            using(var scratch=budget.Reserve(collectionRow.StoredSize*2+64L*1024,"authored role collection fixture"))
            {
                var collectionId=new ResourceIdentity(snapshot.IndexContentId,33);
                var raw=await resolver.ReadAsync(collectionId,0,checked((int)collectionRow.StoredSize),token);
                collection=GameObjectRegistryReader.ReadCollection(raw,collectionId,rev,collectionRow.Id,
                    new(collectionRow.VolumeName,collectionRow.Offset,collectionRow.StoredSize),token);
            }
            var scopedGraph=new GameObjectRegistryGraph(rev,[group],[collection]);
            typeof(SceneGameObjectRegistryIndex).GetField("graph",Private)!.SetValue(registry,scopedGraph);
            var packages=(HashSet<uint>)typeof(SceneGameObjectRegistryIndex).GetField("packages",Private)!.GetValue(registry)!;
            packages.Add(row.Package);packages.Add(collectionRow.Package);
            var resolution=registry.ResolveStoredAlias(alias,rev);
            var resolveRole=typeof(SceneGameObjectRegistryIndex).GetMethod("ResolveCinematicAuthoredPath",Private)!;
            var rolePath=roleLedger.Retain((CinematicAuthoredPathResult)resolveRole.Invoke(registry,[alias,resolution,rev])!);
            check(rolePath is {Status:CinematicAuthoredPathStatus.QualifiedSceneRoot,Evidence:{} exactRole}&&
                exactRole.Child.Collection.Ordinal==33&&exactRole.Child.CollectionNativeId==725&&
                exactRole.Child.GroupNativeId==6828&&exactRole.Child.Guid==childGuid&&
                exactRole.Root?.Mesh.Guid==rootGuid&&exactRole.Root.MeshCatalog.CatalogId==2667&&exactRole.Root.Scene==root&&
                exactRole.Path.Entries.Select(e=>(e.Type,e.Id)).SequenceEqual(new (uint,uint)[]{(2064,12095),(2207,34332),(2207,34333)})&&
                !exactRole.RuntimePlacementVerified,"actual exact group/collection/typed root retained by cinematic role helper, scoped registry only");
            var repeated=roleLedger.Retain((CinematicAuthoredPathResult)resolveRole.Invoke(registry,[alias with{Key=2},resolution,rev])!);
            check(ReferenceEquals(rolePath.Evidence,repeated.Evidence)&&roleLedger.Count==1&&!roleLedger.Partial,
                "actual repeated aliases share one retained exact role path");
            Console.WriteLine($"AUTHORED ROLE collection={collection.Source.PayloadSha256} member={rolePath.Evidence!.Child.MembershipExtent.Offset} role-bytes={roleLedger.RetainedBytes}");
            registry.EnsureCurrent(snapshot);
            return new(group,registry,root,link,manifest,roleLedger,rolePath,retained);
        }
        catch{registry.Dispose();roleLedger.Dispose();retained.Dispose();throw;}
    }

    internal static async Task RunAsync(ArchiveSnapshot snapshot,AssetMemoryBudget budget,SettledSceneCatalogEvidence evidence,SceneLoadedSection section,RenderAssetSnapshot resident,
        Prepared prepared,CancellationToken token,Action<bool,string> check)
    {
        const ulong childGuid=0x3083530B5E2BA5C6;
        long before=budget.UsedBytes;
        var group=prepared.Group;var registry=prepared.Registry;var root=prepared.Root;var link=prepared.Link;
        var child=link.Declaration!;var alias=link.Alias;
        {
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
            var compact=SceneAuthoredPathProjection.Project(group,childGuid,root,evidence,token);
            check(compact is {Status:SceneAuthoredPathStatus.QualifiedObservedPath,Receipt:{} projection}&&
                projection.StoredWorld==actual.Receipt!.StoredWorld&&projection.Terminal==terminal.Identity&&projection.Node==node.Identity&&
                projection.TerminalExtents.All(e=>resident.SourceExtents.Contains(e))&&!evidence.AuthoredTerminalsCapped&&
                evidence.TargetedOnly&&!evidence.ManifestPartial&&evidence.AuthoredTerminals.Count==1,
                "actual compact retained terminal reproduces exact direct proof without reread");
            Console.WriteLine($"AUTHORED TERMINALS count={evidence.AuthoredTerminals.Count} capped={evidence.AuthoredTerminalsCapped}");
            var roleMetadata=new CinematicRegistryRoleEvidence(new(link.Script,alias.Key),link.ScriptSha256,link.TrailerSha256,1,
                GameObjectRegistryStatus.Unique,child.StoredLabel,child.Guid,group.Identity,prepared.RolePath.Evidence!.Child.Collection,
                child.GuidExtent,null,child.ChildPath?.StoredPath,false,null){AuthoredPath=prepared.RolePath};
            var roleText=(string)typeof(MovieActorRoleView).GetMethod("RegistryProvenance",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[roleMetadata])!;
            check(roleText.Contains("Stored typed authored path: 3 entries")&&roleText.Contains("Exact stored scene section 64905")&&
                roleText.Contains("runtime actor placement unverified"),"actual retained typed role provenance appears only in existing Advanced details");            var presentation=SceneStoredTargetPresentation.Create(link,section,snapshot,resident);
            check(presentation.Text.StartsWith("Stored script target found in this loaded view.")&&presentation.Text.Contains("(0, 0, 75)")&&
                presentation.Text.Contains("Runtime activation and actor placement unverified."),"actual friendly target inspector without runtime placement claim");
            var expectedKey=string.Join(">",compact.Receipt!.InstancePath.Select(i=>i.Key).Append(compact.Receipt.Node.Key));
            var exactTree=resident.Hierarchy.Where(n=>n.Key==expectedKey&&n.Node==compact.Receipt.Node&&n.World==compact.Receipt.StoredWorld).Take(2).ToArray();
            check(presentation.RenderTreeKey==(exactTree.Length==1?expectedKey:null),"selection key exists only for exact independently retained render hierarchy item");
            check(SceneStoredTargetPresentation.Create(link,section,snapshot,null)==SceneStoredTargetPresentation.Unknown,"no resident or cached terminal evidence is unknown");
            check(SceneStoredTargetPresentation.Create(link,section,snapshot with{PhysicalSourceStamp="stale"},resident)==SceneStoredTargetPresentation.Unknown,"stale archive stamp clears inspector qualification");
            check(SceneStoredTargetPresentation.Create(link with{Root=root with{Scene=new(snapshot.IndexContentId,1)}},section,snapshot,resident)==SceneStoredTargetPresentation.Unknown,
                "navigating to foreign scene does not retain old script target");
            check(SceneStoredTargetPresentation.Create(link with{Alias=alias with{NestedKey=alias.NestedKey with{Context=new(MovieAliasTargetContextStatus.Numeric,1,ValueOffset:1)}}},section,snapshot,resident)==SceneStoredTargetPresentation.Unknown,
                "foreign alias context cannot claim old target");
            var repeatedLink=link with{Alias=alias with{Key=2,StoredName="second stored alias"},Script=new(snapshot.IndexContentId,232195)};
            SceneScriptGameObjectLink[] retainedLinks=[link,repeatedLink];
            var census=SceneStoredTargetCensusReader.ReadCurrent(retainedLinks,section,snapshot,resident,budget,token);
            check(census is {ReferenceCount:2,DistinctDeclarations:1,AuthoredTargets:1,VerifiedTargets:1,Partial:false}&&
                census.DisplayText.Contains("1 verified in this loaded view"),"actual same-witness bulk census deduplicates aliases and retains exact verified target");
            var unknown=SceneStoredTargetCensusReader.ReadCurrent(retainedLinks,section,snapshot,null,budget,token);
            check(unknown is {ReferenceCount:2,AuthoredTargets:1,VerifiedTargets:null}&&unknown.DisplayText.Contains("verification unavailable"),
                "actual same-witness census without resident is unknown, not zero placements");
            var staleCensus=SceneStoredTargetCensusReader.ReadCurrent(retainedLinks,section,snapshot with{PhysicalSourceStamp="stale"},resident,budget,token);
            check(staleCensus.VerifiedTargets is null&&staleCensus.Notice is not null,"actual stale revision refuses published counts");
            var denied=SceneStoredTargetCensusReader.ReadCurrent(retainedLinks,section,snapshot,resident,new AssetMemoryBudget(1),token);
            check(denied.VerifiedTargets is null&&denied.Notice?.Contains("memory budget")==true,"optional census budget denial cannot interrupt rendering");            // Exercise the actual WPF text binding in a hidden, non-presented SceneView.
            // Full GPU render tree realization is deliberately not required or claimed.
            if(Application.Current is null)
            {
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml")});
            }
            var view=new SceneView();
            try
            {
                var list=(ListBox)view.FindName("LinkedScriptRowsList");
                var details=(TextBox)view.FindName("LinkedScriptDetails");
                var rowType=typeof(SceneView).GetNestedType("LinkedScriptRow",BindingFlags.NonPublic)!;
                var selected=Activator.CreateInstance(rowType,[link])!;
                list.ItemsSource=new[]{selected};list.SelectedItem=selected;
                check(details.Text.StartsWith(SceneStoredTargetPresentation.Unknown.Text),"hidden selection without resident starts unknown");
                typeof(SceneView).GetMethod("RenderLinkedTargetDetails",Private)!.Invoke(view,[link,presentation,false]);
                check(details.Text.StartsWith(presentation.Text)&&details.Text.Contains("Stored NODE verified"),"actual qualified target presentation appears in existing hidden linked script details");
                list.SelectedItem=null;
                check(details.Text=="","hidden deselection clears previous qualified target");
                list.SelectedItem=selected;
                check(details.Text.StartsWith(SceneStoredTargetPresentation.Unknown.Text)&&!details.Text.Contains("Stored NODE verified"),"hidden navigation back does not reuse stale qualified text");
                // Exercise the production summary task and its cancellation/generation barriers
                // using the already loaded real section/registry, with no view/GPU or source load.
                var type=typeof(SceneView);
                void Set(string field,object? value)=>type.GetField(field,Private)!.SetValue(view,value);
                Task Pending()=>(Task)type.GetField("storedTargetCensusTask",Private)!.GetValue(view)!;
                void Queue()=>type.GetMethod("QueueStoredTargetCensus",Private)!.Invoke(view,null);
                var status=(TextBlock)view.FindName("LinkedScriptStatus");
                view.LinkedScriptBudgetProvider=()=>budget;
                Set("session",new RetainedSectionFixture(snapshot,section));Set("section",section);
                Set("linkedIndex",registry);Set("linkedRows",retainedLinks);
                // A normal load only asks the existing retained index for this manifest.
                typeof(SceneGameObjectRegistryIndex).GetField("linksByScene",Private)!.SetValue(registry,
                    new Dictionary<ResourceIdentity,SceneScriptGameObjectLink[]>{{root.Scene,retainedLinks}});
                var built=await (Task<SceneAuthoredCaptureManifest?>)type.GetMethod("BuildAuthoredCaptureManifestAsync",Private)!.Invoke(view,[section,token])!;
                check(built is {PrefixCount:2,TerminalCount:1,Partial:false},"hidden current retained registry creates targeted manifest without loading scene");
                try
                {
                    Queue();await Pending();
                    check(status.Text.Contains("2 stored script references")&&status.Text.Contains("1 distinct known authored targets")&&
                        status.Text.Contains("verification unavailable"),"actual retained rows feed the hidden existing summary without a resident view");
                    var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    Set("storedTargetCensusTask",gate.Task);Queue();var pending=Pending();
                    ((CancellationTokenSource)type.GetField("storedTargetCensusCancel",Private)!.GetValue(view)!).Cancel();
                    gate.SetResult();await pending;
                    check(status.Text.Contains("cancelled")&&!status.Text.Contains("1 verified"),"hidden census cancellation publishes no placement totals");
                    gate=new(TaskCreationOptions.RunContinuationsAsynchronously);
                    Set("storedTargetCensusTask",gate.Task);Queue();pending=Pending();
                    type.GetMethod("ClearLinkedScriptsScene",Private)!.Invoke(view,null);gate.SetResult();await pending;
                    check(status.Text.StartsWith("Load a scene")&&!status.Text.Contains("distinct known authored targets"),
                        "hidden scene navigation rejects old census completion");
                }
                finally{Set("linkedIndex",null);Set("session",null);Set("section",null);}
            }
            finally{await view.DisposeAsync();}
            source.EnsureUnchanged();registry.EnsureCurrent(snapshot);
        }
        check(budget.UsedBytes==before,"authored fixture admission leases released");
    }
    private sealed class RetainedSectionFixture(ArchiveSnapshot snapshot,SceneLoadedSection section):ISceneCatalogSession
    {
        public ArchiveSnapshot Snapshot=>snapshot;
        public SourceRevision Revision=>section.Result.Revision;
        public SceneDiscoveryProgress Progress=>new(false,1,1,1,false);
        public event EventHandler? Updated{add{} remove{}}
        public Task DiscoverMoreAsync(CancellationToken token=default)=>throw new InvalidOperationException("No discovery in retained fixture.");
        public Task<SceneCatalogPage> QueryAsync(string? search=null,long offset=0,int limit=100,CancellationToken token=default)
            =>throw new InvalidOperationException("No query in retained fixture.");
        public Task<SceneLoadedSection> LoadAsync(ResourceIdentity identity,CancellationToken token=default)
            =>throw new InvalidOperationException("No load in retained fixture.");
        public Task RevalidateAsync(SceneLoadedSection value,CancellationToken token=default)=>Task.CompletedTask;
        public Task ExportMetadataAsync(SceneLoadedSection value,string destination,CancellationToken token=default)=>throw new NotSupportedException();
        public void CancelDiscovery(){}
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }
}
