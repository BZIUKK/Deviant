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
if(args.Length>1&&args[1]=="--bulk")
 await TimelineBulkCensus.RunAsync(snapshot);