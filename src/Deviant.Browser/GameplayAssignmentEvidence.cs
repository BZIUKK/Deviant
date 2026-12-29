using System.Buffers.Binary;
using System.Security.Cryptography;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Models;
using Deviant.Formats.Scenes;

namespace Deviant.Browser;

public sealed record GameplayHeadContext(string DisplayName, ResourceIdentity Mesh, string LeftLabel, string RightLabel, DecodedExtent LeftExtent, DecodedExtent RightExtent);

public sealed record GameplayAssignedModel(ResourceIdentity Catalog, ResourceIdentity SourceRig,
    uint CatalogId, uint SkeletonId, ResourceIdentity Database, uint DatabaseId,
    ResourceIdentity Graph, uint GraphId,string GraphSha256)
{
    public GameplayHeadContext? StoredHeadContext { get; init; }
    public bool ObservedActive { get; init; }
    public bool ArchetypeDeclared { get; init; }
    public string EvidenceLabel => (ObservedActive,ArchetypeDeclared) switch
    {
        (true,true)=>"Observed active + archetype declared",
        (true,false)=>"Observed active",
        (false,true)=>"Archetype declared",
        _=>"Unknown"
    };
    public string AssignmentLabel => $"{ModelLabel} [{EvidenceLabel}]";
    public string ActionAssignmentLabel => $"{AssignmentLabel} (DB {DatabaseId})";
    public string FriendlySelectionLabel => StoredHeadContext?.DisplayName??$"Unnamed model · {CatalogId}";
    public string ModelLabel => StoredHeadContext is {} name ? $"{name.DisplayName} (stored head context, catalog {CatalogId})" : $"Character {SkeletonId} (catalog {CatalogId})";
}

public sealed record GameplayAssignmentResult(IReadOnlyList<GameplayAssignedModel> Assignments,
    IReadOnlyList<string> Warnings);

