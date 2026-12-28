using Deviant.Assets;
using Deviant.Browser;
using Deviant.Formats.Narrative;
using Deviant.Archives;
using System.Text.Json;
int passed=0;
void Assert(bool good,string what){if(!good)throw new Exception(what);Console.WriteLine("PASS "+what);passed++;}
var source=new ResourceIdentity("idx",4);var revision=new SourceRevision("idx","stamp");
var clip=new ResourceIdentity("idx",8);var graph=new ResourceIdentity("idx",9);
AssetRelationship Row(uint type,uint id,ResourceIdentity owner,ResourceIdentity target,ReferenceStatus status=ReferenceStatus.Unique)=>new(source,AssetRelationshipKind.Animation,"COM_CONT reference",new(IdentifierNamespace.Archive,id.ToString(System.Globalization.CultureInfo.InvariantCulture),owner,type),new(status,[target]),new(true,"COM_CONT v6","exact"));
LocalizationReferenceReadResult Table(params AssetRelationship[] rows)=>new(source,revision,"fixture.dat",LocalizationReferenceReadStatus.Verified,"fixture",rows);
ReferenceResolution Resolve(LocalizationReferenceReadResult table,MovieTypedReference pair,uint expected)=>MovieActorRoleInspector.ResolveVerifiedReference(table,source,revision,pair,expected);
var clipPair=new MovieTypedReference(2033,42);var graphPair=new MovieTypedReference(15000,42);
var clipRow=Row(2033,42,source,clip);var graphRow=Row(15000,42,source,graph);
Assert(Resolve(Table(clipRow,graphRow),clipPair,2033).Candidates.Single()==clip,"full typed reference namespace excludes identical numeric graph ID");
Assert(Resolve(Table(clipRow,graphRow),graphPair,15000).Candidates.Single()==graph,"valid graph source ref independently resolved");
Assert(Resolve(Table(clipRow,graphRow),graphPair,2033).Status==ReferenceStatus.Unresolved,"graph reference cannot be interpreted as clip");
Assert(Resolve(Table(clipRow,clipRow),clipPair,2033).Status==ReferenceStatus.Ambiguous,"duplicate outer rows remain ambiguous");
Assert(Resolve(Table(graphRow),clipPair,2033).Status==ReferenceStatus.Missing,"missing dependency does not fabricate role usage");
Assert(Resolve(Table(Row(2033,42,new("idx",44),clip)),clipPair,2033).Status==ReferenceStatus.Missing,"other owner is not valid source evidence");
Assert(Resolve(Table(Row(2033,42,source,new("other",8))),clipPair,2033).Status==ReferenceStatus.Unresolved,"foreign index rejected");
Assert(Resolve(Table(Row(2033,42,source,clip,ReferenceStatus.Ambiguous)),clipPair,2033).Status==ReferenceStatus.Ambiguous,"ambiguous target not chosen");
if(args.Length>0){
 var snapshot=await new ArchiveReader().OpenAsync(args[0]);var id=new ResourceIdentity(snapshot.IndexContentId,238087);var inspector=new MovieActorRoleInspector();
 var result=await inspector.ReadAsync(snapshot,id,0x30c4,0x3226,15612);
 Assert(result.Action.StartOffset==0x30c4&&result.Action.EndOffset==0x3226&&result.Action.MotionGraphSourceOffset==0x3201,"actual exact source action extent and graph offset");
 Assert(result.PrimaryRole.Status==MovieAliasResolutionStatus.Unique&&result.PrimaryRole.Candidates.Single().StoredName=="Kara - Alias","actual primary actor role from exact alias key, not action label");
 Assert(result.PrimaryRole.Candidates.Single().NestedKey.Key==3031643704928105498ul&&result.PrimaryRole.Candidates.Single().NestedKey.Context.Identifier==0,"full target key and explicit context retained");
 Assert(result.SecondaryRole.Status==MovieAliasResolutionStatus.Unique&&result.SecondaryRole.Candidates.Single().StoredName=="AdKara - Alias","secondary role remains separate");
 Assert(result.ClipResolution.Candidates.Single().Ordinal==234476&&result.ClipFrameQualified,"exact primary clip archive source and ANIMDATA framing");
 Assert(result.MotionGraphResolution.Candidates.Single().Ordinal==238088&&result.MotionGraphQualified,"exact MotionGraphSource archive target and MG_DATA v37 framing");
 Assert(result.RoleReferenceQualified&&!result.CharacterModelIdentityVerified,"only named script role association; no model claim");
 var optional=await inspector.ReadAsync(snapshot,id,0x30c4,0x3226,15613);
 Assert(optional.PrimaryRole.Status==MovieAliasResolutionStatus.Unavailable&&optional.ClipFrameQualified&&optional.MotionGraphQualified&&!optional.RoleReferenceQualified,"broken optional trailer retains valid action dependencies");
 try{_ = await inspector.ReadAsync(snapshot,id,0x30c4,0x3225,15612);throw new Exception("truncated action accepted");}catch(InvalidDataException){passed++;}
 Console.WriteLine(JsonSerializer.Serialize(new{result.Source,result.ActionExtent,result.TrailerExtent,result.SourceExtent,result.ActionSha256,result.TrailerSha256,result.PrimaryRole,result.SecondaryRole,result.ClipResolution,result.MotionGraphResolution,result.ClipFrameQualified,result.MotionGraphQualified,result.RoleReferenceQualified,result.CharacterModelIdentityVerified},new JsonSerializerOptions{WriteIndented=true}));
}
Console.WriteLine($"{passed} checks passed.");
