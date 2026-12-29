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
byte[] Fixture(bool duplicate=false,uint type=2033,bool duplicateContainer=false){
 using var output=new MemoryStream();using var bw=new BinaryWriter(output,Encoding.UTF8,true);
 void Tag(string label,uint version,byte[] body){bw.Write(Encoding.ASCII.GetBytes(label));bw.Write(version);bw.Write(body.Length);bw.Write(body);}
 byte[] Body(Action<BinaryWriter> fn){using var m=new MemoryStream();using var w=new BinaryWriter(m);fn(w);return m.ToArray();}
 Tag("COM_CONT",6,Body(w=>{w.Write(duplicateContainer?3:2);w.Write(29u);w.Write(71u);w.Write((byte)1);w.Write(907u);w.Write(42u);w.Write((byte)1);if(duplicateContainer){w.Write(29u);w.Write(72u);w.Write((byte)1);}}));
 Tag("LOADCONT",2,[]);
 Tag("MG_DATA_",37,Body(w=>{
  void Name(string s){var b=Encoding.UTF8.GetBytes(s);w.Write(b.Length);w.Write(b);}
  void Node(uint kind,ushort id,string name,uint index){w.Write(kind);w.Write(id);w.Write(0u);w.Write(uint.MaxValue);Name(name);w.Write(index);}
  w.Write(1u);w.Write(1u);Name("request");w.Write(1u);Name("parameter");w.Write(0.5f);
  for(int i=0;i<70;i++)w.Write(i==0?3u:i==17?1u:i==19?2u:0u);
  Node(2,0,"Idle_A",1);Node(0,1,"Not a clip",0);Node(2,2,"Idle_B",duplicate?1u:0u);
  w.Write(new byte[12]);for(int n=0;n<2;n++){w.Write(new byte[142]);w.Write(type);w.Write(80u);}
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
  Console.WriteLine($"Graph metadata coverage: {accepted} supported, {failed} unsupported, {usages} named node-reference rows. Clip member resolution only tested on four selected sources.");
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
