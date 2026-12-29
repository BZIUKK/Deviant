using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Formats.Narrative;
using System.Text.Json;

var snapshot=await new ArchiveReader().OpenAsync(args[0]);
void Assert(bool ok,string label){if(!ok)throw new InvalidOperationException(label);Console.WriteLine($"PASS {label}");}
Assert(snapshot.IndexContentId=="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4","exact index identity");
var inspector=new MovieTimelineInspector();
var observedKeys=new Dictionary<(ulong ObjectId,ulong Context),string>();
bool IsExplicitEmptyContext(MovieAliasEntry entry,long rangeEnd)=>
    entry.NestedKey.Context is {Status:MovieAliasTargetContextStatus.Text,Identifier:0,StoredText:""} context&&
    context.ValueOffset>=rangeEnd;
foreach(var ordinal in new[]{9187,9190})
{
 var result=await inspector.ReadAsync(snapshot,new(snapshot.IndexContentId,ordinal),282,1268);
 Assert(result.Actions.Count==3&&result.Actions[2].Action.StoredDuration is null,$"actual exact range {ordinal}");
 Assert(result.Actions.Take(2).All(a=>a.AnimationResolution?.Status==ReferenceStatus.Unique)&&
    result.Actions.Take(2).Select(a=>a.AnimationResolution!.Candidates.Single().Ordinal).SequenceEqual(new long[]{9161,9188}),$"actual target resolution {ordinal}");
 Assert(result.AliasEvidence?.Qualified==true&&result.AliasEvidence.Entries.Count==4,$"actual bounded QD aliases {ordinal}");
 Assert(result.Actions.Take(2).All(a=>a.PrimaryAlias?.Status==MovieAliasResolutionStatus.Unique&&a.SecondaryAlias?.Status==MovieAliasResolutionStatus.Unique),$"actual both alias keys resolved {ordinal}");
 Assert(result.Actions[0].PrimaryAlias!.Candidates.Single().StoredName.Contains("Swat")&&result.Actions[1].PrimaryAlias!.Candidates.Single().StoredName.Contains("SwatGun"),$"actual actor/prop aliases {ordinal}");
 Assert(result.Actions[0].PrimaryAlias!.Key==result.Actions[1].SecondaryAlias!.Key,$"actual stored prop secondary is actor alias {ordinal}");
 Assert(result.Actions[0].SecondaryAlias!.Candidates.Single().StoredName.StartsWith("AdPose : "),$"actual pose alias independently resolved {ordinal}");
 var expected=ordinal==9187?new[]{0x5E6438A4028081BAul,0x9564983E6125FEE9ul,0x6F258EB6A4B5324Aul}:
    new[]{0x224EC3DCCC811D40ul,0xA216121F6B4FC02Cul,0x1265C2764B562429ul};
 var entries=new[]{result.Actions[0].PrimaryAlias!.Candidates.Single(),result.Actions[0].SecondaryAlias!.Candidates.Single(),
    result.Actions[1].PrimaryAlias!.Candidates.Single()};
 Assert(entries.All(e=>e.NestedKey.Status==MovieAliasNestedKeyStatus.Unique)&&
    entries.Select(e=>e.NestedKey.Key).SequenceEqual(expected.Select(x=>(ulong?)x)),$"actual exact scoped nested references {ordinal}");
 foreach(var entry in entries)
 {
    Assert(IsExplicitEmptyContext(entry,result.RangeEnd),$"actual explicit empty AliasTarget.Context {ordinal}");
    observedKeys.Add((entry.NestedKey.Key!.Value,entry.NestedKey.Context.Identifier!.Value),entry.StoredName);
    Assert(entry.NestedKey.ValueOffset>=result.RangeEnd,$"nested reference lies in optional QD trailer {ordinal}");
 }
 Console.WriteLine(JsonSerializer.Serialize(new {ordinal,result.RangeStart,result.RangeEnd,result.Document.ListSha256,actions=result.Actions.Count,finite=result.Actions.Count(a=>a.Action.StoredDuration.HasValue),
 aliases=result.Actions.Take(2).Select(a=>new{a.Action.StoredScriptName,a.PrimaryAlias,a.SecondaryAlias})}));
}
foreach(var (ordinal,aliasCount) in new[]{(9300,90),(22138,89),(22152,90)})
{
 var comparison=await inspector.ReadAsync(snapshot,new(snapshot.IndexContentId,ordinal),281,1294);
 Assert(comparison.AliasEvidence?.Qualified==true&&comparison.AliasEvidence.Entries.Count==aliasCount,$"actual {aliasCount}-alias comparison script {ordinal}");
 var renamed=0;
 foreach(var item in observedKeys)
 {
  var matches=comparison.AliasEvidence!.Entries.Where(e=>e.NestedKey.Status==MovieAliasNestedKeyStatus.Unique&&
   e.NestedKey.Key==item.Key.ObjectId&&e.NestedKey.Context.Identifier==item.Key.Context&&IsExplicitEmptyContext(e,comparison.RangeEnd)).ToArray();
  Assert(matches.Length==1,$"exact independent AliasTarget ObjectId/Context pair {ordinal}/{item.Key.ObjectId:X16}");
  if(matches[0].StoredName!=item.Value)renamed++;
  Console.WriteLine(JsonSerializer.Serialize(new{ordinal,key=$"{item.Key.ObjectId:X16}",context=item.Key.Context,
      origin=item.Value,comparison=matches[0].StoredName,comparisonOffset=matches[0].NestedKey.ValueOffset,
      contextOffset=matches[0].NestedKey.Context.ValueOffset}));
 }
 Assert(renamed==2,$"exact ObjectId/Context pairs survive two renamed script-local aliases in {ordinal}");
}
var id=new ResourceIdentity(snapshot.IndexContentId,9187);
async Task Reject(long start,long end,string label)
{
 try{await inspector.ReadAsync(snapshot,id,start,end);}catch(InvalidDataException){Assert(true,label);return;}
 throw new InvalidOperationException(label);
}
await Reject(283,1268,"wrong MOV_MISC offset rejected");
await Reject(282,1267,"truncated explicit range rejected");
await Reject(282,1269,"extra byte / wrong declared range rejected");
try{await inspector.ReadAsync(snapshot,id,282,1268,new CancellationToken(true));throw new InvalidOperationException("cancel ignored");}
catch(OperationCanceledException){Assert(true,"honor cancellation");}
try{await inspector.ReadAsync(snapshot,new("foreign",9187),282,1268);throw new InvalidOperationException("foreign index accepted");}
catch(ArgumentException){Assert(true,"foreign revision rejected");}