/// <summary>Catalog-source models/graphs qualified from active state observations or native archetype declarations.
/// The evidence classifications stay separate; neither proves individual clip playback or dynamic rig equivalence.
/// Revalidate every archived record before showing the pinned evidence.</summary>
public static partial class GameplayAssignmentEvidence
{
    public const string IndexSha256="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4";
    private sealed record Model(uint CatalogId,long CatalogOrdinal,uint ContainerId,long ContainerOrdinal,
        uint SkeletonId,int Child,string CatalogSha,string SkeletonSha);
    private sealed record Database(uint Id,long Ordinal,uint GraphId,long GraphOrdinal,string Sha,string GraphSha);
    private sealed record HeadContext(uint CatalogId,string Prefix,string DisplayName,string MeshPath,string MeshSha,int Group,long LeftOffset,long RightOffset,int Length);
    private static readonly HeadContext[] HeadContexts=[
        new(982,"_CHA_:KARA_MAID01_HEAD_BS","Kara MAID01","dc-object/241/2130/201776","FFC8ECAAEF74740927D79EC1B9C9A006AFDF249CEBB84F7C54FFFF63848E2E3E",0,9670506,9670551,37),
        new(1551,"_CHA_:CONNOR_INT02_HEAD_BS","Connor INT02","dc-object/551/2130/196986","8EC55E9422A7016237F399E78A4BEE5C55A378BED50525BC0DB5B41A40CA9F31",0,14728063,14728109,38),..BulkHeadContexts(),..ArchetypeHeadContexts()];
    private static readonly Model[] Models=[
        new(141,5142,283,5143,28,83,"3E54A2B33FEBDC1A94490666F063DDF998CE0C4CDB49A003FCFFF0D77E80B72C","D6569E189C098ABC004293731F9356EA19EFD018D08662D0A46924C96C26427F"),
        new(300,5728,623,5729,203,71,"4C99821F2B68522E58C7741663A80528A32481ED29D4DECEFF896B569C424EED","B5BF8B5583967FEC83D2FB9665ECC1D8026F227AAB088E6224AC81926E8EC318"),
        new(892,29797,1880,29798,273,109,"07B0F6974E5AF4F8BDA46A87C7E4929D10D29714C59056CC93029A8C7350D9F8","8CAFAE75BE65348C80653D927434A43D915A576CD0DADDA5884EFDCCB3DA5E5A"),
        new(2043,6954,4397,6955,563,74,"F3E90C2AABA2CAFD1301654C605FC203592EC3AC20AFA371EE7D06FCF8EFBD86","6CF7F2AC195AAFDB2E19757B68354329260FF46D539873093AB5ED1EBB3D1014"),
        new(982,120814,2107,120915,493,242,"2BCA324399707D8B673A6D78A218F0687AE44CA23D5CA575D9FD4DA42954E47D","27953BA583F74B724C21D7720B5910D5FC167905EFED48CA477C85039F93E96A"),
        new(1551,40895,3343,41096,429,552,"ECE96C72E3C12BA011E2E58EDD343D8F7302AFBEEFC4D91A8CCF1522394392BB","1C1CF842344758BE71291CDED87B4A537AE5CF60295821D8DA485AC681F51131"),
        new(3149,4171,6869,4172,804,14,"2FFAAD1EB9ADA313074BE1831DF91947B1A4DEE3D8BC7FEA2CDEA99550E5964D","CCD501A35916B94D18ED7214AFBB98DFD7E30B85054034EC950B395CFF93007C"),..BulkModels(),..ArchetypeModels()];
    private static readonly Database[] Databases=[
        new(2,9169,2,9171,"C6A71845CBABE4B4118110569E51D40FE98B29647EB2C546F1D01D3C559EF36B","9B9A5C6A82768975F1D47847E4B6A22F18BDDDB1C4A2274FCD78937BA6F6FB72"),
        new(8,33366,7,29098,"B9D53AB9374D3E137A86F2EED297CE3CAA89225832062C3E88D17E3851163EF4","3F6EBC20883404E482CAF4AD22740C57E60FCF0749C6AC8D7A82CA89F3A239D5"),
        new(3,9174,3,9176,"14920CAC954026E825A25FEEFD7E5BB2F4C06F1096F25C72F548DCAEB3C2BE80","128305A3F23B578EF862702FB30636D6CF5B173B1880B5FA666D06F9AF401535"),
        new(5,9179,5,9181,"72FBC6F3170AAFFFE2CE5A740AEF85F071C3B04D3682C79103E4D38E0F034B2F","800D4DB5E6313B83CED6F9D81004BE0B6B20C14C6885032DFDBEE532EE5B83C6"),
        new(44,145515,43,145117,"B3D408EAA6B2E2274DCC7548E6E36B613D7FA3AC58CADDECBB18D859B32E0374","59A4FBD600BA02BB8932E1E10CC563FD8E9532C2F1811EA06524A7C9600D3BAA"),
        new(45,158297,44,158299,"794A00AE1760EA17771E4DCB59968D902DBB9E2D18C9118BF2C6D7D0E8BC2784","68A6A37202B25173CB7ACB2B85641AA4035859F1905898C3386423BC78A56C26"),
        new(35,139402,34,139404,"A1F5982D7827D6E7710C3506E8739DF971F8177F3D036328073D6A26E55DD378","EC2DF059A1941AD166DEBAD7AB64F753D192F0C11506CE167F4BFB686AAB4408"),
        new(63,4297,62,4299,"88BADABF26731AF2E122D097F977A67F2650524A88FE6CEE134B915383D3200F","CDAF62FE7E5675E6B041EE2A9836D3CDFD999AF174031E65D077E81C2769DCF7"),..BulkDatabases(),..ArchetypeDatabases()];
    // Independent read-only no-save chapter receipts; multiple source model assignments are intentional.
    private static readonly (uint CatalogId,uint DatabaseId)[] Observed=[(141,2),(141,8),(300,3),(892,2),(2043,5),(982,44),(982,45),(1551,35),(3149,63),..BulkObserved()];

