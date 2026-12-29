using Deviant.Archives;
using Deviant.Browser;
using System.Text.Json;
using Deviant.Assets;
using Deviant.Formats.Animation;
using System.Text;
using System.Security.Cryptography;
using Deviant.Core;
using Deviant.Formats.Narrative;
if(args.Length==2&&args[0]=="--rotation-orders"){await KaraRotationOrderProbe.RunAsync(args[1]);return;}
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
byte[] ExternalFixture(uint hash=0x34ED3FF1,uint nameLength=14,byte sentinelFlag=0x90,ushort constantIndex=0,uint vectorCount=3,float constantScale=1,uint flags=0x7ACE)
{
    using var stream=new MemoryStream();using var w=new BinaryWriter(stream);
    void Tag(string tag,uint version,uint size){w.Write(Encoding.ASCII.GetBytes(tag));w.Write(version);w.Write(size);}
    Tag("COM_CONT",6,4);w.Write(0u);Tag("LOADCONT",2,0);Tag("ANIMDATA",14,0);
    long start=stream.Position;w.Write(2u);w.Write(2212u);w.Write(1u);w.Write(flags);w.Write(0u);w.Write(3u);w.Write(0u);
    w.Write(0u);foreach(uint k in new uint[]{0,10,uint.MaxValue}){w.Write(k);w.Write((ushort)0);w.Write(k==uint.MaxValue?constantIndex:(ushort)0);}
    w.Write(1u);w.Write(hash);w.Write(0u);w.Write(nameLength);w.Write("VEH_ZLATKOCAR;"u8);w.Write((byte)2);w.Write(1f);
    w.Write(new byte[]{0x13,0x10,sentinelFlag});w.Write(vectorCount);
    foreach(float v in new float[]{0,0,0,1,0,0,0,0,constantScale,1,1,.0001f})w.Write(v);
    var end=stream.Position;stream.Position=start-4;w.Write((uint)(end-start));return stream.ToArray();
}
var external=await Parse(ExternalFixture());var externalPair=CinematicRigCompatibilityIndex.Compare(pair,1,external,rig);
Check(external.ExternalReference is {StoredText:"VEH_ZLATKOCAR;",SentinelFlag:0x90,NameHash:0x34ED3FF1}&&external.Keys.SequenceEqual(new uint[]{0,10,uint.MaxValue})&&!external.HasQualifiedTrackFlags&&externalPair.Status==CinematicRigKeyStatus.MissingOrAmbiguousRigKeys&&externalPair.MissingKeys==1&&!externalPair.PlaybackVerified,"optional exact external metadata retains sentinel and original refusal");
var modelProof=new CinematicCharacterCatalogMetadata(7,catalog,model,new(catalog,0,9),new(model,0,24),"fixture",[7],[7],0,0,0,"fixture");
var roleProof=new CinematicRegistryRoleEvidence(new(new("fixture",5),1),"script","trailer",1,GameObjectRegistryStatus.Unique,"fixture",2,null,null,null,new(7,new(catalog,0,4),new(catalog,4,4)),null,false,modelProof);
Check(AuthoredCinematicClipRequest.CanAttempt(roleProof,match)&&!AuthoredCinematicClipRequest.CanAttempt(roleProof,match with{ExternalReference=external.ExternalReference}),"external evidence independently blocks even otherwise matched candidate");
var action=new CinematicActionReference(new("fixture",5),"script",1,2,"action","clip",new(1,2),new(2033,3),clipId,new(true,14,"fixture"),MovieAliasResolutionStatus.Unique,new(1,"Luther - Alias",10),new(2,"Car - Alias",20),null,null,3,"trailer");
Check(externalPair.ExternalReferenceBlockedReason(action)=="References another object (Car - Alias). Isolated preview/export unavailable.","unique exact retained full-width alias labels blocked reason");
Check(externalPair.ExternalReferenceBlockedReason(action with{RelativeRole=new(3,"Car - Alias",20)})=="References another object. Isolated preview/export unavailable."&&externalPair.ExternalReferenceBlockedReason(action with{TrailerSha256=null})=="References another object. Isolated preview/export unavailable."&&externalPair.ExternalReferenceBlockedReason(action with{Clip=new("fixture",9)}) is null&&match.ExternalReferenceBlockedReason(action) is null,"alias mismatch, absent trailer, foreign clip and ordinary model do not acquire named external reason");
foreach(var bytes in new[]{ExternalFixture(hash:1),ExternalFixture(nameLength:513),ExternalFixture(nameLength:13),ExternalFixture(sentinelFlag:0x91),ExternalFixture(constantIndex:2),ExternalFixture(vectorCount:65537),ExternalFixture(constantScale:float.NaN),ExternalFixture(flags:0xFACE)})
{var unsupported=await Parse(bytes);Check(unsupported.ExternalReference is null&&unsupported.Keys[^1]==uint.MaxValue&&!unsupported.HasQualifiedTrackFlags,"malformed/unsupported optional external profile preserves key metadata");}
var cut=ExternalFixture()[..^1];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(cut.AsSpan(48),checked((uint)(cut.Length-52))); // all framed fixture bodies begin at byte 52
var truncated=await Parse(cut);Check(truncated.ExternalReference is null&&truncated.Keys[^1]==uint.MaxValue,"truncated optional constant payload preserves primary table");
try{var foreign=external with{ExternalReference=external.ExternalReference! with{ConstantExtent=new(new("foreign",1),0,48)}};CinematicRigCompatibilityIndex.Compare(pair,1,foreign,rig);throw new InvalidOperationException("foreign external evidence accepted");}catch(InvalidDataException){Check(true,"foreign external extent rejected");}
using(var midCancel=new CancellationTokenSource()){var bytes=ExternalFixture();try{await AnimationPrimaryTrackKeyReader.ReadAsync(clipId,rev,2033,bytes.Length,(a,n,ct)=>{if(a>=external.ExternalReference!.ReferenceExtent.Offset)midCancel.Cancel();return Task.FromResult(bytes.AsSpan((int)a,n).ToArray());},midCancel.Token);throw new InvalidOperationException("mid-optional cancel ignored");}catch(OperationCanceledException){Check(true,"mid-optional cancellation propagates");}}
try{var bytes=ExternalFixture();await AnimationPrimaryTrackKeyReader.ReadAsync(clipId,rev,2033,bytes.Length,(a,n,ct)=>a>=external.ExternalReference!.ReferenceExtent.Offset?throw new InvalidDataException("Cinematic compatibility physical census cap reached."):Task.FromResult(bytes.AsSpan((int)a,n).ToArray()));throw new InvalidOperationException("census cap ignored");}catch(InvalidDataException e)when(e.Message.Contains("census cap")){Check(true,"archive census cap not swallowed by optional profile");}
using(var cancel=new CancellationTokenSource()){cancel.Cancel();try{await AnimationPrimaryTrackKeyReader.ReadAsync(clipId,rev,2033,ExternalFixture().Length,(a,n,ct)=>Task.FromResult(ExternalFixture().AsSpan((int)a,n).ToArray()),cancel.Token);throw new InvalidOperationException("cancel ignored");}catch(OperationCanceledException){Check(true,"external metadata cancellation propagates");}}
if(args.Length==2&&args[0]=="--external")
{
    var actual=await new ArchiveReader().OpenAsync(args[1]);using var cancel=new CancellationTokenSource(TimeSpan.FromMinutes(3));var ct=cancel.Token;
    Check(actual.IndexContentId=="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4","pinned exact actual archive index");
    var revision=new SourceRevision(actual.IndexContentId,actual.PhysicalSourceStamp);var memory=new AssetMemoryBudget(256L*1024*1024);
    ResourceIdentity Id(long ordinal)=>new(actual.IndexContentId,ordinal);
    long physical=0;var resolver=new ArchiveResourceResolver(actual);
    async Task<byte[]> Read(ResourceIdentity id,long at,int len,CancellationToken token){token.ThrowIfCancellationRequested();if(len<0||physical>112L*1024*1024-len)throw new InvalidDataException("Directed physical read cap.");physical+=len;return await resolver.ReadAsync(id,at,len,token);}
    string Hash(ReadOnlySpan<byte> b)=>Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
    var script=Id(232195);var sr=actual.Records[232195];var sb=await Read(script,0,(int)sr.StoredSize,ct);
    Check(sr.Type==4288&&Hash(sb)=="76979aee2cbc283756ba75223276003c34fa266d05a5841660cef7e5bf0268a4","exact directed script bytes");
    var refs=MovieCinematicBulkIndex.ParseOuterReferences(sb,out int bodyStart);int trailer=MovieCinematicBulkIndex.FindTrailer(sb,bodyStart,ct)??throw new InvalidDataException("No exact trailer");
    var aliases=MovieAliasEvidenceReader.ReadTrailer(sb.AsMemory(trailer),script,revision,trailer,[new(sr.VolumeName,sr.Offset,sr.StoredSize,Hash(sb))],ct,MovieTimelineReader.MaximumBulkInputBytes);
    var actions=MovieCinematicBulkIndex.FindActions(new MovieTimelineReader(),sb,bodyStart,trailer,ct,out _,out _);
    foreach(var (ordinal,rawId,catOrd,catId,containerOrd,rigId,sha,isExternal,missing) in new (int,uint,int,uint,int,uint,string,bool,int)[]{
        (231845,29055,229453,1750,229454,502,"fcf2a9e2df17643e863ecd0008b63e7c9d02e551b44217e0ee1196ef73ad598f",true,1),
        (231843,28762,229093,819,229094,688,"df57a83bf8e189b1785c965cb88921727d68cced115e75f82226f80da7d115a7",true,1),
        (231841,28526,177407,1250,177508,356,"0eb04814c823e6619133bb7669ee7686e737cf2d8cdd8bf267f6145c2280fefa",true,1),
        (196194,6747,229301,1613,229402,779,"8e667b6665060a60de55503d3e34ba41e62037b1df7ce95a2100b7a622bd081f",false,3)})
    {
        var cid=Id(ordinal);var cat=Id(catOrd);var container=Id(containerOrd);var cr=actual.Records[ordinal];var rr=actual.Records[containerOrd];
        Check(cr.Type==2033&&cr.Id==rawId&&actual.Records[catOrd].Type==3&&actual.Records[catOrd].Id==catId&&rr.Type==29,"exact directed clip/catalog/container identities "+ordinal);
        var clip=await AnimationPrimaryTrackKeyReader.ReadAsync(cid,revision,cr.Type,cr.StoredSize,(o,n,t)=>Read(cid,o,n,t),ct);
        var m=new CinematicCharacterCatalogMetadata(catId,cat,container,null,new(container,0,16),sha,[rigId],[rigId],0,0,0,"directed pinned prior registry proof");
        var rk=await CinematicRigKeyReader.ReadAsync(m,revision,rr.StoredSize,(o,n,t)=>Read(container,o,n,t),memory,ct);
        var evidence=CinematicRigCompatibilityIndex.Compare(new(cid,cat,container,rigId),1,clip,rk);
        Check((clip.ExternalReference is not null)==isExternal&&evidence.Status==CinematicRigKeyStatus.MissingOrAmbiguousRigKeys&&evidence.MissingKeys==missing&&evidence.AmbiguousKeys==0&&!evidence.PlaybackVerified,"actual metadata/refusal "+ordinal);
        if(isExternal)
        {
            var a=actions.First(x=>x.AnimationReference==new MovieTypedReference(2033,rawId)&&x.StoredAliasKeys?.Secondary==12668705024102642534UL);
            var resolved=aliases.Resolve(a.StoredAliasKeys!.Value.Secondary);Check(resolved.Status==MovieAliasResolutionStatus.Unique&&resolved.Candidates.Single().StoredName=="Car - Alias"&&clip.Keys[^1]==uint.MaxValue&&!clip.HasQualifiedTrackFlags&&clip.ExternalReference!.StoredText=="VEH_ZLATKOCAR;","actual unique alias and external sentinel "+ordinal);
            var stored=new CinematicActionReference(script,Hash(sb),a.StartOffset,a.EndOffset,Hash(a.EncodedAction.Span),a.StoredScriptName,a.StoredAliasKeys!.Value,new(2033,rawId),cid,new(true,14,"directed"),MovieAliasResolutionStatus.Unique,null,resolved.Candidates.Single(),null,null,trailer,Hash(sb.AsSpan(trailer)));
            Check(evidence.ExternalReferenceBlockedReason(stored)=="References another object (Car - Alias). Isolated preview/export unavailable.","actual blocked reason "+ordinal);
        }
    }
    Check(memory.UsedBytes==0&&physical<=112L*1024*1024,"directed bounded metadata reads and ledger release");
    Console.WriteLine($"Directed physical bytes {physical}; no broad cinematic index or geometry.");return;
}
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