foreach(var (ordinal,offset,nextStart,nextEnd) in new[]{(238101,543,823,1195),(238437,550,829,1201)})
{
 var source=snapshot.Records.Single(r=>r.Ordinal==ordinal);
 var bound=Math.Min(source.StoredSize,offset+1024*1024L);
 var shot=await inspector.ReadAsync(snapshot,new(snapshot.IndexContentId,ordinal),offset,bound,allowPrefix:true);
 var first=shot.Actions[0].Action;var second=shot.Actions[1].Action;
 Assert(shot.Document.DeclaredActionCount==22&&first.TimeControl is {StoredDuration:33333.332f,FadeInTime:0,FadeOutTime:0,RatioTarget:.2f,UseSystemTimeRaw:0}&&first.TimeControl.RatioVariableKey1!=0&&first.TimeControl.RatioVariableKey2!=0,"actual 22-element TimeControl fields "+ordinal);
 Assert(first.EndOffset+offset==nextStart&&second.StartOffset+offset==nextStart&&second.EndOffset+offset==nextEnd&&second.AnimationReference==new MovieTypedReference(2033,38257),"actual exact contiguous next play-animation reference "+ordinal);
 Assert(shot.Document.Complete&&shot.Actions.Count==22&&shot.Document.BlockedAction is null&&shot.Document.ListEnd+offset==(ordinal==238101?7725:7731)&&shot.AliasEvidence?.Qualified!=true,"actual complete 22-action chase list exact source end, no fabricated trailer "+ordinal);
 var strict=await inspector.ReadAsync(snapshot,new(snapshot.IndexContentId,ordinal),offset,ordinal==238101?7725:7731);
 Assert(strict.Document.Complete&&strict.Document.ListSha256==shot.Document.ListSha256,"strict explicit full chase list agrees with bounded prefix "+ordinal);
 var pc=shot.Actions.Skip(9).Take(2).ToArray();var drift=ordinal==238101?0:6;
 Assert(pc.Length==2&&pc[0].Action.StartOffset+offset==3563+drift&&pc[0].Action.EndOffset+offset==3864+drift&&pc[1].Action.StartOffset+offset==3864+drift&&pc[1].Action.EndOffset+offset==4165+drift,"actual two contiguous PPCA actions exact frame ends "+ordinal);
 Assert(pc.All(x=>x.Action.ParameterControl is {SoundRtpc:{Type:1025,Id:170},EntityAsSoundComponent:{Type:0,Id:0},CurveName:"Value",CurveKeys.Count:3,UseCurrentValueRaw:0,UnknownByte:1,CurveFlagRaw:1,StoredDurationRaw:35133,UnknownWord:1}&&x.ParameterRtpcResolution is {Status:ReferenceStatus.Unique,Candidates.Count:1} r&&r.Candidates[0].Ordinal==238105&&x.ParameterEntityComponentResolution is null),"actual exact typed RTPC and absent component distinct from raw entity keys "+ordinal);
 Assert(pc[0].Action.ParameterControl!.CurveKeys.Select(k=>k.PositionValue).SequenceEqual(new[]{60f,80f,30f})&&pc[1].Action.ParameterControl!.CurveKeys.Select(k=>k.PositionValue).SequenceEqual(new[]{60f,90f,30f})&&pc.Select(p=>p.Action.ParameterControl!.EntityKey).SequenceEqual(ordinal==238101?new[]{0x52A71CF706209D89ul,0x1A974AEB43C7825Eul}:new[]{0x97A8CC32DD27F568ul,0xE538AB611CBE6E5Ful}),"actual exact stored RTPC curve values and distinct full entity keys "+ordinal);
 var soundRows=shot.Actions.Skip(5).Take(4).ToArray();
 Assert(soundRows.Length==4&&soundRows.Select(a=>a.Action.SoundControl?.SourceReference.Id).SequenceEqual(new uint?[]{15137,15140,15136,15139})&&soundRows.All(a=>a.Action.SoundControl?.Parameters.Single().StoredParameterName=="BRICK_VOLUME"&&a.SoundResolution?.Status==ReferenceStatus.Unique)&&soundRows.Select(a=>a.SoundResolution!.Candidates.Single().Ordinal).SequenceEqual(new long[]{238104,234154,238103,234153}),"actual four exact sound-action frames and typed archive identities "+ordinal);
 Console.WriteLine(JsonSerializer.Serialize(new {ordinal,shot.Document.StoredMovieName,shot.Document.DeclaredActionCount,qualified=shot.Actions.Count,absoluteStop=shot.Document.ListEnd+offset,shot.Document.BlockedAction,first.TimeControl,clip=second.AnimationReference,curves=pc.Select(x=>x.Action.ParameterControl)}));
}
var funFair=new ResourceIdentity(snapshot.IndexContentId,232613);
var condition=await inspector.ReadAsync(snapshot,funFair,513,849);
Assert(condition.Document.Complete&&condition.Document.DeclaredActionCount==1&&condition.Document.StoredMovieName=="CONDITION_2"&&condition.Actions.Single().Action is {NativeClass:"MOVIE_SCRIPT_CONDITION",StartOffset:72,EndOffset:336,ScriptCondition:{RawConditionKey1:0x20664C1F33DD2617,RawConditionKey2:0x8B274BDE352E90D5}},"actual complete 1-element condition exact extent and raw keys");
var funFairRow=snapshot.Records.Single(r=>r.Ordinal==232613);
var overThere=await inspector.ReadAsync(snapshot,funFair,4882,Math.Min(funFairRow.StoredSize,4882+1024*1024L),allowPrefix:true);
Assert(overThere.Document.StoredMovieName=="OverThere01"&&overThere.Document.DeclaredActionCount==21&&overThere.Actions.Count>=2&&overThere.Actions[0].Action is {NativeClass:"PLAY_SCRIPT_TOP",ScriptTop.StringId:"TopStopLutherDial"}&&overThere.Actions[1].Action is {NativeClass:"PLAY_SCRIPT_TOP",ScriptTop.StringId:"TopOverThere"}&&overThere.Actions[0].Action.StartOffset+4882==4954&&overThere.Actions[0].Action.EndOffset+4882==5157&&overThere.Actions[1].Action.EndOffset+4882==5350,"actual two exact contiguous marker StringID frames");
var res=new ArchiveResourceResolver(snapshot);var conditionBytes=await res.ReadAsync(funFair,21366,228);
var independent=new MovieTimelineReader().DecodeAction(4288,conditionBytes,0);
Assert(independent.EndOffset==228&&independent.ScriptCondition is {RawConditionKey1:0xE9575D350C4BD69F,RawConditionKey2:0xA573E1544813BEC1},"independent actual condition frame exact extent before next FBC action");
Console.WriteLine(JsonSerializer.Serialize(new{Ordinal=232613,condition=condition.Document.StoredMovieName,conditionEnd=condition.RangeStart+condition.Document.ListEnd,markerList=overThere.Document.StoredMovieName,declared=overThere.Document.DeclaredActionCount,qualified=overThere.Actions.Count,absoluteStop=overThere.RangeStart+overThere.Document.ListEnd,overThere.Document.BlockedAction}));
var funFairEvent=await inspector.ReadAsync(snapshot,funFair,16919,Math.Min(funFairRow.StoredSize,16919+1024*1024L),allowPrefix:true);
var camera=funFairEvent.Actions.First().Action;
Assert(funFairEvent.Document.StoredMovieName=="LookForFunFair"&&funFairEvent.Document.DeclaredActionCount==86&&
 funFairEvent.Actions.Count==21&&funFairEvent.Document.BlockedAction is {Index:21,ClassId:0x1045} block&&block.Offset+16919==25595,
 "actual LookForFunFair exact 21/86 contiguous; stops before class1045 at25595");