    public static async Task<GameplayAssignmentResult> ReadAsync(ArchiveSnapshot source,AssetMemoryBudget budget,CancellationToken token=default,(uint CatalogId,uint DatabaseId)? exactLink=null)
    {
        ArgumentNullException.ThrowIfNull(source);ArgumentNullException.ThrowIfNull(budget);
        if(!string.Equals(source.IndexContentId,IndexSha256,StringComparison.OrdinalIgnoreCase))
            return new([],["No verified character assignment evidence for this archive index revision."]);
        var errors=new List<string>();var validatedModels=new Dictionary<uint,(ResourceIdentity Catalog,ResourceIdentity Rig,GameplayHeadContext? Name)>();
        var validatedDatabases=new Dictionary<uint,(ResourceIdentity Database,ResourceIdentity Graph)>();
        var resolver=new ArchiveResourceResolver(source);
        var recordLookup=source.Records.Where(r=>r.Type is 3 or 29 or 4234 or 15000).GroupBy(r=>(r.Type,r.Id)).ToDictionary(g=>g.Key,g=>g.Take(2).ToArray());
        var models=UniquePinned(Models.Where(m=>exactLink is null||m.CatalogId==exactLink.Value.CatalogId),m=>m.CatalogId,"Catalog",errors);
        var databases=UniquePinned(Databases.Where(d=>exactLink is null||d.Id==exactLink.Value.DatabaseId),d=>d.Id,"Database",errors);
        var headContexts=UniquePinned(HeadContexts.Where(n=>exactLink is null||n.CatalogId==exactLink.Value.CatalogId),n=>n.CatalogId,"Stored head context",errors);
        foreach(var model in models)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var c=Exact(model.CatalogOrdinal,3,model.CatalogId);var r=Exact(model.ContainerOrdinal,29,model.ContainerId);
                using var reservation=budget.Reserve(checked(c.StoredSize+65536L),"verified model catalog evidence");
                var bytes=await resolver.ReadAsync(new(source.IndexContentId,c.Ordinal),0,checked((int)c.StoredSize),token).ConfigureAwait(false);
                Require(Hash(bytes)==model.CatalogSha,"model catalog source changed");
                Require(bytes.Length>=36&&bytes.AsSpan(0,8).SequenceEqual("COM_CONT"u8)&&U32(bytes,8)==6,"unsupported model catalog");
                var count=U32(bytes,16);Require(count<=1024&&U32(bytes,12)==4+count*9&&20+count*9+16==bytes.Length,"invalid catalog extent");
                var companion=new List<uint>();for(int i=0;i<count;i++)if(U32(bytes,20+i*9)==29)companion.Add(U32(bytes,24+i*9));
                Require(companion.Count==1&&companion[0]==model.ContainerId,"catalog companion is missing or ambiguous");
                using var lease=await NativeContainerLease.OpenMetadataAsync(source,new(source.IndexContentId,r.Ordinal),budget,token).ConfigureAwait(false);
                var rig=lease.Directory.Objects.Where(x=>x.NativeType==2013).Take(2).ToArray();
                Require(rig.Length==1&&rig[0].NativeId==model.SkeletonId&&rig[0].ClassCount==5&&
                    rig[0].Identity.MemberPath==$"dc-object/{model.Child}/2013/{model.SkeletonId}"&&Hash(rig[0].RawPayload.Span)==model.SkeletonSha,
                    "catalog's sole source rig member changed");
                GameplayHeadContext? name=null;
                if(headContexts.SingleOrDefault(n=>n.CatalogId==model.CatalogId) is {} context)
                {
                    try
                    {
                        using var nameReservation=budget.Reserve(2L*1024*1024,"verified stored head-context name hints");
                        name=ReadHeadContext(lease,rig[0],context,token);
                    }
                    catch(OperationCanceledException){throw;}
                    catch(Exception ex) when(ex is InvalidDataException or ArchiveException or IOException or OverflowException)
                    { errors.Add($"Catalog {model.CatalogId} name: {ex.Message}; source model ID retained."); }
                }
                lease.EnsureUnchanged();
                validatedModels.Add(model.CatalogId,(new(source.IndexContentId,c.Ordinal),rig[0].Identity,name));
            }
            catch(OperationCanceledException){throw;}
            catch(Exception ex) when(ex is InvalidDataException or ArchiveException or IOException or OverflowException)
            {errors.Add($"Catalog {model.CatalogId}: {ex.Message}");}
        }
        foreach(var db in databases)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var r=Exact(db.Ordinal,4234,db.Id);var g=Exact(db.GraphOrdinal,15000,db.GraphId);
                using var reservation=budget.Reserve(checked(r.StoredSize+65536L),"verified animation database evidence");
                var b=await resolver.ReadAsync(new(source.IndexContentId,r.Ordinal),0,checked((int)r.StoredSize),token).ConfigureAwait(false);
                Require(b.Length==86&&Hash(b)==db.Sha&&b.AsSpan(54,8).SequenceEqual("GMK_ANIM"u8)&&U32(b,62)==31&&U32(b,66)==16&&
                    U32(b,70)==15000&&U32(b,74)==db.GraphId&&U32(b,78)==4241&&U32(b,82)==db.Id,"database source or typed graph reference changed");
                Require(g.StoredSize>0&&g.StoredSize<=16*1024*1024,"graph size outside verified bound");
                using var graphReservation=budget.Reserve(checked(g.StoredSize+65536L),"verified graph source hash");
                var graphBytes=await resolver.ReadAsync(new(source.IndexContentId,g.Ordinal),0,checked((int)g.StoredSize),token).ConfigureAwait(false);
                Require(Hash(graphBytes)==db.GraphSha,"graph source changed");
                validatedDatabases.Add(db.Id,(new(source.IndexContentId,r.Ordinal),new(source.IndexContentId,g.Ordinal)));
            }
            catch(OperationCanceledException){throw;}
            catch(Exception ex) when(ex is InvalidDataException or ArchiveException or IOException or OverflowException)
            {errors.Add($"Database {db.Id}: {ex.Message}");}
        }
        var result=new List<GameplayAssignedModel>();
        var observed=Observed.ToHashSet();var declared=ArchetypeDeclared().ToHashSet();
        foreach(var link in observed.Union(declared).OrderBy(l=>l.CatalogId).ThenBy(l=>l.DatabaseId).Where(l=>exactLink is null||l==exactLink.Value))
        {
            if(!validatedModels.TryGetValue(link.CatalogId,out var m)||!validatedDatabases.TryGetValue(link.DatabaseId,out var d))continue;
            var md=models.Single(x=>x.CatalogId==link.CatalogId);var db=databases.Single(x=>x.Id==link.DatabaseId);
            result.Add(new(m.Catalog,m.Rig,md.CatalogId,md.SkeletonId,d.Database,db.Id,d.Graph,db.GraphId,db.GraphSha){StoredHeadContext=m.Name,ObservedActive=observed.Contains(link),ArchetypeDeclared=declared.Contains(link)});
        }
        return new(result.AsReadOnly(),errors.AsReadOnly());
        ResourceRecord Exact(long ordinal,uint type,uint id)
        {
            var matches=recordLookup.GetValueOrDefault((type,id))??Array.Empty<ResourceRecord>();
            Require(matches.Length==1&&matches[0].Ordinal==ordinal&&matches[0].Validity==ResourceValidity.Valid,"missing or ambiguous archive identity");
            return matches[0];
        }
    }
    private static T[] UniquePinned<T>(IEnumerable<T> rows,Func<T,uint> key,string kind,List<string> warnings)
    {
        var valid=new List<T>();foreach(var group in rows.GroupBy(key))
        {
            var values=group.Distinct().Take(2).ToArray();
            if(values.Length==1)valid.Add(values[0]);else warnings.Add($"{kind} {group.Key}: conflicting pinned evidence; identity omitted.");
        }
        return valid.ToArray();
    }
    // A display name is never an identity. Two different source rigs or catalogs must remain separate.
    public static IReadOnlyList<GameplayAssignedModel> DistinctSourceModels(IEnumerable<GameplayAssignedModel> models) =>
        models.DistinctBy(a=>(a.Catalog,a.SourceRig)).ToArray();

    // Only exact eyelid shape names qualify a head context. Unrelated additions are preserved.
    public static bool ValidateHeadContextLabels(IEnumerable<string> labels,string expectedPrefix)
    {
        const string left=".L_EyeLid_BS",right=".R_EyeLid_BS";
        var contexts=labels.Where(label=>label.EndsWith("_HEAD_BS"+left,StringComparison.Ordinal)||
            label.EndsWith("_HEAD_BS"+right,StringComparison.Ordinal)).Take(3).ToArray();
        return contexts.Length==2&&contexts.Count(label=>label==expectedPrefix+left)==1&&
            contexts.Count(label=>label==expectedPrefix+right)==1;
    }
    private static GameplayHeadContext ReadHeadContext(NativeContainerLease lease,NativeObjectFrame rig,HeadContext context,CancellationToken token)
    {
        string prefix=context.Prefix;
        string left=prefix+".L_EyeLid_BS",right=prefix+".R_EyeLid_BS";
        Require(new SceneEntityReader().TryRead(rig,out var entity,out _,token)&&entity is not null,
            "source entity prefix unavailable");
        Require(new NativeMeshPrefixReader().TryRead(rig,entity!,out var mesh,out _,token)&&mesh is not null&&mesh.GroupIndex==context.Group,
            "source mesh context unavailable");
        var resolver=new NativeReferenceResolver(lease.Directory);
        var linked=mesh!.Lods.Select(l=>resolver.Resolve(l.MeshData)).Where(r=>r.Status==ReferenceStatus.Unique&&r.Candidates.Count==1)
            .Select(r=>r.Candidates[0]).Distinct().Where(i=>i.MemberPath==context.MeshPath).ToArray();
        Require(linked.Length==1,"stored name mesh is not uniquely referenced");
        var frame=lease.Directory.Objects.SingleOrDefault(f=>f.Identity==linked[0]);
        Require(frame is not null&&Hash(frame.RawPayload.Span)==context.MeshSha,
            "stored name mesh source changed");
        Require(new NativeMeshNameReader().TryReadInventoryHints(frame!,-1,out var hints,out _,4096,512,1024*1024,token)&&hints is not null,
            "stored name hints unavailable");
        var shapeNames=hints!.ShapeNames.Where(n=>n.GroupOrdinal==mesh.GroupIndex).Select(n=>(Text:System.Text.Encoding.UTF8.GetString(n.RawBytes.Span),Extent:n.BytesExtent)).ToArray();
        Require(ValidateHeadContextLabels(shapeNames.Select(n=>n.Text),prefix),"stored head-context labels ambiguous");
        var l=shapeNames.Single(n=>n.Text==left);var r=shapeNames.Single(n=>n.Text==right);
        Require(l.Extent.Offset==context.LeftOffset&&l.Extent.Length==context.Length&&r.Extent.Offset==context.RightOffset&&r.Extent.Length==context.Length,
            "stored head-context label extents changed");
        return new(context.DisplayName,linked[0],left,right,l.Extent,r.Extent);
    }
    private static uint U32(byte[] bytes,int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
    private static string Hash(ReadOnlySpan<byte> bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private static void Require(bool ok,string diagnostic){if(!ok)throw new InvalidDataException(diagnostic);}
}
