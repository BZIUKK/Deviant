using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Formats.Narrative;
var rev=new SourceRevision("fixture","same");int checks=0;
void Assert(bool value,string label){if(!value)throw new Exception(label);Console.WriteLine("PASS "+label);checks++;}
MovieActorRoleInspection Fake(long script,int start,long clip,ulong alias,string role,bool qualified=true){
 var source=new ResourceIdentity(rev.IndexContentId,script);var clipId=new ResourceIdentity(rev.IndexContentId,clip);var keys=new MovieAnimationAliasKeys(alias,0);
 var action=new MovieTimelineAction(0,start,start+8,0xfba,"MOVIE_PLAY_ANIM_ACTION",6,0,0,1,1,new(2033,(uint)clip),new byte[8]){StoredAliasKeys=keys};
 var primary=new MovieAliasResolution(alias,qualified?MovieAliasResolutionStatus.Unique:MovieAliasResolutionStatus.Ambiguous,qualified?[new(alias,role,100)]:[]);
 return new(source,rev,new(source,start,8),new(source,100,20),new("fixture.dat",0,120,new string('a',64)),action,new string('b',64),new string('c',64),primary,new(0,MovieAliasResolutionStatus.NotApplicable,[]),new(ReferenceStatus.Unique,[clipId]),new(ReferenceStatus.Unresolved,[]),true,false);
}
var a=Fake(1,10,55,0x12340000002,"Man - Alias");var b=Fake(1,20,55,0x22340000002,"Woman - Alias");var c=Fake(2,10,56,0x12340000002,"Man - Alias");var bad=Fake(2,20,55,3,"Ambiguous",false);
var index=MovieActorRoleReverseIndex.Build(rev,[a,a,b,c,bad]);
Assert(index.Uses.Count==3&&index.DuplicateActions==1&&index.UnqualifiedActions==1,"deduplicate exact action only; skip unqualified without hiding others");
Assert(index.ForClip(new("fixture",55)).Select(x=>x.StoredRoleName).ToHashSet().SetEquals(new[]{"Man - Alias","Woman - Alias"}),"one clip preserves two independently exact roles");
Assert(index.ForRole(new(new("fixture",1),0x12340000002)).Single().Clip.Ordinal==55,"full script-local 64-bit role identity");
Assert(index.SearchRoleName("Man - Alias").Where(x=>x.StoredRoleName=="Man - Alias").Select(x=>x.Clip.Ordinal).Order().SequenceEqual(new long[]{55,56}),"same label with different exact clip and script identities remains distinct");
Assert(index.ForClip(new("foreign",55)).Count==0&&index.ForRole(new(new("fixture",1),0x2340000002)).Count==0,"wrong namespace or truncated role key does not match");
var conflict=MovieActorRoleReverseIndex.Build(rev,[a,a with{ActionSha256=new string('d',64)},b]);
Assert(conflict.Uses.Count==1&&conflict.ConflictingActions==1,"conflicting same-action evidence rejected, independent use retained");
try{_=MovieActorRoleReverseIndex.Build(rev,[a with{Revision=new("fixture","foreign")}]);throw new Exception("mixed revisions accepted");}catch(ArgumentException){checks++;}
if(args.Length>0){
 var snapshot=await new ArchiveReader().OpenAsync(args[0]);var budget=new AssetMemoryBudget();
 var reader=new MovieActorRoleIndexReader();var selected=new[]{new ResourceIdentity(snapshot.IndexContentId,9161),new(snapshot.IndexContentId,9188),new(snapshot.IndexContentId,234476)};
 var discovery=await reader.FindCandidateScriptsAsync(snapshot,selected,budget);
 Assert(discovery.TotalCandidates==38&&discovery.EligibleOrdinals.Count==17,"exact dependency candidate scope bounded to 17 small scripts, not a search of archive assets");
 var actual=await reader.ReadAsync(snapshot,discovery.EligibleOrdinals,budget);
 Assert(actual.Index.Uses.Count==75&&actual.CandidateActions==75&&actual.Diagnostics.Count==0,"all 75 real exact native role and clip actions verified");
 var man=actual.Index.ForClip(new(snapshot.IndexContentId,44785));Assert(man.Count==2&&man.Select(x=>x.StoredRoleName).ToHashSet().SetEquals(new[]{"FinalNPCShared_ManAnd05 - Alias","FinalNPCShared_WomAnd05 - Alias"}),"one actual clip explicitly assigned to two named script roles");
 Assert(actual.Index.ForClip(new(snapshot.IndexContentId,9161)).Count==24&&actual.Index.ForClip(new(snapshot.IndexContentId,9188)).Count==20,"keep SWAT actor and gun role clip identities separate");
 Assert(actual.Index.ForClip(new(snapshot.IndexContentId,234476)).Count==4&&actual.Index.Uses.All(x=>!x.CharacterModelIdentityVerified),"Kara script role known, no real character model claim");
 Assert(budget.UsedBytes==0,"bounded index reader releases scratch reservations");
}
Console.WriteLine($"{checks} checks passed.");