Assert(camera.StartOffset+16919==16994&&camera.EndOffset+16919==17220&&camera.StoredScriptName=="CamSys Event"&&
 camera.CameraSystemEvent is {TagExpressionText:"introparc",CamSysInterpolationRaw:0,UseZoningRaw:0,HelperVersion:3,Mode:0,AngleYaw:0,AnglePitch:0,SnapToQuarterRaw:0,QuarterAngleOffset:0} ev&&
 ev.PayloadOffset+16919==17171&&ev.GlobalPosComponents.Count==4&&ev.GlobalPosComponents.All(v=>v==0)&&ev.TagExpression.Span.SequenceEqual("introparc"u8)&&
 funFairEvent.Actions[1].Action.ScriptTop?.StringId=="TopEnd"&&funFairEvent.Actions.Skip(2).Take(5).All(a=>a.Action.SoundControl is not null),
 "actual first event exact settings/extent followed by marker and five sound actions");
var otherSource=new ResourceIdentity(snapshot.IndexContentId,39431);
var otherBytes=await res.ReadAsync(otherSource,3019,248);
var otherCamera=new MovieTimelineReader().DecodeAction(4288,otherBytes,0);
Assert(otherCamera.EndOffset==232&&otherCamera.CameraSystemEvent is {TagExpressionText:"outbedwardrobe1",CamSysInterpolationRaw:0,UseZoningRaw:1,HelperVersion:3,Mode:0}&&
 otherBytes.AsSpan(232,16).SequenceEqual(new byte[]{0x40,0x12,0,0,6,0,0,0,0x43,0x4f,0x4d,0x5f,0x43,0x4f,0x4e,0x54}),
 "independent actual camera event39431 exact extent and next native frame anchor");
