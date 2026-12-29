using System.Text;
using System.Buffers.Binary;
using Deviant.Formats.Animation;
using Deviant.Browser;
using Deviant.Archives;
using Deviant.Core;
using Deviant.Assets;
using Deviant.Export.Models;
using System.Numerics;

int checks=0;
void Assert(bool value,string reason){if(!value)throw new Exception(reason);checks++;}
void Reject(byte[] bytes){try{GameplayAnimationGraphReader.Decode(bytes);throw new Exception("Required malformed metadata was accepted.");}catch(InvalidDataException){checks++;}}
byte[] Fixture(bool duplicate=false,uint type=2033,bool duplicateContainer=false,uint version=37,bool wrongRowStride=false,bool kind1=false){
 using var output=new MemoryStream();using var bw=new BinaryWriter(output,Encoding.UTF8,true);
 void Tag(string label,uint version,byte[] body){bw.Write(Encoding.ASCII.GetBytes(label));bw.Write(version);bw.Write(body.Length);bw.Write(body);}
 byte[] Body(Action<BinaryWriter> fn){using var m=new MemoryStream();using var w=new BinaryWriter(m);fn(w);return m.ToArray();}
 Tag("COM_CONT",6,Body(w=>{w.Write(duplicateContainer?3:2);w.Write(29u);w.Write(71u);w.Write((byte)1);w.Write(907u);w.Write(42u);w.Write((byte)1);if(duplicateContainer){w.Write(29u);w.Write(72u);w.Write((byte)1);}}));
 Tag("LOADCONT",2,[]);
 Tag("MG_DATA_",version,Body(w=>{
  void Name(string s){var b=Encoding.UTF8.GetBytes(s);w.Write(b.Length);w.Write(b);}
  void Node(uint kind,ushort id,string name,uint index){w.Write(kind);w.Write(id);w.Write(0u);w.Write(uint.MaxValue);Name(name);w.Write(index);}
  w.Write(1u);w.Write(1u);Name("request");w.Write(1u);Name("parameter");w.Write(0.5f);
  for(int i=0;i<17;i++)w.Write(i==0?3u:0u);
  for(int i=0;i<40;i++)if(i<35||(i<=37&&version>=28)||(i==38&&version>=31)||(i==39&&version>=34))w.Write(i==0?1u:i==1&&kind1?1u:i==2?2u:0u);
  for(int i=0;i<13;i++)w.Write(0u);
  Node(2,0,"Idle_A",1);Node(0,1,"Not a clip",0);Node(2,2,"Idle_B",duplicate?1u:0u);
  w.Write(new byte[12]);for(int n=0;n<2;n++){w.Write(new byte[(version<32)^wrongRowStride?150:142]);w.Write(type);w.Write(80u);}
  w.Write(new byte[]{0xFE,0xED,0xFB,0xAE}); // unrelated later graph sections are untouched
 }));return output.ToArray();
}
foreach (float sign in new[]{-1f,1f})
{
 var sourceA=new Vector3(0,sign*89f,0);var sourceB=new Vector3(0,sign*91f,0);
 var qa=FbxEulerContinuity.ToRotation(sourceA);var qb=FbxEulerContinuity.ToRotation(sourceB);
 var ca=FbxEulerContinuity.ToCanonicalXyz(qa);var cb=FbxEulerContinuity.ToCanonicalXyz(qb);
 var continuous=FbxEulerContinuity.NearestEquivalent(cb,ca);
 Assert(FbxEulerContinuity.RotationError(FbxEulerContinuity.ToRotation(continuous),qb)<0.0001,"Equivalent endpoint orientation preserved");
 foreach(float fraction in new[]{.25f,.5f,.75f})
 {
  var predicted=FbxEulerContinuity.ToRotation(Vector3.Lerp(ca,continuous,fraction));
  var actual=Quaternion.Slerp(qa,qb,fraction);
  Assert(FbxEulerContinuity.RotationError(predicted,actual)<0.0001,"Euler branch crosses gimbal without false turn");
 }
}
var wrapA=new Vector3(0,0,179);var wrapB=new Vector3(0,0,-179);
Assert(Vector3.Distance(FbxEulerContinuity.NearestEquivalent(wrapB,wrapA),new(0,0,181))<0.001f,"Ordinary angle wrapping remains continuous");
foreach(float sign in new[]{-1f,1f})
{
 foreach(float pitch in new[]{89.99f,90f,90.01f})
 {
  var q=FbxEulerContinuity.ToRotation(new(27,sign*pitch,-41));
  var e=FbxEulerContinuity.ToCanonicalXyz(q);
  Assert(FbxEulerContinuity.RotationError(FbxEulerContinuity.ToRotation(e),q)<0.0001,"Near-singular canonical endpoint preserves orientation");
 }
}
var manyTurnsA=new Vector3(7200,0,0);var manyTurnsB=new Vector3(7202,0,0);
Assert(FbxEulerContinuity.RotationError(FbxEulerContinuity.InterpolateRotation(manyTurnsA,manyTurnsB,.5),FbxEulerContinuity.ToRotation(new(1,0,0)))<0.0001,"Stored multi-turn channels interpolate without a spurious turn");
var fixture=Fixture();var doc=GameplayAnimationGraphReader.Decode(fixture);
Assert(doc.ContainerNativeId==71,"typed container identity");Assert(doc.Labels.Count==2,"two graph usages");
Assert(doc.Labels[0].StoredName=="Idle_A"&&doc.Labels[0].GraphRowIndex==1&&doc.Labels[0].ClipNativeId==80,"explicit index, not source node order");
Assert(doc.Labels[1].StoredName=="Idle_B"&&doc.Labels[1].ClipNativeId==80,"many labels per clip");
var testIdentity=new ResourceIdentity("fixture",7,"dc-object/1/2033/80");
var testRow=new GameplayAnimationGraphRow(doc.Labels[0],testIdentity,"Verified graph reference",1.0f,30,79);
Assert(AssignedGameplayClipRequest.CanAttemptPlayback(testRow),"qualified exact playable metadata");
Assert(!AssignedGameplayClipRequest.CanAttemptPlayback(testRow with{ClipIdentity=null})&&
       !AssignedGameplayClipRequest.CanAttemptPlayback(testRow with{DurationSeconds=null})&&
       !AssignedGameplayClipRequest.CanAttemptPlayback(testRow with{DurationSeconds=float.PositiveInfinity})&&
       !AssignedGameplayClipRequest.CanAttemptPlayback(testRow with{FrameCount=1}),"missing or unsupported playback metadata stays disabled");
