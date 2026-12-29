using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;
using System.Security.Cryptography;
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
var qualifiedTimes=funFairEvent.Actions.Select(row=>row.Action).ToArray();
Assert(qualifiedTimes.Count(a=>a.PhysicalTiming.DurationSeconds.HasValue)==85&&qualifiedTimes[85].StoredEnd==-1&&qualifiedTimes[85].PhysicalTiming.EndSeconds is null,"actual86 native v6 elapsed intervals85 and negative unspecified end preserved");
var animations=qualifiedTimes.Where(a=>a.AnimationTiming is not null).ToArray();
Assert(animations.Length==22&&animations.All(a=>a.AnimationTiming is {Qualified:true,Loops:1,Speed:1,StartFrame:0})&&animations.Select(a=>a.AnimationTiming!.EndFrame).Distinct().Order().SequenceEqual(new[]{237f,382f,412f,563f}),"actual22 authored speed/loops/trim frames");
Assert(qualifiedTimes[31].PhysicalTiming is {StartSeconds:0,LocalOffsetSeconds:>7.233 and <7.234,EndSeconds:>3.566 and <3.567}&&qualifiedTimes[81].AnimationTiming is {EndFrame:382}&&qualifiedTimes[81].PhysicalTiming.LocalOffsetSeconds==4.8,"actual initial clock offset distinct from elapsed interval and stored fourth trim");
foreach(var (index,name,minimum,maximum) in new[]{(17,"MARCHE2",0f,4.133335113525391f),(37,"2 SHOT",-.03333282470703125f,3.9666671752929688f),(57,"TOPSHOT NEW",-.0666656494140625f,4.966667175292969f),(70,"Crane NEW",-.09999847412109375f,10.700004577636719f)})
{
 var action=qualifiedTimes[index];var entry=action.Shot!.Shots.Single();
 var curves=entry.Primary.Curves.Where(c=>c.Keys.Count>0).ToArray();
 var m=curves.Min(c=>c.Keys[0].PositionTime);var x=curves.Max(c=>c.Keys[^1].PositionTime);
 Assert(entry.Primary.Name==name&&entry.RawKey==0&&curves.Length==9&&m==minimum&&x==maximum&&action.PhysicalTiming.LocalOffsetSeconds==0&&
    action.PhysicalTiming.NominalForwardReference(m)?.Relation==(index==17?MovieCurveIntervalRelation.Within:MovieCurveIntervalRelation.Before)&&
    action.PhysicalTiming.NominalForwardReference(x)?.Relation==MovieCurveIntervalRelation.After,
    $"actual shot {name} primary seconds and distinct stored action pre/post-roll");
}
Assert(funFairEvent.Document.StoredMovieName=="LookForFunFair"&&funFairEvent.Document.DeclaredActionCount==86&&
 funFairEvent.Actions.Count==86&&funFairEvent.Document.Complete&&funFairEvent.Document.BlockedAction is null&&funFairEvent.Document.ListEnd+16919==60241,
 "actual LookForFunFair all86/86 exact contiguous ends at60241");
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
int quakeTotal=0,smoothTotal=0;
int cutsceneLists=0,cutscenePartial=0,cutsceneExactRefs=0;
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
 var smoothSig=new byte[]{0x45,0x10,0,0,6,0,0,0,0x43,0x4f,0x4d,0x5f,0x43,0x4f,0x4e,0x54};
 int smoothCount=0;scan=0;
 while(scan<=data.Length-smoothSig.Length)
 {
  int rel=data.AsSpan(scan).IndexOf(smoothSig);if(rel<0)break;
  int at=scan+rel;scan=at+smoothSig.Length;var frame=timelineReader.DecodeActionFromSnapshot(4288,data,at);
  if(frame.CameraSmoothing is not {ModifierPresent:1,BaseHelper:0,RawBaseFlag:0,RawSmoothFlags.Length:14,RawModifierFloats.Count:4,RawOuterFloats.Count:3}||frame.EndOffset+16>data.Length||!data.AsSpan(frame.EndOffset+8,8).SequenceEqual("COM_CONT"u8))throw new Exception("Exact smoothing envelope failed "+ordinal+":"+at);
  smoothCount++;
 }
 Assert(smoothCount==(ordinal==232613?9:ordinal==39431?0:5),"all independent exact camera smoothing envelopes "+ordinal+": "+smoothCount);smoothTotal+=smoothCount;
 if(ordinal==232613)Assert(data[60241]==0&&data.AsSpan(60242,16).SequenceEqual(new byte[]{0xbf,0x0f,0,0,6,0,0,0,0x43,0x4f,0x4d,0x5f,0x43,0x4f,0x4e,0x54}),"complete list exact end leaves separate zero before unrelated FBF frame");
 // Production candidate locator filter and the same EOF trailer qualification, using the already-read script.
 _=MovieCinematicBulkIndex.ParseOuterReferences(data,out int cutsceneBody);
 int cutsceneTrailer=MovieCinematicBulkIndex.FindTrailer(data,cutsceneBody)??throw new Exception("Directed exact trailer unavailable");
 string trailerHash=Convert.ToHexString(SHA256.HashData(data.AsSpan(cutsceneTrailer))).ToLowerInvariant();
 var cutsceneScript=new ResourceIdentity(snapshot.IndexContentId,ordinal);var cutsceneRevision=new SourceRevision(snapshot.IndexContentId,snapshot.PhysicalSourceStamp);
 var candidates=MovieCinematicBulkIndex.FindActions(timelineReader,data,cutsceneBody,cutsceneTrailer,CancellationToken.None,out _,out _);
 var aliases=MovieAliasEvidenceReader.ReadTrailer(data.AsMemory(cutsceneTrailer),cutsceneScript,cutsceneRevision,cutsceneTrailer,[new SourceExtent(snapshot.Volumes.Single(v=>v.Package==src.Package).RelativeName,src.Offset,src.StoredSize,expectedSha)]);
 // Fixture rows have real exact script/action/hash/clip/alias proof. No rig/preview admission is fabricated.
 var exactRows=candidates.Select(a=>{
  var alias=aliases.Resolve(a.StoredAliasKeys!.Value.Primary);
  return new CinematicActionReference(cutsceneScript,expectedSha,a.StartOffset,a.EndOffset,Convert.ToHexString(SHA256.HashData(a.EncodedAction.Span)).ToLowerInvariant(),a.StoredScriptName,a.StoredAliasKeys.Value,a.AnimationReference!.Value,null,new(false,null,"fixture does not qualify rig or clip decoding"),alias.Status,alias.Status==MovieAliasResolutionStatus.Unique?alias.Candidates.Single():null,null,null,null,cutsceneTrailer,trailerHash);
 }).ToArray();
 var cutBudget=new AssetMemoryBudget(128L*1024*1024);
 using(var catalog=new CinematicCutsceneCatalog(cutBudget))
 {
  catalog.CollectScript(cutsceneRevision,cutsceneScript,expectedSha,cutsceneBody,cutsceneTrailer,trailerHash,data,exactRows,0);
  Assert(catalog.IndexedScripts==1&&catalog.OmittedScripts==0&&catalog.RetainedBytes==cutBudget.UsedBytes&&catalog.Rows.All(r=>r.Script==cutsceneScript&&r.Revision==cutsceneRevision&&r.ExactIndexedAnimations.All(a=>exactRows.Any(x=>ReferenceEquals(x,a)))),"directed compact cutscene catalog retains original exact row references "+ordinal);
  var sameSceneLists=SceneLinkedTimelineReader.DiscoverFramedLists(data,cutsceneBody,cutsceneTrailer);
  Assert(sameSceneLists.Rejected==catalog.RejectedHeaders&&sameSceneLists.Lists.Select(r=>(r.Offset,r.End,r.Sha256,r.DeclaredCount,Qualified:r.Actions.Count,r.Complete)).SequenceEqual(catalog.Rows.Select(r=>(r.ListStart,r.ListEnd,r.ListSha256,r.DeclaredActions,r.QualifiedActions,r.Complete))),"shared framed visitor preserves existing scene list projection exactly "+ordinal);
  cutsceneLists+=catalog.Rows.Count;cutscenePartial+=catalog.Rows.Count(r=>!r.Complete);cutsceneExactRefs+=catalog.Rows.Sum(r=>r.ExactIndexedAnimations.Count);
  Console.WriteLine($"Directed cutscenes {ordinal}: {catalog.Rows.Count} named list frames, {catalog.Rows.Count(r=>r.Complete)} complete, {catalog.Rows.Count(r=>!r.Complete)} partial; {catalog.Rows.Sum(r=>r.ExactIndexedAnimations.Count)} exact animation rows.");
  if(ordinal==232613)
  {
   var ff=catalog.Rows.Single(r=>r.StoredName=="LookForFunFair");
   Assert(ff.ListStart==16919&&ff.ListEnd==60241&&ff.Complete&&ff.DeclaredActions==86&&ff.QualifiedActions==86&&ff.QualifiedAnimationActions==22&&ff.UnmatchedAnimationActions==0&&ff.ExactIndexedAnimations.Select(a=>a.RoleName).Distinct().Count()==4,"full exact 86/86 cutscene joins all22 existing animation locator rows and four role labels, no rig claim");
   var locator=new CinematicCutsceneLocator(ff.Revision,ff.Script,ff.ScriptSha256,ff.TrailerStart,ff.TrailerSha256,ff.ListStart,ff.ListEnd,ff.ListSha256,ff.DeclaredActions,ff.QualifiedActions,ff.Complete);
   Assert(ReferenceEquals(locator.ResolveUnique(catalog.Rows),ff),"scene-to-library exact locator resolves the original retained list by all source fields");
   var sameName=ff with{ListStart=ff.ListStart+1};var renamedExact=ff with{StoredName="different display label"};
   Assert(ReferenceEquals(locator.ResolveUnique([sameName,ff]),ff)&&ReferenceEquals(locator.ResolveUnique([renamedExact]),renamedExact),"same-name foreign extent cannot match and display label is not identity");
   Assert(locator.ResolveUnique([ff,renamedExact]) is null,"duplicate exact locator is ambiguous and refused");
   foreach(var changed in new[]{locator with{Script=new(snapshot.IndexContentId,ordinal+1)},locator with{Revision=new(new string('0',64),snapshot.PhysicalSourceStamp)},locator with{ScriptSha256=new string('0',64)},locator with{TrailerStart=locator.TrailerStart+1},locator with{TrailerSha256=new string('0',64)},locator with{ListEnd=locator.ListEnd+1},locator with{ListSha256=new string('0',64)},locator with{DeclaredActions=85},locator with{QualifiedActions=85},locator with{Complete=false}})
    Assert(changed.ResolveUnique(catalog.Rows) is null,"foreign or stale exact list identity rejected");
   var first=ff.ExactIndexedAnimations[0];
   var negatives=exactRows.Select(r=>ReferenceEquals(r,first)?r with{ActionSha256=new string('0',64)}:r).ToArray();
   using(var bad=new CinematicCutsceneCatalog(cutBudget))
   {bad.CollectScript(cutsceneRevision,cutsceneScript,expectedSha,cutsceneBody,cutsceneTrailer,trailerHash,data,negatives,0);Assert(bad.Rows.Single(r=>r.StoredName=="LookForFunFair").UnmatchedAnimationActions==1,"stale exact action hash refuses only wrong join, completeness retained");}
   using(var bad=new CinematicCutsceneCatalog(cutBudget))
   {bad.CollectScript(cutsceneRevision,cutsceneScript,expectedSha,cutsceneBody,cutsceneTrailer,trailerHash,data,[..exactRows,first],0);Assert(bad.Rows.Single(r=>r.StoredName=="LookForFunFair").UnmatchedAnimationActions==1,"duplicate exact locator ambiguous, no arbitrary choice");}
   foreach(var (changed,label) in new[]{(first with{Script=new(snapshot.IndexContentId,ordinal+1)},"foreign script"),(first with{ScriptSha256=new string('0',64)},"stale script hash"),(first with{ActionEnd=first.ActionEnd+1},"wrong action end"),(first with{TrailerSha256=new string('0',64)},"wrong trailer hash"),(first with{RawClip=new(2033,first.RawClip.Id+1)},"wrong typed clip"),(first with{Keys=first.Keys with{Primary=first.Keys.Primary+1}},"wrong full alias key")})
   {
    using var bad=new CinematicCutsceneCatalog(cutBudget);var modified=exactRows.Select(r=>ReferenceEquals(r,first)?changed:r).ToArray();bad.CollectScript(cutsceneRevision,cutsceneScript,expectedSha,cutsceneBody,cutsceneTrailer,trailerHash,data,modified,0);
    Assert(bad.Rows.Single(r=>r.StoredName=="LookForFunFair").UnmatchedAnimationActions==1,label+" does not join");
   }
   using(var stale=new CinematicCutsceneCatalog(cutBudget)){stale.CollectScript(cutsceneRevision,cutsceneScript,new string('0',64),cutsceneBody,cutsceneTrailer,trailerHash,data,exactRows,0);Assert(stale.Rows.Count==0&&stale.OmittedScripts==1,"stale source bytes hash omitted without affecting exact animation rows");}
   using(var stale=new CinematicCutsceneCatalog(cutBudget)){stale.CollectScript(new(new string('0',64),snapshot.PhysicalSourceStamp),cutsceneScript,expectedSha,cutsceneBody,cutsceneTrailer,trailerHash,data,exactRows,0);Assert(stale.Rows.Count==0&&stale.OmittedScripts==1,"foreign archive revision omitted");}
   long held=cutBudget.UsedBytes;using(var capped=new CinematicCutsceneCatalog(cutBudget,0)){capped.CollectScript(cutsceneRevision,cutsceneScript,expectedSha,cutsceneBody,cutsceneTrailer,trailerHash,data,exactRows,0);Assert(capped.OmittedScripts==1&&capped.Rows.Count==0&&cutBudget.UsedBytes==held,"optional retained cap does not retain partial script or consume headroom");}
   using(var denied=new CinematicCutsceneCatalog(cutBudget)){denied.CollectScript(cutsceneRevision,cutsceneScript,expectedSha,cutsceneBody,cutsceneTrailer,trailerHash,data,exactRows,cutBudget.MaximumBytes);Assert(denied.OmittedScripts==1&&denied.Rows.Count==0&&cutBudget.UsedBytes==held,"essential headroom denial leaves all animation rows and budget untouched");}
   try{using var cancelled=new CinematicCutsceneCatalog(cutBudget);cancelled.CollectScript(cutsceneRevision,cutsceneScript,expectedSha,cutsceneBody,cutsceneTrailer,trailerHash,data,exactRows,0,new CancellationToken(true));throw new Exception("cancel ignored");}catch(OperationCanceledException){Assert(cutBudget.UsedBytes==held,"pre-cancel propagates without optional retained reservation");}
  }
 }
 Assert(cutBudget.UsedBytes==0,"cutscene catalog disposal releases all optional leases "+ordinal);
 shotTotal+=shotFrames.Count;
 if(ordinal==232613)
 {
  _=MovieCinematicBulkIndex.ParseOuterReferences(data,out int bodyStart);
  int trailerStart=MovieCinematicBulkIndex.FindTrailer(data,bodyStart)??throw new Exception("exact alias trailer unavailable");
  var existingAliases=MovieAliasEvidenceReader.ReadTrailer(data.AsMemory(trailerStart),new(snapshot.IndexContentId,ordinal),new(snapshot.IndexContentId,snapshot.PhysicalSourceStamp),trailerStart,[new SourceExtent(snapshot.Volumes.Single(v=>v.Package==src.Package).RelativeName,src.Offset,src.StoredSize,expectedSha)]);
  Assert(existingAliases.Qualified,"exact existing EOF alias trailer qualified for stored role labels");
  var roles=funFairEvent.Actions.Where(a=>a.Action.AnimationReference is not null).GroupBy(a=>a.Action.StoredAliasKeys!.Value.Primary).Select(g=>new{Key=g.Key,Label=existingAliases.Resolve(g.Key) is {Status:MovieAliasResolutionStatus.Unique,Candidates.Count:1} alias?alias.Candidates[0].StoredName:null,Count=g.Count(),Example=g.First().Action.StoredScriptName}).ToArray();
  Assert(roles.Length==4&&roles.All(r=>r.Label is not null)&&roles.Sum(r=>r.Count)==22,"all22 stored animation action roles uniquely resolve in exact same-script alias group");
  Console.WriteLine("Actual86 exact same-script role groups "+JsonSerializer.Serialize(roles));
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
var firstSmooth=funFairEvent.Actions[21].Action;
Assert(firstSmooth.StartOffset+16919==25595&&firstSmooth.EndOffset+16919==25976&&firstSmooth.StoredScriptName=="CamFx Smooth"&&firstSmooth.CameraSmoothing is {ModifierName:"DYNAMIC_OBJECT_10",RawBaseWord:99,RawSmoothValue:.01f,Identifier:"{734b8b88-3675-432a-b315-6bde45642889}"} smooth&&smooth.RawSmoothFlags.Span.SequenceEqual(new byte[]{1,1,1,1,1,1,1,0,0,0,0,0,0,0})&&smooth.RawModifierFloats.SequenceEqual(new[]{0f,0,0,1})&&smooth.RawOuterFloats.SequenceEqual(new[]{49600f,0,0})&&smoothTotal==14&&funFairEvent.Actions.Last().Action is {ClassId:0x10bf,StoredScriptName:"DYNAMIC_OBJECT_10"} terminal&&terminal.StartOffset+16919==60039&&terminal.EndOffset+16919==60241,"14 exact smoothing frames and actual full list terminates at declared86th condition");
Assert(funFairEvent.Actions.Zip(funFairEvent.Actions.Skip(1)).All(p=>p.First.Action.EndOffset==p.Second.Action.StartOffset),"all86 ordered contiguous action boundaries, no gap or resync");
Console.WriteLine("Actual86 action types "+JsonSerializer.Serialize(funFairEvent.Actions.GroupBy(a=>a.Action.NativeClass).ToDictionary(g=>g.Key,g=>g.Count())));
Console.WriteLine("Actual86 named animation roles "+JsonSerializer.Serialize(funFairEvent.Actions.Where(a=>a.Action.AnimationReference is not null).Select(a=>new{a.Action.StoredScriptName,AliasKey=a.Action.StoredAliasKeys?.Primary,Alias=a.PrimaryAlias is {Status:MovieAliasResolutionStatus.Unique,Candidates.Count:1} alias?alias.Candidates[0].StoredName:null,Clip=a.Action.AnimationReference}).Distinct()));
Assert(cutsceneLists>0&&cutscenePartial>0&&cutsceneExactRefs>=22,"directed actual complete and partial cutscene framing with exact animation links");
Assert(qualifiedCurves==279&&constantCurves==127&&emptyCurves==43&&relativeShots==22,"all exact 279 monotone,127 constant,43 empty and22 target-relative primary shot profiles");
var independentMidpoints=new[]{1.01464056968689,1.17136859893799,-259.48713684082,1.36209577322006,-129.558006286621,0.736375898122788,37.9999771118164,5.65354084968567,3.99999260902405};
Assert(marche.Primary.Curves.Take(9).Select((c,i)=>Math.Abs(MovieShotCurveSampler.Create(c)!.Sample(2.0666675567627)-independentMidpoints[i])<1e-5).All(v=>v),"actual MARCHE2 nine raw midpoint channels match independent cubic solution");
Console.WriteLine(JsonSerializer.Serialize(new{LookForFunFair=funFairEvent.Document.StoredMovieName,Known=funFairEvent.Actions.Count,Declared=funFairEvent.Document.DeclaredActionCount,Stop=funFairEvent.RangeStart+funFairEvent.Document.ListEnd,Tag=camera.CameraSystemEvent!.TagExpressionText,OtherTag=otherCamera.CameraSystemEvent!.TagExpressionText}));
if(args.Length>1&&args[1]=="--bulk")
 await TimelineBulkCensus.RunAsync(snapshot);