var hoodOff=funFairEvent.Actions[7].Action;
var hoodOn=funFairEvent.Actions[8].Action;
Assert(hoodOff.StartOffset+16919==19003&&hoodOff.EndOffset+16919==19212&&hoodOn.StartOffset+16919==19212&&hoodOn.EndOffset+16919==19419&&
 hoodOff.InvokeFxEvent is {TargetKey:0x66C13C05F53E1BD0,FXEventName:"HOOD_OFF",StoredPair:{Type:0,Id:0},FXFullPath:""}&&
 hoodOn.InvokeFxEvent is {TargetKey:0x66C13C05F53E1BD0,FXEventName:"HOOD_ON",StoredPair:{Type:0,Id:0},FXFullPath:""},
 "actual two contiguous FX event invocations exact target, names, absent pair and boundary");
var dynamicCloth=funFairEvent.Actions[9].Action;var skinCloth=funFairEvent.Actions[10].Action;
Assert(dynamicCloth.StartOffset+16919==19419&&dynamicCloth.EndOffset+16919==19633&&skinCloth.StartOffset+16919==19633&&skinCloth.EndOffset+16919==19841&&
 dynamicCloth.ClothState is {EntityKey:0xE24E912719812319,StoredDurationRaw:3333,FadeInDurationRaw:0,Setup:"BAG",State:"dynamic",ExecutionRaw:0,FadeInDistance:0}&&
 skinCloth.ClothState is {EntityKey:0xE24E912719812319,StoredDurationRaw:3566,FadeInDurationRaw:0,Setup:"BAG",State:"skin",ExecutionRaw:0,FadeInDistance:0},
 "actual two exact BAG states, raw entity/durations/fade/Execution and contiguous ends");
