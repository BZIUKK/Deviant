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