var assignedModel=new GameplayAssignedModel(new("fixture",1),new("fixture",2,"dc-object/3/2013/4"),5,4,new("fixture",6),8,new("fixture",9),10,"graph-hash");
var exactRequest=new AssignedGameplayClipRequest(new("fixture","revision"),assignedModel,doc.Labels[0].GraphRowIndex,"Idle_A",testIdentity,testRow.Selector!);
Assert(exactRequest.ExportClipName=="Idle_A"&&exactRequest.ExportFileLabel=="Character 4 - Idle_A","selected graph label retained in exported name");
Assert((exactRequest with{StoredGraphLabel="bad\nlabel"}).ExportClipName=="Archive clip 7:80","unsafe graph label retains numeric export fallback");
Reject(Fixture(duplicate:true));Reject(Fixture(type:2212));Reject(Fixture(duplicateContainer:true));Reject(fixture[..^5]);
foreach(uint version in new uint[]{29,30,32,33,37}){
 var old=GameplayAnimationGraphReader.Decode(Fixture(version:version));
 Assert(old.FormatVersion==version&&old.Labels.Count==2&&old.Labels.All(r=>r.ClipNativeId==80),$"v{version} exact native label/clip paths");
 Assert(Math.Abs(old.Labels[0].ReferenceOffset-old.Labels[1].ReferenceOffset)==(version<32?158:150),$"v{version} exact native row stride");
 Reject(Fixture(version:version,wrongRowStride:true));Reject(Fixture(version:version,kind1:true));
}
foreach(uint version in new uint[]{28,31,34,35,36,38})Reject(Fixture(version:version));
var wrongHeader=(byte[])fixture.Clone();BinaryPrimitives.WriteUInt32LittleEndian(wrongHeader.AsSpan(wrongHeader.AsSpan().IndexOf("MG_DATA_"u8)+8),29);Reject(wrongHeader);
var altered=(byte[])fixture.Clone();BinaryPrimitives.WriteUInt32LittleEndian(altered.AsSpan(12),uint.MaxValue);Reject(altered);
if(args.Length>0){
 var snapshot=await new ArchiveReader().OpenAsync(args[0]);
 if(args.Contains("--coverage")){
  int accepted=0,failed=0,usages=0; var resolver=new ArchiveResourceResolver(snapshot);
  foreach(var r in snapshot.Records.Where(r=>r.Type==GameplayAnimationGraphReader.ResourceType)){
   try{
    var bytes=await resolver.ReadAsync(new(snapshot.IndexContentId,r.Ordinal),0,checked((int)r.StoredSize));var g=GameplayAnimationGraphReader.Decode(bytes);
    var targets=snapshot.Records.Count(x=>x.Type==29&&x.Id==g.ContainerNativeId);
    if(targets!=1)throw new InvalidDataException("Non-unique archive container reference.");
    accepted++;usages+=g.Labels.Count;
   }catch(InvalidDataException error){failed++;Console.WriteLine($"Unsupported graph {r.Ordinal} ({r.Id}): {error.Message}");}
  }
  Assert(accepted==48&&failed==0&&usages==12140,"all retail graph versions exact prefix coverage");
  Console.WriteLine($"Graph metadata coverage: {accepted} supported, {failed} unsupported, {usages} named node-reference rows.");
  var budgetAll=new AssetMemoryBudget();using(var all=await GameplayAnimationBulkIndex.ReadAsync(snapshot,budgetAll)){
   Assert(all.Graphs.Count==48&&all.ExactRows==12140&&all.UniqueClips==5228&&all.UnresolvedRows==0&&all.Failures.Count==0,"all graph roots independently exact native member resolution");
   var versions=all.Graphs.Values.GroupBy(g=>g.FormatVersion).ToDictionary(g=>g.Key,g=>g.Count());Assert(versions.Count==5&&versions[29]==2&&versions[30]==2&&versions[32]==1&&versions[33]==3&&versions[37]==40,"all qualified graph version counts");
   foreach(var expected in new[]{(95831L,95832L,33u,103,69,"IDLE03",14777u,22589),(140732L,140733L,32u,99,70,"WALK45R",10280u,12818),(152428L,152429L,30u,54,37,"STD_CYC",224u,11887),(156822L,156823L,29u,3,3,"X9902X_TEAMMATES_PROTO_CT_X02CCONNOR_ATIC03",4114u,991),(158303L,158304L,33u,58,36,"STD_CYC",12902u,10600),(185938L,185939L,29u,203,51,"ROOT_ROTATION",219u,33946),(210050L,210051L,33u,309,125,"STD_CYC",5687u,59322),(233203L,233204L,30u,51,37,"STD",8u,11710)}){
    var graph=all.Graphs[expected.Item1];var first=graph.Rows.Single(r=>r.Label.GraphRowIndex==0);
    Assert(graph.Container.Ordinal==expected.Item2&&graph.FormatVersion==expected.Item3&&graph.Rows.Count==expected.Item4&&graph.Rows.Select(r=>r.ClipIdentity).Distinct().Count()==expected.Item5&&graph.Rows.All(r=>r.ClipIdentity is not null),"older exact graph/container membership "+expected.Item1);
    Assert(first.Label.StoredName==expected.Item6&&first.Label.ClipNativeId==expected.Item7&&first.Label.ReferenceOffset==expected.Item8&&first.Selector?.ExactMemberPath==$"dc-object/1/2033/{expected.Item7}","older exact native reference offset and member "+expected.Item1);
   }
   Console.WriteLine($"All {all.Graphs.Count} graphs: {all.ExactRows} exact references, {all.UniqueClips} unique clip members across five qualified versions.");
  }
  Assert(budgetAll.UsedBytes==0,"bulk graph budget drained");
 }
 foreach(var expected in new[]{(4299L,4300L,21,16,"STD_CYC",11510u),(9171L,9172L,421,241,"STD_COFFEECYC",3400u),(9176L,9177L,760,271,"STD_CYC",224u)}){
  var data=await new GameplayAnimationGraphInspector().ReadAsync(snapshot,expected.Item1,new AssetMemoryBudget(512L*1024*1024));
  Assert(data.Container.Ordinal==expected.Item2,"exact container");Assert(data.Rows.Count==expected.Item3,"real graph rows");Assert(data.Rows.Select(x=>x.ClipIdentity).Distinct().Count()==expected.Item4,"many-to-many graph usage");
  var first=data.Rows.Single(x=>x.Label.GraphRowIndex==0);Assert(first.Label.StoredName==expected.Item5&&first.Label.ClipNativeId==expected.Item6,"named graph usage");Assert(data.Rows.All(x=>x.ClipIdentity is not null),"unique typed member");
  Console.WriteLine($"Graph {expected.Item1}: {data.Rows.Count} verified usages, {data.Rows.Select(x=>x.ClipIdentity).Distinct().Count()} unique clips.");
 }
}
if(args.Length>0){
 var snapshot=await new ArchiveReader().OpenAsync(args[0]);var budget=new AssetMemoryBudget();
 var named=await new GameplayAnimationGraphInspector().ReadAsync(snapshot,29095,budget);
 var chosen=named.Rows.Where(r=>r.Label.ClipNativeId==3718).ToArray();
 Assert(chosen.Length==2&&chosen.Select(r=>r.Label.StoredName).Order().SequenceEqual(new[]{"DEFAULTSLO2_TOWALK135R","TOWALK135R"}),"actual previously played clip stored names");
 Assert(chosen.All(r=>r.Selector is {ContainerOrdinal:29096,NativeId:3718,ExactMemberPath:"dc-object/75/2033/3718"}),"named locator uses exact native member path");
 var choices=await CompatibleArchiveClipSession.ListAsync(snapshot,29096,budget);
 Assert(choices.Single(c=>c.Selector.NativeId==3718).Selector==chosen[0].Selector,"exact compatible playback selector equals named graph locator");
 Console.WriteLine($"Graph 29095: {named.Rows.Count} graph uses; TOWALK135R / DEFAULTSLO2_TOWALK135R -> 29096:3718.");
}
var identityA=new ResourceIdentity("fixture",11,"dc-object/0/2033/7");
var identityB=new ResourceIdentity("fixture",12,"dc-object/0/2033/7");
var sameLabel=new GameplayAnimationGraphLabel("Same",1,0,7,0,0);
var firstBulkRow=new GameplayAnimationGraphRow(sameLabel,identityA,"Verified",null,null,null);
var otherBulkRow=firstBulkRow with {ClipIdentity=identityB};
var graphFixture=new GameplayAnimationGraphInspection(new("fixture",1),new("fixture",11),new("fixture","stamp"),[firstBulkRow,firstBulkRow,firstBulkRow with {ClipIdentity=null}],"hash",0);
var graphFixture2=graphFixture with {Source=new("fixture",2),Container=new("fixture",12),Rows=[otherBulkRow]};
Assert(GameplayAnimationBulkIndex.CountUniqueClips([graphFixture,graphFixture2])==2,"bulk deduplicates exact identity, not numeric ID or same stored label across containers");
Console.WriteLine($"{checks} checks passed.");
