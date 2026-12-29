using System.IO;
using System.Numerics;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;
using System.Reflection;
using Deviant.Formats.Containers;
using Deviant.Formats.Scenes;
using Deviant.Formats.Narrative;
using System.Buffers.Binary;
using System.Text;

internal static class OccurrenceChecks
{
    public static async Task<int> Run(string[] args)
    {
        int passed=0;
        void Check(bool ok,string label){if(!ok)throw new InvalidOperationException(label);Console.WriteLine("PASS "+label);passed++;}
        void Reject(Action action,string label){try{action();throw new Exception("Invalid evidence accepted: "+label);}catch(InvalidDataException){Check(true,label);}}
        try
        {
            var rev=new SourceRevision("test","pinned");ResourceIdentity scene=new("test",1),catalog=new("test",20),other=new("test",21),companion=new("test",30);
            ResourceIdentity root0=new("test",1,"entity0"),root1=new("test",1,"entity1"),leaf=new("test",30,"entity2"),node=new("test",30,"node");
            var extent=new DecodedExtent(companion,0,8);var table=new SourceExtent("fixture",10,20,"test");
            SceneCatalogOccurrence Make(ResourceIdentity key)=>new(scene,rev,3,catalog,companion,node,[key,leaf],Matrix4x4.CreateTranslation(2,3,4),extent,extent,table);
            var a=Make(root0);var b=Make(root1);
            Check(SceneCatalogOccurrenceLedger.Match(scene,rev,3,catalog,[a],false) is {Multiplicity:SceneCatalogOccurrenceMultiplicity.One,ScopeComplete:false},"one exact typed candidate remains incomplete");
            Check(SceneCatalogOccurrenceLedger.Match(scene,rev,3,other,[a],true) is {Multiplicity:SceneCatalogOccurrenceMultiplicity.Zero,ScopeComplete:true},"same typed ID different archive ordinal not a candidate");
            Check(SceneCatalogOccurrenceLedger.Match(scene,rev,4,catalog,[a],true).Multiplicity==SceneCatalogOccurrenceMultiplicity.Zero,"same archive identity different typed ID not a candidate");
            Check(SceneCatalogOccurrenceLedger.Match(scene,rev,3,catalog,[a,b],true).Multiplicity==SceneCatalogOccurrenceMultiplicity.Multiple,"same leaf and catalog under distinct exact parent paths are two occurrences");
            Reject(()=>SceneCatalogOccurrenceLedger.Match(scene,rev,3,catalog,[a,a],false),"duplicate exact path not a second occurrence");
            Reject(()=>SceneCatalogOccurrenceLedger.Match(scene,rev,3,catalog,[a with{Revision=rev with{PhysicalSourceStamp="stale"}}],false),"stale revision refusal");
            Reject(()=>SceneCatalogOccurrenceLedger.Match(scene,rev,3,catalog,[a with{SceneOwner=new("test",2)}],false),"foreign scene owner refusal");
            Reject(()=>SceneCatalogOccurrenceLedger.Match(scene,rev,3,catalog,[a with{World=Matrix4x4.CreateTranslation(float.NaN,0,0)}],false),"nonfinite stored transform refusal");
            Check(SceneCatalogOccurrenceLedger.TryCompose(Matrix4x4.CreateTranslation(1,0,0),Matrix4x4.CreateScale(2)*Matrix4x4.CreateTranslation(3,4,5),out var composed)&&composed.Translation==new Vector3(5,4,5),"exact row-vector nested transform composition");
            Check(!SceneCatalogOccurrenceLedger.TryCompose(Matrix4x4.CreateScale(float.MaxValue),Matrix4x4.CreateScale(2),out _),"finite inputs with overflowed composition refused");
            var perspective=Matrix4x4.Identity;perspective.M14=1;Check(!SceneCatalogOccurrenceLedger.TryCompose(perspective,Matrix4x4.Identity,out _),"non-affine placement refused");
            CaptureChecks(Check);
            if(args.Length==0){Console.WriteLine($"PASS {passed} pure occurrence checks");return 0;}
            var snapshot=await new ArchiveReader().OpenAsync(args[0]);using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));var token=timeout.Token;
            foreach(var (ordinal,placedId,placedOrdinal,registryId,registryOrdinal) in new[]{(64905,2666,64906,2667,64904),(61016,1068,61017,1071,61015)})
            {
                var raw=await new SegsContainerReader().ReadAsync(snapshot,snapshot.Records[ordinal],new(16*1024*1024,64*1024*1024),token);
                var decode=new NativeObjectDirectoryLoader().Read(raw,token);var directory=decode.Value??throw new InvalidDataException("Actual directory unavailable");
                var section=new SceneSectionReader().Read(decode,token).Value??throw new InvalidDataException("Actual scene unavailable");
                var budget=new AssetMemoryBudget(512L*1024*1024);
                using(var ledger=new SceneCatalogOccurrenceLedger(section.SourceContainer,section.Revision,budget))
                {
                    try{await ledger.ObserveAsync(snapshot,directory,decode.Extents,token:new CancellationToken(true));throw new Exception("Cancellation ignored");}
                    catch(OperationCanceledException){Check(budget.UsedBytes==0&&ledger.Occurrences.Count==0,"actual precancel leaves empty ledger");}
                    await ledger.ObserveAsync(snapshot,directory,decode.Extents,token:token);
                    var exact=ledger.Find((uint)placedId,new(snapshot.IndexContentId,placedOrdinal));
                    var registry=ledger.Find((uint)registryId,new(snapshot.IndexContentId,registryOrdinal));
                    Console.WriteLine($"Actual {ordinal}: {ledger.Occurrences.Count} placed catalog candidates, {ledger.Unresolved} unresolved, placed {exact.Multiplicity}, registry {registry.Multiplicity}, complete={ledger.ScopeComplete}");
                    Check(exact.Multiplicity==SceneCatalogOccurrenceMultiplicity.One&&!exact.ScopeComplete&&exact.Candidates[0].InstancePath.Count==1,"actual exact placed catalog candidate, nested bodies not assumed");
                    Check(registry.Multiplicity==SceneCatalogOccurrenceMultiplicity.Zero&&!registry.ScopeComplete,"actual registry root catalog not the named placed instance; unknown nested scope");
                    Check(exact.Candidates[0].Node.Ordinal==ordinal&&exact.Candidates[0].Node.MemberPath is not null&&budget.UsedBytes>0,"actual node and budgeted candidate provenance retained");
                    try{await ledger.ObserveAsync(snapshot,directory,decode.Extents,token:token);throw new Exception("Duplicate admitted");}catch(InvalidDataException){Check(true,"actual duplicate root scope refusal");}
                }
                Check(budget.UsedBytes==0,"actual occurrence ledger released");
            }
            Console.WriteLine($"PASS {passed} occurrence checks");return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
    private static void CaptureChecks(Action<bool,string> check)
    {
        var rev=new SourceRevision("capture-fixture","pinned");ResourceIdentity Id(long row,string? member=null)=>new(rev.IndexContentId,row,member);
        var stamp=new FileStamp(true,"fixture",100,0,0,true);
        var archive=new ArchiveSnapshot("fixture.idx",rev.IndexContentId,18,0,[],5,[new(0,29,0,1,0,0,100,0,"fixture"),new(1,3,0,10,0,100,100,0,"fixture"),new(2,29,0,2,0,200,100,0,"fixture"),new(3,3,0,11,0,300,100,0,"fixture"),new(4,29,0,3,0,400,100,0,"fixture")],[],stamp,rev.PhysicalSourceStamp,[]);
        var type=typeof(SettledSceneCatalogEvidence).Assembly.GetType("Deviant.Browser.SceneCatalogTraversalCapture")!;
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        object New(bool complete=true)=>Activator.CreateInstance(type,flags,null,[Id(0),rev,complete],null)!;
        var accept=type.GetMethod("Accept",flags)!;var finish=type.GetMethod("Finish",flags)!;
        SettledSceneCatalogEvidence Finish(object capture)=>(SettledSceneCatalogEvidence)finish.Invoke(capture,null)!;
        ResourceIdentity Add(object capture,long owner,int entityId,int catalogRow,int catalogId,int companionRow,IReadOnlyList<ResourceIdentity> ancestors,Matrix4x4 local,Matrix4x4 world,bool valid=true,string? member=null)
        {
            var instanceId=Id(owner,member??$"entity{entityId}");var node=Id(owner,$"node{entityId}");var extent=new DecodedExtent(Id(owner),0,8);
            var entity=new SceneEntityRecord(instanceId,2207,(uint)entityId,new(IdentifierNamespace.Native,entityId.ToString(),instanceId,2002),[],0,0,4,0,extent,new Dictionary<string,DecodedExtent>());
            var reference=new ResourceReference(IdentifierNamespace.Native,catalogId.ToString(),instanceId,3);
            var instance=new SceneCatalogInstance(instanceId,entity,"same name","same catalog label",reference,new Dictionary<string,DecodedExtent>{{"Catalog",extent}});
            var table=new SourceExtent("fixture",catalogRow*100,20,new string('a',64));
            var relationship=new AssetRelationship(node,AssetRelationshipKind.Container,"Catalog",reference with{Namespace=IdentifierNamespace.Archive},new(ReferenceStatus.Unique,[Id(catalogRow)]),new(valid,"fixture","fixture",table,extent));
            accept.Invoke(capture,[archive,instance,node,extent,world,local,ancestors.Append(instanceId).ToArray(),Id(catalogRow),Id(companionRow),relationship,table,null]);
            return instanceId;
        }
        var rootWorld=Matrix4x4.CreateScale(2)*Matrix4x4.CreateTranslation(10,3,4);var childLocal=Matrix4x4.CreateTranslation(1,2,3);
        var capture=New();var a=Add(capture,0,1,1,10,2,[],rootWorld,rootWorld);var b=Add(capture,0,2,1,10,2,[],rootWorld,rootWorld);
        Add(capture,2,3,3,11,4,[a],childLocal,childLocal*rootWorld);Add(capture,2,3,3,11,4,[b],childLocal,childLocal*rootWorld);
        var result=Finish(capture);check(result.ScopeComplete&&result.Candidates.Count==4&&result.Find(11,Id(3)).Multiplicity==SceneCatalogOccurrenceMultiplicity.Multiple,"settled capture preserves same named catalog/leaf under two exact parent paths");
        check(result.Candidates.Where(c=>c.InstancePath.Count==2).All(c=>c.ContainerWorld==childLocal&&c.World.Translation==new Vector3(12,7,10)),"settled nested world matches independent scaled translation");
        var invalid=New();Add(invalid,2,3,3,11,4,[a],childLocal,childLocal*rootWorld);Add(invalid,0,1,1,10,2,[],rootWorld,rootWorld,false);
        check(Finish(invalid) is {ScopeComplete:false,Unresolved:2,Candidates.Count:0},"unqualified parent and catalog relationship leave optional capture incomplete");
        Add(capture,2,4,3,11,4,[a],childLocal,Matrix4x4.Identity);Add(capture,2,3,3,11,4,[a],childLocal,childLocal*rootWorld);
        check(Finish(capture) is {ScopeComplete:false,Unresolved:2,Candidates.Count:4},"wrong composed matrix and duplicate path not captured");
        var capped=New();for(int i=0;i<130;i++)Add(capped,0,100+i,1,10,2,[],rootWorld,rootWorld);
        check(Finish(capped) is {Capped:true,ScopeComplete:false,Candidates.Count:128},"optional capture cap keeps qualified prefix and unknown remainder");
        var branch=New(false);Add(branch,0,1,1,10,2,[],rootWorld,rootWorld);
        check(Finish(branch) is {ScopeComplete:false,Unresolved:0,Candidates.Count:1},"settled branch evidence never claims complete scene");
        // A known authored path should survive unrelated catalog/terminal volume. The
        // same unfiltered control intentionally exhausts both ordinary capture limits.
        var groupId=Id(7);var gExtent=new DecodedExtent(groupId,30,8);
        var localContext=new MovieAliasTargetContextEvidence(MovieAliasTargetContextStatus.Numeric,0,ValueOffset:30);
        var mesh=new GameObjectRegistryObject(groupId,123,1,null,"root",gExtent,new(10,gExtent,gExtent),null);
        var child=new GameObjectRegistryObject(groupId,123,2,null,"child",gExtent,null,null)
        {AuthoredPathStatus=GameObjectAuthoredPathStatus.Qualified,AuthoredPath=new(1,localContext,gExtent,gExtent,
            [new(11,2064,99,gExtent,gExtent,gExtent),new(12,2207,3,gExtent,gExtent,gExtent),new(13,2207,1,gExtent,gExtent,gExtent)])};
        var group=new GameObjectRegistryGroup(groupId,rev,123,new("fixture",0,100,new string('a',64)),null,null,[mesh,child],true,[]);
        var manifestRoot=new GameObjectSceneRoot(10,Id(1),Id(0),new("fixture",100,20,new string('a',64)),new("fixture.dep",20,20,new string('b',64)),new string('c',64));
        var alias=new MovieAliasEntry(1,"child",1){NestedKey=new(MovieAliasNestedKeyStatus.Unique,2,1){Context=localContext}};
        var link=new SceneScriptGameObjectLink(Id(8),rev,new string('a',64),0,new string('b',64),alias,GameObjectRegistryStatus.Unique,child,group,null,mesh,manifestRoot);
        var targetManifest=SceneAuthoredCaptureManifest.Create([link],Id(0),rev)!;
        object Target(SourceRevision current)=>Activator.CreateInstance(type,flags,null,[Id(0),current,true,targetManifest],null)!;
        var targeted=Target(rev);
        for(int i=0;i<130;i++)Add(targeted,0,100+i,1,10,2,[],rootWorld,rootWorld,member:$"dc-object/{100+i}/2207/{100+i}");
        var ta=Add(targeted,0,1,1,10,2,[],rootWorld,rootWorld,member:"dc-object/1/2207/1");
        var tb=Add(targeted,2,3,3,11,4,[ta],childLocal,childLocal*rootWorld,member:"dc-object/3/2207/3");
        check(Finish(targeted) is {TargetedOnly:true,Capped:false,ScopeComplete:false,Candidates.Count:2},
            "targeted filter bypasses 130 unrelated catalog occurrences before existing cap");
        var duplicate=Target(rev);
        Add(duplicate,0,1,1,10,2,[],rootWorld,rootWorld,member:"dc-object/1/2207/1");
        Add(duplicate,0,1,1,10,2,[],rootWorld,rootWorld,member:"dc-object/400/2207/1");
        check(Finish(duplicate) is {TargetedOnly:true,Candidates.Count:2},"targeted filter keeps distinct matching native ID occurrences for downstream ambiguity");
        check(!Finish(Target(rev with{PhysicalSourceStamp="stale"})).TargetedOnly,"stale manifest ignored; normal capture fallback");

        var genericTerminal=New();
        var ga=Add(genericTerminal,0,1,1,10,2,[],rootWorld,rootWorld,member:"dc-object/1/2207/1");
        var gb=Add(genericTerminal,2,3,3,11,4,[ga],childLocal,childLocal*rootWorld,member:"dc-object/3/2207/3");
        void U32(byte[] bytes,int offset,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset),value);
        void Tag(byte[] bytes,int offset,string tag)=>Encoding.ASCII.GetBytes(tag).CopyTo(bytes,offset);
        var nodeBytes=new byte[196];U32(nodeBytes,0,1);Tag(nodeBytes,4,"NODE    ");U32(nodeBytes,12,5);
        var words=SceneTransformMath.ToSource(Matrix4x4.Identity).Elements;
        for(int j=0;j<16;j++){BinaryPrimitives.WriteSingleLittleEndian(nodeBytes.AsSpan(32+j*4),words[15-j]);BinaryPrimitives.WriteSingleLittleEndian(nodeBytes.AsSpan(96+j*4),words[15-j]);}
        NativeObjectFrame Frame(int index,uint nativeType,uint nativeId,byte[] bytes,uint classes)=>new(Id(4,$"dc-object/{index}/{nativeType}/{nativeId}"),
            index,nativeType,nativeId,new(Id(4),index*8,8),new(Id(4),100+index*300,13),new(Id(4),113+index*300,bytes.Length),[],bytes,0,0,0,classes);
        var nodeFrame=Frame(0,2002,88,nodeBytes,1);
        var files=new List<NativeObjectFrame>{nodeFrame};
        for(int i=0;i<258;i++)
        {
            var bytes=new byte[94];U32(bytes,0,4);Tag(bytes,4,"COM_CONT");U32(bytes,12,6);Tag(bytes,20,"LOADCONT");U32(bytes,28,2);
            Tag(bytes,32,"ENTITY  ");U32(bytes,40,7);U32(bytes,44,2002);U32(bytes,48,88);Tag(bytes,81,"TRANSFOR");U32(bytes,89,2);
            files.Add(Frame(i+1,2064,i==257?99u:(uint)(1000+i),bytes,4));
        }
        var directory=new NativeObjectDirectoryDocument(Id(4),rev,new(Id(4),0,16),new(Id(4),100,100000),[],default,files.AsReadOnly(),null,default);
        IReadOnlyList<SourceExtent> terminalExtents=[new("fixture",400,100,new string('d',64))];
        var nodeRecord=new NodeRecordReader().Read(nodeFrame,rev,terminalExtents).Value!;
        var graph=new SceneHierarchyBuilder().Build(directory,[nodeRecord]);
        var nodeMap=graph.Nodes.ToDictionary(n=>n.Identity);
        var resolver=new NativeReferenceResolver(directory);
        var terminalAccept=type.GetMethod("AcceptTerminal",flags)!;
        foreach(var frame in files.Skip(1))
        {
            terminalAccept.Invoke(targeted,[directory,frame,resolver,nodeMap,new[]{ta,tb},childLocal*rootWorld,terminalExtents,CancellationToken.None]);
            terminalAccept.Invoke(genericTerminal,[directory,frame,resolver,nodeMap,new[]{ga,gb},childLocal*rootWorld,terminalExtents,CancellationToken.None]);
        }
        check(Finish(genericTerminal) is {TargetedOnly:false,AuthoredTerminalsCapped:true,AuthoredTerminals.Count:256},
            "ordinary unfiltered terminal capture still uses old hard cap");
        check(Finish(targeted) is {TargetedOnly:true,Capped:false,AuthoredTerminalsCapped:false,AuthoredTerminals.Count:1} targetResult&&
            targetResult.AuthoredTerminals[0].NativeId==99,"targeted terminal retained after 257 unrelated transforms, no expanded admission");
        using var model=new RenderAssetSnapshot(rev,new Dictionary<string,RenderMesh>(),[],new Dictionary<ResourceIdentity,RenderMaterial>(),new(Vector3.Zero,Vector3.One),[],[],new(0,0,0,0,0,0),[],new AssetMemoryBudget());
        check(model.CatalogOccurrenceEvidence is null,"legacy, model, provisional and cached snapshots have no inferred catalog evidence");
    }
}
