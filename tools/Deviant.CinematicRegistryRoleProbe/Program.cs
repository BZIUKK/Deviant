using Deviant.Archives;
using Deviant.Browser;
using Deviant.Formats.Narrative;
using System.Text.Json;
int checks=0;void Check(bool b,string message){if(!b)throw new InvalidOperationException(message);Console.WriteLine($"PASS {++checks}: {message}");}
var snapshot=await new ArchiveReader().OpenAsync(args[0]);using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(8));var budget=new AssetMemoryBudget(768L*1024*1024);
using(var cinematic=await MovieCinematicBulkIndex.ReadAsync(snapshot,budget,token:stop.Token))
{
 Console.WriteLine($"Cinematic scripts {cinematic.VisitedScripts}/{cinematic.Scope.Candidates.Count}, actions {cinematic.Rows.Count}, named roles {cinematic.KnownRoleRows}, bytes {cinematic.ScriptBytesRead}, limit {cinematic.LimitDiagnostic}");
 using var index=await CinematicRegistryRoleIndex.ReadAsync(snapshot,cinematic,budget,stop.Token);
 var roles=index.Roles;var models=roles.Where(x=>x.Model is not null).Select(x=>x.Model!).Distinct().ToArray();
 Console.WriteLine(JsonSerializer.Serialize(new{Roles=roles.Count,Statuses=roles.GroupBy(x=>x.Status.ToString()).Select(g=>new{Status=g.Key,Roles=g.Count(),Actions=g.Sum(x=>x.Actions)}),AuthoredCatalogRoles=roles.Count(x=>x.HasStoredCharacterCatalog),AuthoredCatalogActions=roles.Where(x=>x.HasStoredCharacterCatalog).Sum(x=>x.Actions),ChildPaths=roles.Count(x=>x.ChildPath is not null),DistinctCatalogs=models.Length,ExactContainers=models.Count(x=>x.Container is not null),QualifiedDirectories=models.Count(x=>x.DirectoryQualified),UniqueRigDirectoryCandidates=models.Count(x=>x.HasUniqueRigDirectoryCandidate),Diagnostics=models.Where(x=>!x.DirectoryQualified).GroupBy(x=>x.Diagnostic).Select(g=>new{Message=g.Key,Count=g.Count()}),index.RegistryBytes,index.ModelMetadataBytes,Samples=roles.Where(x=>x.Role.Script.Ordinal==232195&&x.HasStoredCharacterCatalog).Select(x=>new{x.DeclarationLabel,x.ObjectGuid,x.StoredCharacterCatalog!.CatalogId,x.Model!.Catalog,x.Model.Container,x.Model.SkeletonIds,x.Model.NodeArrayIds,x.Actions})},new JsonSerializerOptions{WriteIndented=true}));
 Check(cinematic.CompleteCandidateScope&&cinematic.VisitedScripts==4721&&cinematic.Rows.Count==149553,"complete exact cinematic candidate scope");
 Check(roles.Count==16761&&roles.Count(x=>x.Status==GameObjectRegistryStatus.Unique)==12557&&roles.Where(x=>x.Status==GameObjectRegistryStatus.Unique).Sum(x=>x.Actions)==129702,"global exact registry-role count");
 Check(roles.Count(x=>x.HasStoredCharacterCatalog)==10144&&roles.Where(x=>x.HasStoredCharacterCatalog).Sum(x=>x.Actions)==118014,"global authored character catalog action count");
 Check(models.Length==563&&models.All(x=>x.Catalog!=null&&x.Container!=null&&x.DirectoryQualified&&x.HasUniqueRigDirectoryCandidate),"all563 exact catalog/container directories have same-ID single skeleton and NODEAR candidates");
 foreach(var expected in new[]{(Label:"Kara",Catalog:819u,Container:229094L,Rig:688u),(Label:"Luther",Catalog:1750u,Container:229454L,Rig:502u),(Label:"Alice",Catalog:1250u,Container:177508L,Rig:356u),(Label:"Car",Catalog:1613u,Container:229402L,Rig:779u)})
 {
   var evidence=roles.Single(x=>x.Role.Script.Ordinal==232195&&x.DeclarationLabel==expected.Label);
   Check(evidence.StoredCharacterCatalog?.CatalogId==expected.Catalog&&evidence.Model?.Container?.Ordinal==expected.Container&&evidence.Model.SkeletonIds.Single()==expected.Rig&&!evidence.CharacterModelIdentityVerified,$"exact stored authored variant {expected.Label}; runtime performer unresolved");
   var row=cinematic.Rows.First(x=>x.Script==evidence.Role.Script&&x.Keys.Primary==evidence.Role.AliasKey);
   Check(index.ForAction(row)==evidence&&index.ForAction(row with{ScriptSha256="foreign"})==null,$"source action provenance and foreign hash {expected.Label}");
 }
 Check(roles.Where(x=>x.Status!=GameObjectRegistryStatus.Unique).All(x=>!x.HasStoredCharacterCatalog&&x.Model is null),"unqualified registry contexts do not imply models");
 Check(roles.Any(x=>x.ChildPath is not null&&!x.HasStoredCharacterCatalog),"dynamic child paths remain unresolved");
 try{index.EnsureCurrent(snapshot with{PhysicalSourceStamp="foreign"});throw new InvalidOperationException("foreign source accepted");}catch(Deviant.Core.ArchiveException e)when(e.Code=="SourceChanged"){Check(true,"foreign revision rejected");}
 Check(index.ModelMetadataBytes<16L*1024*1024,"metadata only model prefix budget");
}
Check(budget.UsedBytes==0,"memory budget released");
