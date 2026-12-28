using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Formats.Narrative;
using System.Text.Json;

var snapshot=await new ArchiveReader().OpenAsync(args[0]);
void Assert(bool ok,string label){if(!ok)throw new InvalidOperationException(label);Console.WriteLine($"PASS {label}");}
Assert(snapshot.IndexContentId=="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4","exact index identity");
var inspector=new MovieTimelineInspector();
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
 Console.WriteLine(JsonSerializer.Serialize(new {ordinal,result.RangeStart,result.RangeEnd,result.Document.ListSha256,actions=result.Actions.Count,finite=result.Actions.Count(a=>a.Action.StoredDuration.HasValue),
 aliases=result.Actions.Take(2).Select(a=>new{a.Action.StoredScriptName,a.PrimaryAlias,a.SecondaryAlias})}));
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