Assert(funFairEvent.Actions.Skip(11).Take(5).All(a=>a.Action.InvokeFxEvent is {TargetKey:0xDF0192C5669018ED,FXEventName:""} fx&&
 fx.FXFullPath!.StartsWith("_FUN_FAIR_OUTSIDE_:qdInstance1|_FXS_FUNFAIROUTSIDE_:qdInstance1|Evt_SNOWSTEP_"))&&
 funFairEvent.Actions[16].Action is {ScriptCondition:{RawConditionKey1:0xE9575D350C4BD69F,RawConditionKey2:0xA573E1544813BEC1}} conditionAction&&
 conditionAction.StartOffset+16919==21366&&conditionAction.EndOffset+16919==21594,
 "five explicit full-path FX invocations and condition now contiguous; no inferred event target");
var marcheAction=funFairEvent.Actions[17].Action;
var marche=marcheAction.Shot!.Shots.Single();
Assert(marcheAction.StartOffset+16919==21594&&marcheAction.EndOffset+16919==24152&&marcheAction.StoredScriptName=="Shot - MS1"&&
 marche is {RawKey1:0,RawKey2:0,HelperVersion:7,Primary:{Name:"MARCHE2",Identifier:"{9b9081fd-ae02-45c7-8395-46737e7c0a11}"}}&&
 marche.Primary.Curves.Select(c=>c.Name).SequenceEqual(new[]{"Pos X","Pos Y","Pos Z","Rot X","Rot Y","Rot Z","Fov","Focus Plane","F-Stop","Additional CU Intensity"})&&
 marche.Primary.Curves.Sum(c=>c.Keys.Count)==18&&marche.Primary.Curves[2].Keys[0].PositionValue==-260.9272766113281f&&
 marche.Primary.Curves[2].Keys[1].PositionValue==-258.0469970703125f&&marche.Primary.Curves[2].Keys[1].PositionTime==4.133335113525391f&&
 marche.Secondary.Select(s=>s.CurveBlock.Name).SequenceEqual(new[]{"RIM","MOON","FILL"})&&marche.Secondary.All(s=>s.HelperVersion==11),
 "actual MARCHE2 exact stored shot UUID/name, ten channels/18 keys, sample positions/time values and three secondary groups");
