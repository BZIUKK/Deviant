#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Archives;
using Deviant.Browser;
using Deviant.Formats.Containers;
using Deviant.Formats.Narrative;
using Deviant.Formats.Scenes;
internal static class CrossGroupActualChecks {
 static void Check([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool c,string text){if(!c)throw new InvalidOperationException(text);Console.WriteLine("PASS "+text);}
 internal static async Task RunAsync(string indexPath){
 using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(90)); var token=cancel.Token;
 var budget=new AssetMemoryBudget(512L*1024*1024);
 var snapshot=await new ArchiveReader().OpenAsync(indexPath,cancellationToken:token);
 Check(snapshot.IndexContentId=="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4","pinned source");
 var rev=new SourceRevision(snapshot.IndexContentId,snapshot.PhysicalSourceStamp);
 var resolver=new ArchiveResourceResolver(snapshot);ResourceIdentity Id(long o)=>new ResourceIdentity(snapshot.IndexContentId,o);
 async Task<GameObjectRegistryGroup> Group(long ordinal,uint native,string hash){
   var row=snapshot.RequireRecord(ordinal);Check(row.Type==19000&&row.Id==native&&row.StoredSize<=16*1024*1024,"exact group "+ordinal);
   using var scratch=budget.Reserve(row.StoredSize*2+GameObjectRegistryReader.MaximumGroupDecodeBytes,"bounded exact group");
   var raw=await resolver.ReadAsync(Id(ordinal),0,(int)row.StoredSize,token);
   var g=GameObjectRegistryReader.ReadGroup(raw,Id(ordinal),rev,native,new SourceExtent(row.VolumeName,row.Offset,row.StoredSize),token);
   Check(g.Complete&&g.Source.PayloadSha256==hash,"complete exact group hash "+ordinal);return g;
 }
 async Task<GameObjectRegistryCollection> Collection(long ordinal,uint native,string hash){
   var row=snapshot.RequireRecord(ordinal);Check(row.Type==19001&&row.Id==native&&row.StoredSize<=16*1024*1024,"exact collection "+ordinal);
   using var scratch=budget.Reserve(row.StoredSize*2+65536,"bounded exact collection");
   var raw=await resolver.ReadAsync(Id(ordinal),0,(int)row.StoredSize,token);
   var c=GameObjectRegistryReader.ReadCollection(raw,Id(ordinal),rev,native,new SourceExtent(row.VolumeName,row.Offset,row.StoredSize),token);
   Check(c.Source.PayloadSha256==hash,"exact collection hash "+ordinal);return c;
 }
 const ulong childGuid=0x2C0607455A112939,meshGuid=0x89A8AF1209FF2CD9,role=0xC7CC736B55710770;
 var childGroup=await Group(978,4571,"f414678707168fd1d401811f8f1dacb7981be0418314b6073cc3e55378def063");
 var meshGroup=await Group(412,6624,"973c4a7619c95764aeb1a0d7a266d68b0f1298f5faf847bca25efa4b7a1cf448");
 var childCollection=await Collection(106,622,"b37881fb2470c52104a663454d9feb7ac0acfb2cd4ab09fb22d4ef1d7bc872ac");
 var meshCollection=await Collection(2,635,"1373641c290e03973965b8e4ccb91ca11e9d47618411b2e0aca372d8994baa99");
 using(var retained=budget.Reserve(65536L+(childGroup.Objects.Count+meshGroup.Objects.Count)*4096L,"compact fixture groups"))
 using(var registry=(SceneGameObjectRegistryIndex)Activator.CreateInstance(typeof(SceneGameObjectRegistryIndex),BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{snapshot,budget},null)!){
   var bind=typeof(SceneGameObjectRegistryIndex).GetMethod("BindSceneRootsAsync",BindingFlags.Instance|BindingFlags.NonPublic)!;
   await (Task)bind.Invoke(registry,new object[]{new HashSet<uint>{2432},resolver,token})!;
   var roots=(Dictionary<uint,GameObjectSceneRoot>)typeof(SceneGameObjectRegistryIndex).GetField("sceneRoots",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(registry)!;
   var root=roots.Single().Value;
   Check(root.Catalog.Ordinal==3852&&root.Scene.Ordinal==3853&&root.CatalogId==2432&&root.CatalogTableExtent.PayloadSha256=="7584a51cc8a790b9654105a2a6fc59c10c437de925cf899e174a45b591e27219"&&root.DependencySha256=="c47f0fde7bd550ac88fca73ce67c97500460b788af5add98d18e756892ffee9e","independent root/DEP exact");
   var graph=new GameObjectRegistryGraph(rev,new[]{childGroup,meshGroup},new[]{childCollection,meshCollection});
   var context=new MovieAliasTargetContextEvidence(MovieAliasTargetContextStatus.Text,0,"",1);
   var alias=new MovieAliasEntry(role,"retained exact alias context fixture",1){NestedKey=new MovieAliasNestedKeyEvidence(MovieAliasNestedKeyStatus.Unique,childGuid,1){Context=context}};
   var targetResolution=graph.Resolve(childGuid,context,rev);
   var meshResolution=graph.Resolve(meshGuid,context,rev);
   var typed=CinematicAuthoredPathEvidenceReader.Resolve(alias,targetResolution,rev,graph.Resolve,id=>id==2432?root:null);
   var link=new SceneScriptGameObjectLink(Id(269525),rev,"a7132339a53f422d9807843b4ba811d010aff48178f3eadbf3a96a3913da40ce",0,
       "0832d5138d5fcbce38d013a7907868bee85ae118b720e5dbb7baae8f7b459283",alias,GameObjectRegistryStatus.Unique,
       targetResolution.Declaration,childGroup,childCollection,meshResolution.Declaration,root)
       {TargetRegistryResolution=targetResolution,MeshRegistryResolution=meshResolution};
   var manifest=SceneAuthoredCaptureManifest.Create(new[]{link},root.Scene,rev,token);
   Check(manifest is {PrefixCount:2,TerminalCount:1,Partial:false},"actual cross-group exact targeted manifest");
   Check(typed.Status==CinematicAuthoredPathStatus.QualifiedSceneRoot&&typed.Evidence is not null&&typed.Evidence.Root is not null&&typed.Evidence.Child.Guid==childGuid&&typed.Evidence.Root.Mesh.Guid==meshGuid&&typed.Evidence.Child.Group.Ordinal==978&&typed.Evidence.Root.Mesh.Group.Ordinal==412&&typed.Evidence.Child.Collection.Ordinal==106&&typed.Evidence.Root.Mesh.Collection.Ordinal==2,"exact separate group/collection typed role path");
   Check(typed.Evidence.Path.Entries.Select(e=>(e.Type,e.Id)).SequenceEqual(new (uint,uint)[]{(2064,9430),(2207,47015),(2207,47389)}),"exact authored path entries");
   var duplicateGraph=new GameObjectRegistryGraph(rev,new[]{childGroup with {Objects=childGroup.Objects.Concat(childGroup.Objects.Where(o=>o.Guid==childGuid)).ToArray()},meshGroup},new[]{childCollection,meshCollection});
   Check(duplicateGraph.Resolve(childGuid,context,rev).Status==GameObjectRegistryStatus.Ambiguous,"duplicate declaration ambiguity");
   var physical=new List<SourceExtent>(); var rows=new List<SceneCatalogOccurrence>(); var path=new List<ResourceIdentity>();var parent=Matrix4x4.Identity;ResourceIdentity current=root.Scene;
   using var bindingResolver=new NativeCatalogBindingResolver();
   SceneHierarchy Hierarchy(NativeContainerLease lease){
      var d=lease.Directory;
      var nodes=d.Objects.Where(f=>f.NativeType==2002).Select(f=>new NodeRecordReader().Read(f,rev,lease.PhysicalExtents,token:token).Value).OfType<SceneNodeRecord>().ToArray();
      return new SceneHierarchyBuilder().Build(d,nodes,token:token);
   }
   foreach(uint native in new uint[]{47389,47015}){
     Check(snapshot.RequireRecord(current.Ordinal).Type==29,"exact next scene metadata body "+current.Ordinal);
     using var lease=await NativeContainerLease.OpenMetadataAsync(snapshot,current,budget,token,true);
     var d=lease.Directory;
     var matches=d.Objects.Where(f=>f.NativeType==2207&&f.NativeId==native).Take(2).ToArray();
     Check(matches.Length==1,"unique ENTCATLG "+native+" in "+current.Ordinal);
     var frame=matches[0];var nativeResolver=new NativeReferenceResolver(d);
     Check(new SceneEntityReader().TryRead(frame,out var entity,out _,token)&&entity!=null&&entity.Node?.ResourceType==2002,"exact ENTITY/NODE pair");
     Check(new SceneCatalogInstanceReader().TryRead(frame,entity,out var instance,out _,token)&&instance!=null,"exact ENTCATLG v2");
     var nodeResult=nativeResolver.Resolve(entity.Node);
     Check(nodeResult.Status==ReferenceStatus.Unique&&nodeResult.Candidates.Count==1,"unique typed NODE binding");
     using var scratch=budget.Reserve(1024L*1024+d.Objects.Count*10240L,"bounded exact hierarchy");
     var hierarchy=Hierarchy(lease);
     var node=hierarchy.Nodes.Single(n=>n.Identity==nodeResult.Candidates[0]);
     Check(node.TransformStatus==SceneTransformStatus.Available&&node.WorldTransform!=null&&SceneTransformMath.TryRead(node.WorldTransform,out _),"finite instance node transform");
     SceneTransformMath.TryRead(node.WorldTransform,out var local);
     Check(SceneCatalogOccurrenceLedger.TryCompose(local,parent,out var composed),"finite composed catalog transform");
     var row=await bindingResolver.ResolveAsync(snapshot,d,node.Identity,instance,token,nativeResolver);
     Check(row.Relationship.Evidence.Verified&&row.CompanionIdentity!=null&&row.CatalogExtent?.PayloadSha256!=null,"verified typed native catalog prefix and exact archive companion");
     path.Add(instance.Identity);
     var receipt=new SceneCatalogOccurrence(root.Scene,rev,uint.Parse(instance.Catalog.Id),row.CatalogIdentity,row.CompanionIdentity,node.Identity,path.ToArray(),composed,node.Record.PayloadExtent,instance.FieldExtents["Catalog"],row.CatalogExtent){ContainerWorld=local};
     rows.Add(receipt); physical.AddRange(lease.PhysicalExtents);physical.Add(receipt.CatalogTableExtent);
     Console.WriteLine("HOP "+instance.Identity.Key+" node="+node.Identity.Key+" catalog="+receipt.Catalog.Ordinal+"/"+receipt.CatalogId+" companion="+receipt.Companion.Ordinal+" table="+receipt.CatalogTableExtent.PayloadSha256+" world="+composed);
     current=receipt.Companion;parent=composed;
   }
   using(var terminalLease=await NativeContainerLease.OpenMetadataAsync(snapshot,current,budget,token,true)){
     var d=terminalLease.Directory;
     using var scratch=budget.Reserve(1024L*1024+d.Objects.Count*10240L,"bounded terminal hierarchy");
     var frames=d.Objects.Where(f=>f.NativeType==2064&&f.NativeId==9430).Take(2).ToArray();
     Check(frames.Length==1,"unique exact terminal type2064/id9430");
     var frame=frames[0];
     var nr=new NativeReferenceResolver(d);
     Check(new SceneEntityReader().TryRead(frame,out var entity,out _,token)&&entity!=null&&entity.ClassCount==4&&entity.Node?.ResourceType==2002&&System.Text.Encoding.ASCII.GetString(frame.RawPayload.Span.Slice(entity.NextClassOffset,8))=="TRANSFOR"&&System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(frame.RawPayload.Span[(entity.NextClassOffset+8)..])==2,"exact terminal TRANSFOR v2");
     var nodeRef=nr.Resolve(entity.Node);
     Check(nodeRef.Status==ReferenceStatus.Unique&&nodeRef.Candidates.Count==1,"unique terminal NODE");
     var hierarchy=Hierarchy(terminalLease);
     var node=hierarchy.Nodes.Single(n=>n.Identity==nodeRef.Candidates[0]);
     Check(node.TransformStatus==SceneTransformStatus.Available&&node.WorldTransform!=null&&SceneTransformMath.TryRead(node.WorldTransform,out _),"finite terminal NODE");
     SceneTransformMath.TryRead(node.WorldTransform,out var local);
     Check(SceneCatalogOccurrenceLedger.TryCompose(local,parent,out var world),"exact finite nested terminal world");
     var duplicateDir=d with {Objects=d.Objects.Concat(new[]{frame}).ToArray()};
     Check(duplicateDir.Objects.Where(f=>f.NativeType==2064&&f.NativeId==9430).Take(2).Count()==2,"duplicate terminal would be ambiguous, no fallback");
     Console.WriteLine("TERMINAL "+frame.Identity.Key+" NODE="+node.Identity.Key+" nodeExtent="+node.Record.PayloadExtent.Offset+":"+node.Record.PayloadExtent.Length+" ref="+entity.FieldExtents["Node"].Offset+":"+entity.FieldExtents["Node"].Length+" local="+local+" world="+world);
     foreach(var extent in terminalLease.PhysicalExtents)Console.WriteLine("TERMINAL PHYSICAL "+extent.RelativeSource+":"+extent.Offset+"+"+extent.Length+" SHA="+extent.PayloadSha256);
     var evidence=new SettledSceneCatalogEvidence(root.Scene,rev,rows,false,0,false);
     var legacy=SceneAuthoredPathProjection.Project(childGroup,childGuid,root,evidence,d,hierarchy,terminalLease.PhysicalExtents,token);
     Check(legacy.Status==SceneAuthoredPathStatus.Missing,"old direct same-group overload does not invent cross-group mesh");
     var projection=SceneAuthoredPathProjection.Project(link,evidence,d,hierarchy,terminalLease.PhysicalExtents,token);
     Check(projection.Receipt is {} exact&&exact.StoredWorld==world&&exact.Terminal==frame.Identity&&exact.Node==node.Identity&&
        exact.MeshGroup==meshGroup.Identity&&exact.Group==childGroup.Identity&&exact.RegistryBinding?.Root?.Mesh.Collection==meshCollection.Identity,
        "actual production cross-group projection exact composed transform and independent provenance");
     Check(SceneAuthoredPathProjection.Project(link,evidence,duplicateDir,hierarchy,terminalLease.PhysicalExtents,token).Status==SceneAuthoredPathStatus.Ambiguous,
        "actual projection rejects duplicate exact terminal");
     Check(SceneAuthoredPathProjection.Project(link with {MeshRegistryResolution=null},evidence,d,hierarchy,terminalLease.PhysicalExtents,token).Status==SceneAuthoredPathStatus.Unavailable,
        "actual missing independent mesh resolution refuses projection");
     var compact=new SceneAuthoredTerminalEvidence(d.Identity,rev,path.ToArray(),frame.Identity,9430,node.Identity,local,
         node.Record.PayloadExtent,entity.FieldExtents["Node"],terminalLease.PhysicalExtents);
     physical.AddRange(terminalLease.PhysicalExtents);
     var settled=evidence with {AuthoredTerminals=new[]{compact},TargetedOnly=true};
     Check(manifest!.IncludesTerminal(path,2064,9430)&&SceneAuthoredPathProjection.Project(link,settled,token).Receipt?.StoredWorld==world,
         "actual targeted compact witness matches direct cross-group projection");
     Check(SceneStoredTargetCensusReader.Analyze(new[]{link,link},root.Scene,rev,settled,physical,token:token).VerifiedTargets==1,
         "actual cross-group stored target census deduplicates aliases");
     var codec=typeof(PreparedSceneCodec).Assembly.GetType("Deviant.Browser.ScenePreparedCatalogEvidence")!;
     var pack=codec.GetMethod("Pack",BindingFlags.Static|BindingFlags.NonPublic)!;
     var restore=codec.GetMethod("Restore",BindingFlags.Static|BindingFlags.NonPublic)!;
     var owners=new List<IDisposable>();long beforeCache=budget.UsedBytes;
     try{
       var packed=pack.Invoke(null,new object[]{settled,rev,physical,token});
       var restored=(SettledSceneCatalogEvidence?)restore.Invoke(null,new object?[]{packed,root.Scene,rev,physical,snapshot,budget,owners,token});
       Check(restored is {TargetedOnly:true,ScopeComplete:false}&&SceneAuthoredPathProjection.Project(link,restored,token).Receipt?.StoredWorld==world,
          "actual pointer-free prepared witness roundtrip retains cross-group stored transform");
     }finally{foreach(var owner in owners)owner.Dispose();}
     Check(budget.UsedBytes==beforeCache,"actual prepared witness lease release");
   }
   registry.EnsureCurrent(snapshot);
 }
 Check(budget.UsedBytes==0,"all qualified fixture leases released");
 Console.WriteLine("PEAK "+budget.PeakBytes);
 }
}
