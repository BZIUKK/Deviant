using Deviant.Archives;
using Deviant.Browser;
using System.Text.Json;
using Deviant.Assets;
using Deviant.Formats.Animation;
using System.Text;
int checks=0;void Check(bool b,string message){if(!b)throw new InvalidOperationException(message);Console.WriteLine($"PASS {++checks}: {message}");}
var rev=new SourceRevision("fixture","stamp");var clipId=new ResourceIdentity("fixture",1);var model=new ResourceIdentity("fixture",3);var catalog=new ResourceIdentity("fixture",2);
var pair=new CinematicRigPairIdentity(clipId,catalog,model,7);
byte[] Fixture(uint[] keys,byte[] flags,bool gate=false,bool optional=false)
{
    using var stream=new MemoryStream();using var w=new BinaryWriter(stream);
    void Tag(string tag,uint version,uint size){w.Write(Encoding.ASCII.GetBytes(tag));w.Write(version);w.Write(size);}
    Tag("COM_CONT",6,4);w.Write(0u);Tag("LOADCONT",2,0);Tag("ANIMDATA",14,0);
    long start=stream.Position;w.Write(2u);w.Write(gate?0u:2212u);w.Write(1u);w.Write(optional?0x4142u:0x42u);w.Write(0u);w.Write((uint)keys.Length);w.Write(0u);
    if(gate){w.Write(1u);w.Write(new byte[8]);}if(optional){w.Write(1u);w.Write(new byte[12]);}
    foreach(uint k in keys){w.Write(k);w.Write((ushort)0);w.Write((ushort)0);}if(optional){w.Write(1u);w.Write(new byte[12]);}
    w.Write(flags);var end=stream.Position;stream.Position=start-4;w.Write((uint)(end-start));return stream.ToArray();
}
async Task<AnimationPrimaryTrackKeys> Parse(byte[] bytes)=>await AnimationPrimaryTrackKeyReader.ReadAsync(clipId,rev,2033,bytes.Length,(a,n,ct)=>Task.FromResult(bytes.AsSpan((int)a,n).ToArray()));
var keys=await Parse(Fixture([0,10,20],[16,16,16],optional:true));
Check(keys.Keys.SequenceEqual(new uint[]{0,10,20})&&keys.HasQualifiedTrackFlags,"exact optional table primary keys and flags");
var reference=Fixture([0,10,20],[16,16,16],optional:true);var existing=new AnimationDataReader().Decode(reference,clipId,rev,new("fixture.dat",0,reference.Length),AnimationReadProfile.Version14Tables).Value;Check(existing?.Version14Layout?.Tables.Single(t=>t.Kind=="0x40").Rows.Select(r=>r.Fields[0].Bits).SequenceEqual(keys.Keys)==true,"streamed key profile agrees with existing complete table reader");
var gated=await Parse(Fixture([0,10,20],[16,16,16],gate:true));Check(gated.Keys.SequenceEqual(keys.Keys)&&!gated.HasQualifiedTrackFlags,"gate-table keys exact, unsupported flags remain unknown");
var rig=new CinematicRigKeyMetadata(model with{MemberPath="dc-object/0/2013/7"},model with{MemberPath="dc-object/1/2138/7"},rev,[10,20,30],new(model,1,4),new(model,5,4));
var match=CinematicRigCompatibilityIndex.Compare(pair,2,keys,rig);Check(match.Status==CinematicRigKeyStatus.PrimaryKeysMatch&&match.NonRootKeys==2&&!match.PlaybackVerified,"unique nonroot primary key match does not verify playback");
Check(CinematicRigCompatibilityIndex.Compare(pair,1,keys,rig with{Keys=[10,10,30]}).Status==CinematicRigKeyStatus.MissingOrAmbiguousRigKeys,"duplicate rig key and missing key rejected");
Check(CinematicRigCompatibilityIndex.Compare(pair,1,keys with{Keys=[0,10,10]},rig).Status==CinematicRigKeyStatus.UnsupportedTrackKeys,"duplicate primary keys remain unsupported");
Check(CinematicRigCompatibilityIndex.Compare(pair,1,keys with{PrimaryTrackFlags=new byte[]{0x50,16,16}},rig).RootRelativeFlag==true,"root-relative flag kept separate");
try{CinematicRigCompatibilityIndex.Compare(pair with{RigId=8},1,keys,rig);throw new InvalidOperationException("foreign rig accepted");}catch(InvalidDataException){Check(true,"foreign rig member rejected");}
try{await Parse(Fixture([0,10,20],[16,16,16])[..^1]);throw new InvalidOperationException("truncation accepted");}catch(InvalidDataException){Check(true,"declared clip truncation rejected");}
if(args.Length==0)return;
var source=await new ArchiveReader().OpenAsync(args[0]);using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(10));var budget=new AssetMemoryBudget(1024L*1024*1024);
using(var cin=await MovieCinematicBulkIndex.ReadAsync(source,budget,token:stop.Token))
{
 Console.WriteLine($"Cinematic {cin.VisitedScripts}/{cin.Scope.Candidates.Count}, action rows {cin.Rows.Count}");
 using var registry=await CinematicRegistryRoleIndex.ReadAsync(source,cin,budget,stop.Token);
 Console.WriteLine($"Registry {registry.Roles.Count} roles, catalog actions {registry.Roles.Where(r=>r.HasStoredCharacterCatalog).Sum(r=>r.Actions)}");
 using var result=await CinematicRigCompatibilityIndex.ReadAsync(source,cin,registry,budget,stop.Token,maximumPairs:args.Length>1?int.Parse(args[1]):CinematicRigCompatibilityIndex.MaximumPairs);
 Console.WriteLine(JsonSerializer.Serialize(new{result.Candidates,result.Visited,result.Complete,result.UniqueRigs,result.UniqueClips,result.QualifiedRigs,result.QualifiedClips,result.RigReadBytes,result.ClipReadBytes,result.LimitDiagnostic,Statuses=result.Results.GroupBy(r=>r.Status.ToString()).Select(g=>new{Status=g.Key,Pairs=g.Count(),Actions=g.Sum(r=>r.Actions),ExampleReason=g.First().Diagnostic}),Flags=result.Results.Count(r=>r.TrackFlagsQualified),RootRelative=result.Results.Count(r=>r.RootRelativeFlag==true)},new JsonSerializerOptions{WriteIndented=true}));
 if(args.Length==1)
 {
   Check(result.Complete&&result.Candidates==15774&&result.Visited==15774&&result.Results.Sum(r=>r.Actions)==118014,"full deduplicated authored clip/model pair scope");
   Check(result.UniqueRigs==563&&result.UniqueClips==12454&&result.RigReadBytes<192L*1024*1024&&result.ClipReadBytes<192L*1024*1024,"deduplicated distinct metadata reads and separate physical caps");
   Check(result.Results.Count(r=>r.Status==CinematicRigKeyStatus.PrimaryKeysMatch)==13547&&result.Results.Where(r=>r.Status==CinematicRigKeyStatus.PrimaryKeysMatch).Sum(r=>r.Actions)==92162,"actual exact nonroot primary key matches");
   Check(result.Results.Count(r=>r.Status==CinematicRigKeyStatus.MissingOrAmbiguousRigKeys)==1647&&result.Results.Count(r=>r.Status==CinematicRigKeyStatus.UnsupportedTrackKeys)==262&&result.Results.Count(r=>r.Status==CinematicRigKeyStatus.ClipMetadataUnavailable)==266&&result.Results.Count(r=>r.Status==CinematicRigKeyStatus.RigMetadataUnavailable)==52,"explicit unsupported and mismatch categories");
   Check(result.Results.All(r=>!r.PlaybackVerified)&&result.Results.Where(r=>r.Status==CinematicRigKeyStatus.PrimaryKeysMatch).All(r=>r.ClipKeyExtent is not null&&r.SkeletonIdentity is not null&&r.NodeArrayIdentity is not null),"exact provenance without playback promotion");
   foreach(var label in new[]{"Kara","Luther","Alice","Car"})
   {
      var rows=cin.Rows.Where(a=>a.Script.Ordinal==232195&&registry.ForAction(a)?.DeclarationLabel==label).Select(a=>result.ForAction(a,registry)).OfType<CinematicRigCompatibility>().ToArray();
      Check(rows.Length>0&&rows.All(r=>r.Pair.Catalog.Ordinal>=0),$"actual {label} authored variant resolves exact compatibility pair, no name match in join");
      Console.WriteLine($"{label}: "+string.Join(", ",rows.GroupBy(x=>x.Status).Select(g=>$"{g.Key} {g.Count()}")));
   }
 }
}
Check(budget.UsedBytes==0,"memory budget released");