var signatures=new byte[]{0x40,0x12,0,0,6,0,0,0,0x43,0x4f,0x4d,0x5f,0x43,0x4f,0x4e,0x54};
int quakeTotal=0;
int qualifiedCurves=0,constantCurves=0,emptyCurves=0,relativeShots=0;
int fxTotal=0,shotTotal=0,shotEntries=0,primaryCurves=0,primaryKeys=0,secondaryGroups=0,secondaryCurves=0,secondaryKeys=0,shotAnchors=0,shotStandaloneZero=0;
foreach(var (ordinal,expected,expectedSha) in new[]{(232613,7,"75e332e1cdffdc81d5a36cc1d48dde04626603a3c5c992fc456e8bec166ec71b"),
 (39431,4,"fdd8f5996979f20eab6c3df157e5659b86898ed84ea0d2e164ab0cd1542e67ea"),
 (232195,20,"76979aee2cbc283756ba75223276003c34fa266d05a5841660cef7e5bf0268a4")})
{
 var src=snapshot.Records.Single(r=>r.Ordinal==ordinal);if(src.StoredSize>MovieTimelineReader.MaximumBulkInputBytes)throw new InvalidDataException("Directed FX control exceeds bound");
 var data=await res.ReadAsync(new(snapshot.IndexContentId,ordinal),0,checked((int)src.StoredSize));
 Assert(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant()==expectedSha,"exact directed FX script hash "+ordinal);
 var directed=new List<MovieTimelineAction>();var timelineReader=new MovieTimelineReader();
 int scan=0;
 while(scan<=data.Length-signatures.Length)
 {
  int rel=data.AsSpan(scan).IndexOf(signatures);if(rel<0)break;
  int at=scan+rel;scan=at+signatures.Length;
  var fxFrame=timelineReader.DecodeActionFromSnapshot(4288,data,at);
  Assert(fxFrame.InvokeFxEvent is {StoredPair:{Type:0,Id:0},UnknownText:""}&&fxFrame.EndOffset+16<=data.Length&&
   data.AsSpan(fxFrame.EndOffset+8,8).SequenceEqual("COM_CONT"u8),"directed FX exact v4 frame end and next object "+ordinal+":"+at);
  directed.Add(fxFrame);
 }
 Assert(directed.Count==expected,"directed independently framed FX count "+ordinal);
 var clothSignature=new byte[]{0x30,0x10,0,0,6,0,0,0,0x43,0x4f,0x4d,0x5f,0x43,0x4f,0x4e,0x54};
 var clothFrames=new List<MovieTimelineAction>();scan=0;
 while(scan<=data.Length-clothSignature.Length)
 {
  int rel=data.AsSpan(scan).IndexOf(clothSignature);if(rel<0)break;
  int at=scan+rel;scan=at+clothSignature.Length;
  var frame=timelineReader.DecodeActionFromSnapshot(4288,data,at);
  Assert(frame.ClothState is not null&&frame.EndOffset+16<=data.Length&&data.AsSpan(frame.EndOffset+8,8).SequenceEqual("COM_CONT"u8),
   "directed exact cloth frame end and next object "+ordinal+":"+at);
  clothFrames.Add(frame);
 }
 Assert(clothFrames.Count==(ordinal==232613?2:0),"directed cloth class count (other scripts are negative controls) "+ordinal);
 var shotSignature=new byte[]{0xbc,0x0f,0,0,6,0,0,0,0x43,0x4f,0x4d,0x5f,0x43,0x4f,0x4e,0x54};
 var shotFrames=new List<MovieTimelineAction>();scan=0;
 while(scan<=data.Length-shotSignature.Length)
 {
  int rel=data.AsSpan(scan).IndexOf(shotSignature);if(rel<0)break;
  int at=scan+rel;scan=at+shotSignature.Length;
  var frame=timelineReader.DecodeActionFromSnapshot(4288,data,at);
  Assert(frame.Shot is {OptionalShotRaw:0}&&frame.EndOffset+16<=data.Length,"directed exact v3 shot action "+ordinal+":"+at);
  if(data.AsSpan(frame.EndOffset+8,8).SequenceEqual("COM_CONT"u8))shotAnchors++;
  else
  {
   Assert(ordinal==232613&&at==60406&&frame.EndOffset==61075&&data[frame.EndOffset]==0&&
    data.AsSpan(frame.EndOffset+1,16).SequenceEqual(new byte[]{0xbf,0x0f,0,0,6,0,0,0,0x43,0x4f,0x4d,0x5f,0x43,0x4f,0x4e,0x54}),
    "exact shot end leaves standalone zero before FBF; no extra byte consumed");
   shotStandaloneZero++;
  }
  var entries=frame.Shot!.Shots;
  foreach(var e in entries)
  {
   if(e.RawKey!=0)relativeShots++;
   foreach(var c in e.Primary.Curves)
   {
    var sample=MovieShotCurveSampler.Create(c);
    if(c.Keys.Count==0){if(sample is not null)throw new Exception("empty curve accepted");emptyCurves++;continue;}
    if(sample is null)throw new Exception("actual monotone primary curve refused");
    if(c.Keys.Count==1)constantCurves++;else qualifiedCurves++;
    foreach(var key in c.Keys)if(sample.Sample(key.PositionTime)!=key.PositionValue)throw new Exception("exact source key changed");
   }
  }
  shotEntries+=entries.Count;primaryCurves+=entries.Sum(e=>e.Primary.Curves.Count);
  primaryKeys+=entries.Sum(e=>e.Primary.Curves.Sum(c=>c.Keys.Count));secondaryGroups+=entries.Sum(e=>e.Secondary.Count);
  secondaryCurves+=entries.Sum(e=>e.Secondary.Sum(g=>g.CurveBlock.Curves.Count));
  secondaryKeys+=entries.Sum(e=>e.Secondary.Sum(g=>g.CurveBlock.Curves.Sum(c=>c.Keys.Count)));
  shotFrames.Add(frame);
 }
 Assert(shotFrames.Count==(ordinal==232613?10:ordinal==39431?6:31),"directed complete shot action count "+ordinal);
 if(ordinal==39431)
  Assert(shotFrames.Single(a=>a.StartOffset==3699) is {EndOffset:8468,Shot.Shots.Count:1} flyer&&
   flyer.Shot!.Shots[0] is {Primary.Name:"MPARflyer",Secondary.Count:6},"independent actual MPARflyer exact shot extent and six secondary groups");
 if(ordinal==232195)
  Assert(shotFrames.Single(a=>a.StartOffset==12104) is {EndOffset:12768,Shot.Shots.Count:1} simple&&
   simple.Shot!.Shots[0] is {Primary.Name:"1",Secondary.Count:0}&&shotFrames.Count(a=>a.Shot!.Shots.Count==0)==4,
   "independent actual simple shot and four explicit empty shot arrays");
 var quakeSig=new byte[]{0x34,0x10,0,0,6,0,0,0,0x43,0x4f,0x4d,0x5f,0x43,0x4f,0x4e,0x54};
 int quakeCount=0;scan=0;
 while(scan<=data.Length-quakeSig.Length)
 {
  int rel=data.AsSpan(scan).IndexOf(quakeSig);if(rel<0)break;
  int at=scan+rel;scan=at+quakeSig.Length;var qframe=timelineReader.DecodeActionFromSnapshot(4288,data,at);
  if(qframe.CameraQuake is not {BaseHelper:0,NoiseHelper:0,RawBaseFlag:0,RawNoiseFlag:0,RawOuterFlag:0,NoiseRows.Count:6,RawNoiseVectors.Count:8,RawNoiseTail.Count:4,RawOuterFloats.Count:3}||qframe.EndOffset+16>data.Length||!data.AsSpan(qframe.EndOffset+8,8).SequenceEqual("COM_CONT"u8))throw new Exception("Exact quake envelope failed "+ordinal+":"+at);
  quakeCount++;
 }
 Assert(quakeCount==(ordinal==232613?69:ordinal==39431?10:185),"all independent exact camera quake envelopes "+ordinal+": "+quakeCount);quakeTotal+=quakeCount;
 shotTotal+=shotFrames.Count;
 if(ordinal==232613)
 {
  var full=directed.Single(a=>a.StartOffset==19841);
  Assert(full.EndOffset==20152&&full.InvokeFxEvent is {TargetKey:0xDF0192C5669018ED,FXEventName:"",FXFullPath:"_FUN_FAIR_OUTSIDE_:qdInstance1|_FXS_FUNFAIROUTSIDE_:qdInstance1|Evt_SNOWSTEP_FADE_ON_TO_OFF"},
   "independent exact OUTSIDE full-path event and raw target; no resolved NODE");
  Assert(directed.Count(a=>a.InvokeFxEvent!.FXFullPathBytes.Length>0)==5,"five actual stored full-path events in directed OUTSIDE script");
 }
 if(ordinal==232195)
  Assert(directed.Single(a=>a.StartOffset==6301).InvokeFxEvent is {TargetKey:0x74754F64B220FF2E,FXEventName:"Evt_SNOW_CAM_CYCLO_ON"}&&
   directed.Single(a=>a.StartOffset==6536).InvokeFxEvent is {TargetKey:0x74754F64B220FF2E,FXEventName:"Evt_SNOW_CAM_CYCLO_OFF"},
   "actual CYCLO named ON/OFF raw target keys, no node link");
 fxTotal+=directed.Count;
}
Assert(fxTotal==31,"31 exact independently framed FX controls across three directed scripts");
Assert(shotTotal==47&&shotEntries==43&&primaryCurves==449&&primaryKeys==1182&&secondaryGroups==145&&secondaryCurves==1450&&secondaryKeys==1470&&shotAnchors==46&&shotStandaloneZero==1,
 "47 exact directed shot actions,43 entries,449 primary channels/1182 keys,145 secondary groups/1450 channels/1470 keys,46 object anchors and one standalone zero");
