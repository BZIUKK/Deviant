using System.Buffers.Binary;
using System.Collections;
using System.Collections.Immutable;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Containers;
using Deviant.Formats.Scenes;

internal static class GenericNodeTranslationRecipeChecks
{
    private static readonly SegsDecodeLimits Limits=new(2*1024*1024,16*1024*1024,256);
    public static async Task<int> RunAsync(string path)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=timeout.Token;
        int checks=0;
        void Check(bool ok,string text){if(!ok)throw new InvalidOperationException(text);Console.WriteLine("PASS "+text);checks++;}
        try
        {
            var source=await new ArchiveReader().OpenAsync(path,cancellationToken:token);
            Check(source.IndexContentId=="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4"&&source.PhysicalSourceStamp=="4134d0e3465f6c8b37d03022fc026b60057dfb5ef96d013dd8c138bbb771a002","actual fixture revision pinned, no product IDs");
            var revision=new SourceRevision(source.IndexContentId,source.PhysicalSourceStamp);
            var depPath=Path.ChangeExtension(source.IndexPath,".dep");var info=new FileInfo(depPath);
            if(info.Length is <28 or >64*1024*1024)throw new InvalidDataException("DEP fixture outside bounded input");
            var dep=await File.ReadAllBytesAsync(depPath,token);var depSha=Hash(dep);
            Check(depSha=="c47f0fde7bd550ac88fca73ce67c97500460b788af5add98d18e756892ffee9e","pinned actual DEP preimage");
            var resolver=new ArchiveResourceResolver(source);var validator=new NodeTranslationRecipeValidator();
            foreach(var fixture in new[]{(Ordinal:64905,Owner:64904,Member:"dc-object/3/2002/394760",Changed:"5fb127515280d1fbe45cca6318ccc4392d07ea033e89cdc9d6b8e25ac5844cad"),(Ordinal:136772,Owner:136771,Member:"dc-object/3/2002/462670",Changed:"c2baf83fa446e8ea19bc3431d931ee32a32675d8aa26ad0c4dc77ffaa119bd56")})
            {
                var row=source.Records[fixture.Ordinal];var ownerRow=source.Records[fixture.Owner];var identity=new ResourceIdentity(source.IndexContentId,row.Ordinal);
                var ownerId=new ResourceIdentity(source.IndexContentId,ownerRow.Ordinal);
                var stored=await resolver.ReadAsync(identity,0,checked((int)row.StoredSize),token);
                var extent=new SourceExtent(row.VolumeName,row.Offset,stored.Length,Hash(stored));
                var ownerHeader=await resolver.ReadAsync(ownerId,0,20,token);uint ownerCount=Word(ownerHeader,16);
                if(ownerCount>4096)throw new InvalidDataException("Owner table fixture outside limit");
                var owner=await resolver.ReadAsync(ownerId,0,checked(20+(int)ownerCount*9),token);
                var ownerExtent=new SourceExtent(ownerRow.VolumeName,ownerRow.Offset,owner.Length,Hash(owner));
                var node=identity with {MemberPath=fixture.Member};var delta=new Vector3(.125f,-.25f,.5f);
                NodeTranslationValidationResult Create(ResourceIdentity member,Vector3 change)=>validator.Create(source,member,fixture.Owner,stored,extent,owner,ownerExtent,dep,change,token);
                NodeTranslationValidationResult Validate(NodeTranslationRecipe recipe)=>validator.Validate(recipe,source,stored,extent,owner,ownerExtent,dep,token);
                var result=Create(node,delta);Console.WriteLine($"CREATE {fixture.Ordinal}: {result.Diagnostic??"accepted"}");
                Check(result.IsValid&&result.Recipe is {Scope:NodeTranslationScope.SourceNodeAllUses}&&result.Receipt?.ChangedNodeSha256==fixture.Changed,$"{fixture.Ordinal} dynamic recipe exact source-all-uses/known changed NODE digest");
                var recipe=result.Recipe!;var receipt=result.Receipt!;var validated=Validate(recipe);
                Check(validated.IsValid&&validated.Recipe?.Before==recipe.Before&&validated.Recipe?.After==recipe.After&&validated.Recipe!.ParentChain.SequenceEqual(recipe.ParentChain)&&validated.Receipt==receipt&&receipt.ResourceBytes==stored.Length&&receipt.DetachedCompressedBytes<=receipt.AllocatedChunkBytes,$"{fixture.Ordinal} independent revalidation of immutable recipe and same-size fit/inverse");
                Console.WriteLine($"RECIPE {recipe.Node.Key} parents={recipe.ParentChain.Length} before={recipe.Before} after={recipe.After} compressed={receipt.OriginalCompressedBytes}->{receipt.DetachedCompressedBytes}/{receipt.AllocatedChunkBytes} detachedSHA={receipt.DetachedResourceSha256}");
                Check(!Validate(recipe with {Revision=revision with {PhysicalSourceStamp=new string('0',64)}}).IsValid&&!Validate(recipe with {Scope=(NodeTranslationScope)99}).IsValid&&!Validate(recipe with {Schema="unknown"}).IsValid,$"{fixture.Ordinal} stale revision, unknown scope or schema refused");
                Check(!Validate(recipe with {Before=recipe.Before with {X=recipe.Before.X^1}}).IsValid&& !Validate(recipe with {After=recipe.After with {Y=recipe.After.Y^1}}).IsValid&& !Validate(recipe with {ParentChain=recipe.ParentChain.SetItem(0,recipe.ParentChain[0] with {PayloadSha256=new string('0',64)})}).IsValid,$"{fixture.Ordinal} forged preimage/replacement/ancestor proof refused");
                Check(!Validate(recipe with {Node=node with {MemberPath="dc-object/999999/2002/1"}}).IsValid&&!Validate(recipe with {ResourceExtent=extent with {PayloadSha256=new string('0',64)}}).IsValid,$"{fixture.Ordinal} different exact member or resource hash refused");
                var corrupted=stored.ToArray();corrupted[^1]^=1;
                Check(!validator.Validate(recipe,source,corrupted,extent,owner,ownerExtent,dep,token).IsValid&&!validator.Validate(recipe,source,stored,extent,owner,ownerExtent with {Offset=ownerExtent.Offset+1},dep,token).IsValid,$"{fixture.Ordinal} actual corrupt source bytes or foreign owner table extent refused");
                Check(!Create(node,new Vector3(float.NaN,0,0)).IsValid&&!Create(node,new Vector3(10001,0,0)).IsValid,$"{fixture.Ordinal} nonfinite/out-of-range delta refused");
                Check(!Create(node,Vector3.Zero).IsValid,$"{fixture.Ordinal} no-op translation returns no recipe");
                var parsed=new SegsContainerReader().Parse(stored,identity,revision,extent,row.AlternativeSize,Limits,token);
                var doc=parsed.Value??throw new InvalidDataException("Fixture SEGS unavailable");
                var directory=new NativeObjectDirectoryLoader().Read(parsed,token).Value??throw new InvalidDataException("Fixture directory unavailable");
                var nodeReader=new NodeRecordReader();var records=directory.Objects.Where(f=>f.NativeType==NodeRecordReader.NativeType).Select(f=>nodeReader.Read(f,revision,parsed.Extents,token:token).Value!).ToArray();
                var graph=new SceneHierarchyBuilder().Build(directory,records,token:token);
                var nonLeaf=graph.Nodes.First(n=>n.Children.Count>0);
                Check(!Create(nonLeaf.Identity,delta).IsValid,$"{fixture.Ordinal} actual non-leaf hierarchy target refused");
                if(fixture.Ordinal==64905)
                {
                    var third=graph.Nodes.Where(n=>n.Identity!=node&&n.Children.Count==0&&n.Record.FirstChild is null&&n.Record.Flags==8&&n.Record.Pivot==Vector3.Zero&&n.Record.ParentAttachmentIndex==-1&&n.Record.PayloadExtent.Offset<=65536-196&&n.TransformStatus==SceneTransformStatus.Available).OrderBy(n=>n.Record.PayloadExtent.Offset).First();
                    var thirdResult=Create(third.Identity,new Vector3(.25f,0,0));Console.WriteLine("THIRD "+third.Identity.Key+" outcome="+(thirdResult.Diagnostic??"accepted"));
                    Check(thirdResult.IsValid&&thirdResult.Recipe is { } thirdRecipe&&thirdRecipe.Node==third.Identity&&thirdRecipe.NativeId!=recipe.NativeId&&thirdRecipe.Before.Y==thirdRecipe.After.Y&&thirdRecipe.Before.Z==thirdRecipe.After.Z&&thirdRecipe.Before.X!=thirdRecipe.After.X,"independently selected third actual member; unchanged axes preserved bit-exact");
                    Check(Validate(thirdResult.Recipe!).IsValid,"third dynamically selected source recipe independently revalidated");
                    var foreignIndex=source with {Records=new RecordOverlay(source.Records,0,source.Records[0] with {Type=row.Type,Id=row.Id})};
                    Check(!validator.Create(foreignIndex,node,fixture.Owner,stored,extent,owner,ownerExtent,dep,delta,token).IsValid,"duplicate top-level typed source refused without copying index");
                    var ambiguousOwner=source with {Records=new RecordOverlay(source.Records,0,source.Records[0] with {Type=ownerRow.Type,Id=ownerRow.Id})};
                    Check(!validator.Create(ambiguousOwner,node,fixture.Owner,stored,extent,owner,ownerExtent,dep,delta,token).IsValid,"duplicate top-level owner typed key refused");
                    var oversized=source with {Records=new RecordOverlay(source.Records,fixture.Ordinal,row with {StoredSize=NodeTranslationRecipeValidator.MaximumStoredBytes+1L})};
                    Check(!validator.Create(oversized,node,fixture.Owner,stored,extent,owner,ownerExtent,dep,delta,token).IsValid,"resource >2MiB cap refused before decode");
                    int depOffset=FindAnotherPair(dep,source,fixture.Ordinal,row.Id);var saved=dep.AsSpan(depOffset,8).ToArray();
                    try
                    {
                        BinaryPrimitives.WriteUInt32BigEndian(dep.AsSpan(depOffset,4),29);BinaryPrimitives.WriteUInt32BigEndian(dep.AsSpan(depOffset+4,4),row.Id);
                        var ambiguous=Create(node,delta);Check(!ambiguous.IsValid&&ambiguous.Diagnostic!.Contains("dependency owner"),"valid-framed duplicate exact DEP candidate refused");
                    }
                    finally{saved.CopyTo(dep.AsSpan(depOffset,8));}
                    Check(Hash(dep)==depSha,"test-only DEP preimage restored exactly; no file touched");
                    var badHeader=dep[0];try{dep[0]^=1;Check(!Create(node,delta).IsValid,"malformed DEP header refused");}finally{dep[0]=badHeader;}
                    Check(!validator.Create(source,node,fixture.Owner,stored,extent,owner,ownerExtent,dep.AsMemory(0,dep.Length-1),delta,token).IsValid,"truncated DEP table refused");
                    Check(!validator.Validate(null!,source,stored,extent,owner,ownerExtent,dep,token).IsValid,"missing immutable recipe refused");
                    var target=directory.Objects.Single(f=>f.Identity==node);
                    var readGraph=typeof(NodeTranslationRecipeValidator).GetMethod("ReadGraph",BindingFlags.Static|BindingFlags.NonPublic)!;
                    var tryLeaf=typeof(NodeTranslationRecipeValidator).GetMethod("TryLeaf",BindingFlags.Static|BindingFlags.NonPublic)!;
                    bool Refused(Action<byte[]> mutation)
                    {
                        var bytes=target.RawPayload.ToArray();mutation(bytes);var clone=directory with {Objects=directory.Objects.Select(f=>f.Identity==node?f with {RawPayload=bytes}:f).ToArray()};
                        try{var g=(SceneHierarchy)readGraph.Invoke(null,[clone,parsed.Extents,token])!;return !(bool)tryLeaf.Invoke(null,[clone,g,node,null,default(ImmutableArray<NodeTranslationAncestorPin>),token])!;}
                        catch(TargetInvocationException e) when(e.InnerException is InvalidDataException or ArgumentException){return true;}
                    }
                    Check(Refused(b=>Write(b,16,9))&&Refused(b=>Write(b,20,BitConverter.SingleToUInt32Bits(1f)))&&Refused(b=>Write(b,168,0)),"generic leaf gate refuses wrong flags, pivot and attachment");
                    Check(Refused(b=>Write(b,32,0))&&Refused(b=>Write(b,44,0x7fc00000))&&Refused(b=>Write(b,164,target.NativeId)),"generic leaf gate refuses non-affine, nonfinite and cyclic parent");
                    Check(Refused(b=>Write(b,160,2138))&&Refused(b=>{Write(b,180,2002);Write(b,184,target.NativeId);}),"generic leaf gate refuses foreign parent and cyclic sibling");
                    var fit=typeof(NodeTranslationRecipeValidator).GetMethod("TryBuildSameSize",BindingFlags.Static|BindingFlags.NonPublic)!;
                    byte[] originalZlib=stored.AsSpan(recipe.Chunk.DataStart,recipe.Chunk.OriginalCompressedBytes).ToArray();var originalDecoded=doc.Chunks[0].DecodedBytes;
                    object? Fit(byte[] original,byte[] zlib)=>fit.Invoke(null,[new ReadOnlyMemory<byte>(original),doc,recipe.Chunk,zlib,originalDecoded]);
                    Check(Fit(stored,originalZlib) is byte[] noOp&&noOp.AsSpan().SequenceEqual(stored),"generic fit baseline byte-identical");
                    Check(Fit(stored,new byte[recipe.Chunk.AllocatedBytes+1]) is null,"generic fit rejects compressed allocation +1 (no relocation)");
                    var badGap=stored.ToArray();badGap[recipe.Chunk.DataStart+recipe.Chunk.OriginalCompressedBytes]=1;
                    Check(Fit(badGap,originalZlib) is null,"generic fit rejects nonzero original slack");
                    var badTable=stored.ToArray();badTable[20]^=2;var badZlib=originalZlib.ToArray();badZlib[^1]^=1;
                    Check(Fit(badTable,originalZlib) is null&&Fit(stored,badZlib) is null,"generic fit rejects invalid table and Adler trailer");
                }
                Check(Hash(stored)==extent.PayloadSha256&&Hash(owner)==ownerExtent.PayloadSha256&&Hash(dep)==depSha,$"{fixture.Ordinal} all original supplied memory unchanged");
            }
            Console.WriteLine($"Generic immutable translation recipe checks: {checks}; source NODE all uses, no native bytes exported or written.");return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
    private sealed class RecordOverlay(IReadOnlyList<ResourceRecord> before,int index,ResourceRecord replaced):IReadOnlyList<ResourceRecord>
    {
        public int Count=>before.Count;public ResourceRecord this[int i]=>i==index?replaced:before[i];
        public IEnumerator<ResourceRecord> GetEnumerator(){for(int i=0;i<Count;i++)yield return this[i];}
        IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
    }
    private static int FindAnotherPair(byte[] dep,ArchiveSnapshot snapshot,int ownerOrdinal,uint targetId)
    {
        int at=28;foreach(var row in snapshot.Records)
        {
            int count=checked((int)BinaryPrimitives.ReadUInt32BigEndian(dep.AsSpan(at+12,4)));at+=16;
            if(row.Ordinal==ownerOrdinal)for(int i=0;i<count;i++){int pos=at+i*20;if(BinaryPrimitives.ReadUInt32BigEndian(dep.AsSpan(pos,4))!=29||BinaryPrimitives.ReadUInt32BigEndian(dep.AsSpan(pos+4,4))!=targetId)return pos;}
            at=checked(at+count*20);
        }
        throw new InvalidDataException("No exact fixture pair for duplicate control");
    }
    private static uint Word(byte[] bytes,int at)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at,4));
    private static void Write(byte[] bytes,int at,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at,4),value);
    private static string Hash(ReadOnlySpan<byte> bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