var firstQuake=funFairEvent.Actions[18].Action;
Assert(firstQuake.StartOffset+16919==24152&&firstQuake.EndOffset+16919==24639&&firstQuake.StoredScriptName=="SOFT EPAULE EMOTIONNAL.pst"&&firstQuake.CameraQuake is {ModifierName:"DYNAMIC_OBJECT_54",RawBaseWord:100,Identifier:"{77b5e8df-3935-44c0-ba21-adb0e401c5ec}"}&&firstQuake.CameraQuake.NoiseRows[3] is {RawFirst:.186f,RawSecond:1.2f,RawMode:5,RawThird:.4f}&&firstQuake.CameraQuake.RawOuterFloats.SequenceEqual(new[]{72400f,0,0})&&funFairEvent.Actions[19].Action.EndOffset+16919==25117&&funFairEvent.Actions[20].Action.EndOffset+16919==25595&&quakeTotal==264,"exact three contiguous actual quakes and all264 independent envelopes");
Assert(qualifiedCurves==279&&constantCurves==127&&emptyCurves==43&&relativeShots==22,"all exact 279 monotone,127 constant,43 empty and22 target-relative primary shot profiles");
var independentMidpoints=new[]{1.01464056968689,1.17136859893799,-259.48713684082,1.36209577322006,-129.558006286621,0.736375898122788,37.9999771118164,5.65354084968567,3.99999260902405};
Assert(marche.Primary.Curves.Take(9).Select((c,i)=>Math.Abs(MovieShotCurveSampler.Create(c)!.Sample(2.0666675567627)-independentMidpoints[i])<1e-5).All(v=>v),"actual MARCHE2 nine raw midpoint channels match independent cubic solution");
Console.WriteLine(JsonSerializer.Serialize(new{LookForFunFair=funFairEvent.Document.StoredMovieName,Known=funFairEvent.Actions.Count,Declared=funFairEvent.Document.DeclaredActionCount,Stop=funFairEvent.RangeStart+funFairEvent.Document.ListEnd,Tag=camera.CameraSystemEvent!.TagExpressionText,OtherTag=otherCamera.CameraSystemEvent!.TagExpressionText}));
if(args.Length>1&&args[1]=="--bulk")
 await TimelineBulkCensus.RunAsync(snapshot);