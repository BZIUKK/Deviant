using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Formats.Containers;
using Deviant.Formats.Scenes;

// A detached acceptance fixture only. It never serializes a directory, writes
// a sidecar or archive, or claims the game's native save/load behavior.
internal static class NodeTranslationRoundTripChecks
{
    private const string Index = "e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4";
    private const string PhysicalRevision = "4134d0e3465f6c8b37d03022fc026b60057dfb5ef96d013dd8c138bbb771a002";
    private const int Local = 32, StoredWorld = 96, PayloadSize = 196;
    private static readonly int[] TranslationOffsets = [44, 40, 36]; // M41, M42, M43; reversed matrix words
    private sealed record Pin(long Ordinal, string Member, uint Id, string ParentMember, long LocalExtent, string Volume,
        long Offset, long Size, string PhysicalSha, string WholeSha, string ParsedLocalSha);
    private static readonly Pin[] Cases =
    [
        new(64905, "dc-object/3/2002/394760", 394760, "dc-object/12/2002/394758", 2464, "BigFile_PC.d05",
            600524800,445131,"5384f1c480f425e5b8597a588997354fd73ea59dd25a15d0db71e2206d7636ae",
            "02633a0a39afe1dc5faeb057544dd19c5425a9bb31c4caa5bbf483a555175544",
            "9339351455c300e7184ef002034a3f7674a762badfd4528df9949623e355a3d8"),
        new(136772,"dc-object/3/2002/462670",462670,"dc-object/127/2002/459359",2100,"BigFile_PC.d11",
            37285888,1680080,"7662032b4eac615a2bfbba8797e1902e2813b407c99c000de79b5ff5f6c5fcd3",
            "f6f7c4d064d6a1f7260c32d18ddffc8bc9cd387965398cbd2190213490d68fe9",
            "a070d29ceb980db401f9d9d7058afae7522ad2669066168e8b96d42dab9f4910")
    ];

    public static async Task<int> RunAsync(string indexPath)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            Console.WriteLine("PASS " + message); checks++;
        }
        try
        {
            var source = await new ArchiveReader().OpenAsync(indexPath, cancellationToken: token);
            var revision = new SourceRevision(source.IndexContentId, source.PhysicalSourceStamp);
            Check(revision == new SourceRevision(Index, PhysicalRevision), "exact archive content and physical revision pinned");
            foreach (var pin in Cases)
            {
                token.ThrowIfCancellationRequested();
                var decoded = await new SegsContainerReader().ReadAsync(source, source.Records[checked((int)pin.Ordinal)],
                    new SegsDecodeLimits(16*1024*1024,64*1024*1024), token);
                var inspected = new NativeObjectDirectoryLoader().Read(decoded, token);
                var directory = inspected.Value ?? throw new InvalidDataException("Expected exact complete directory");
                var identity = new ResourceIdentity(Index,pin.Ordinal,pin.Member);
                var expectedExtent = new SourceExtent(pin.Volume,pin.Offset,pin.Size,pin.PhysicalSha);
                Check(inspected.Revision == revision && directory.Revision == revision && directory.Identity == new ResourceIdentity(Index,pin.Ordinal) &&
                    inspected.Extents is [var extent] && extent == expectedExtent && !directory.IsMetadataOnly,
                    $"{pin.Ordinal} complete exact physical SHA-256 / decoded owner pin");
                var frame = directory.Objects.Single(item => item.Identity == identity && item.NativeType == NodeRecordReader.NativeType && item.NativeId == pin.Id);
                Check(frame.RawPayload.Length == PayloadSize && frame.PayloadExtent.Length == PayloadSize && frame.PayloadExtent.Offset+Local == pin.LocalExtent,
                    $"{pin.Ordinal} exact 196-byte member and local field extent");
                byte[] before=frame.RawPayload.ToArray(); var beforeSha=Hash(before);
                var reader = new NodeRecordReader();
                var read=reader.Read(frame,revision,inspected.Extents,inspected.Steps,token);
                var record=read.Value ?? throw new InvalidDataException("NODE envelope rejected");
                Check(beforeSha == pin.WholeSha && read.Steps.Last().PayloadSha256 == beforeSha && read.Identity == identity &&
                    record.FieldExtents["StoredLocalTransform"] == new DecodedExtent(frame.PayloadExtent.Container,pin.LocalExtent,64) &&
                    record.FieldExtents["StoredWorldTransform"] == new DecodedExtent(frame.PayloadExtent.Container,pin.LocalExtent+64,64),
                    $"{pin.Ordinal} independent whole payload SHA and exact matrix extents");
                byte[] local=Encode(record.StoredLocalTransform),world=Encode(record.StoredWorldTransform);
                Check(local.AsSpan().SequenceEqual(before.AsSpan(Local,64)) && world.AsSpan().SequenceEqual(before.AsSpan(StoredWorld,64)),
                    $"{pin.Ordinal} both original matrices re-encode bit-identical raw reversed words");
                Check(Hash(local)==pin.ParsedLocalSha,$"{pin.Ordinal} prior independently observed exact local matrix digest matches");
                var graph=ReadGraph(directory,inspected.Extents,token);
                var eligible=Eligible(directory,graph,identity);
                Check(eligible is not null && eligible.ParentIdentity?.MemberPath==pin.ParentMember,
                    $"{pin.Ordinal} exact simple leaf and unique same-directory parent chain");
                var original=eligible!;
                Check(SceneTransformMath.TryRead(original.LocalTransform!,out var oldLocal)&&SceneTransformMath.TryRead(original.WorldTransform!,out var oldWorld)&&
                    SceneTransformMath.TryRead(record.StoredWorldTransform,out var stored)&&stored!=oldWorld,
                    $"{pin.Ordinal} stored world differs from derived world; preserve original stored bytes");
                var parent=graph.Nodes.Single(n=>n.Identity==original.ParentIdentity);
                if(!SceneTransformMath.TryRead(parent.WorldTransform!,out var parentWorld)||!SceneTransformMath.TryRead(original.LocalTransform!,out oldLocal))
                    throw new InvalidDataException("Exact parent or local transform unavailable");
                var changedLocal=oldLocal;changedLocal.Translation+=new Vector3(.125f,-.25f,.5f);
                byte[] changed=before.ToArray();var preimage=TranslationOffsets.Select(at=>Word(before,at)).ToArray();
                var replacement=new[]{changedLocal.M41,changedLocal.M42,changedLocal.M43};
                for(int i=0;i<3;i++)Write(changed,TranslationOffsets[i],BitConverter.SingleToUInt32Bits(replacement[i]));
                Check(TranslationOffsets.All(at=>Word(before,at)!=Word(changed,at))&&
                    Enumerable.Range(0,PayloadSize).All(at=>TranslationOffsets.Any(offset=>at>=offset&&at<offset+4)||before[at]==changed[at]),
                    $"{pin.Ordinal} only three exact local translation words changed; all other bytes including world/refs untouched");
                var replaced=frame with { RawPayload=changed };
                var clone=Replace(directory,replaced);
                var reread=reader.Read(replaced,revision,inspected.Extents,inspected.Steps,token);
                var modified=reread.Value??throw new InvalidDataException("Modified detached frame rejected");
                var rebuilt=ReadGraph(clone,inspected.Extents,token);
                var rebuiltNode=Eligible(clone,rebuilt,identity);
                Check(rebuiltNode is not null&&SceneTransformMath.TryRead(rebuiltNode.LocalTransform!,out var localRead)&&localRead==changedLocal&&
                    SceneTransformMath.TryRead(rebuiltNode.WorldTransform!,out var worldRead)&&worldRead==changedLocal*parentWorld,
                    $"{pin.Ordinal} normal NODE reader and hierarchy round-trip exact expected local * parent world");
                Check(reread.Steps.Last().PayloadSha256==Hash(changed)&&modified.Parent==record.Parent&&modified.FirstChild==record.FirstChild&&
                    modified.NextSibling==record.NextSibling&&modified.Flags==record.Flags&&modified.Pivot==record.Pivot&&
                    modified.Word172==record.Word172&&modified.Word176==record.Word176&&world.AsSpan().SequenceEqual(Encode(modified.StoredWorldTransform)),
                    $"{pin.Ordinal} other native data/unknown words and stored world bit-identical after re-read");
                Check(graph.Nodes.Where(n=>n.Identity!=identity).All(old=>
                    rebuilt.Nodes.Single(n=>n.Identity==old.Identity) is var next && next.TransformStatus==old.TransformStatus &&
                    Same(old.LocalTransform,next.LocalTransform)&&Same(old.WorldTransform,next.WorldTransform)),
                    $"{pin.Ordinal} all other node transforms unchanged in detached graph");
                var reverse=changed.ToArray();for(int i=0;i<3;i++)Write(reverse,TranslationOffsets[i],preimage[i]);
                Check(reverse.AsSpan().SequenceEqual(before)&&Hash(reverse)==beforeSha&&frame.RawPayload.Span.SequenceEqual(before)&&
                    directory.Objects.Single(item=>item.Identity==identity).RawPayload.Span.SequenceEqual(before),
                    $"{pin.Ordinal} exact inverse preimage and original source member untouched");
                Console.WriteLine($"RECEIPT {identity.Key} whole196={beforeSha} local64={Hash(local)} storedWorld64={Hash(world)} changed196={Hash(changed)} preimageWords={string.Join(',',preimage.Select(w=>$"{w:X8}"))}");

                // All controls are detached clones. They use the same native reader
                // and reference resolver; no raw source or directory is replaced.
                bool Refused(NativeObjectDirectoryDocument test)
                {
                    try { return Eligible(test,ReadGraph(test,inspected.Extents,token),identity) is null; }
                    catch(InvalidDataException){return true;}
                    catch(ArgumentException){return true;}
                }
                NativeObjectDirectoryDocument Alter(Action<byte[]> change)
                { var raw=before.ToArray();change(raw);return Replace(directory,frame with {RawPayload=raw}); }
                Check(Refused(Replace(directory,frame with {RawPayload=before.AsMemory(0,195)}))&&Refused(Alter(raw=>Write(raw,12,4))),
                    $"{pin.Ordinal} truncated or unsupported NODE version rejected");
                Check(Refused(Alter(raw=>Write(raw,16,9)))&&Refused(Alter(raw=>Write(raw,20,BitConverter.SingleToUInt32Bits(1f))))&&
                    Refused(Alter(raw=>Write(raw,168,0))), $"{pin.Ordinal} pivot flag/nonzero pivot/attachment rejected");
                Check(Refused(Alter(raw=>Write(raw,TranslationOffsets[0],0x7fc00000)))&&Refused(Alter(raw=>Write(raw,Local,0))),
                    $"{pin.Ordinal} nonfinite or non-affine matrix rejected");
                Check(Refused(Alter(raw=>Write(raw,164,0xffffffff)))&&Refused(Alter(raw=>Write(raw,160,2138)))&&
                    Refused(Alter(raw=>Write(raw,164,pin.Id))), $"{pin.Ordinal} missing/foreign type/cyclic parent rejected");
                Check(Refused(Alter(raw=>{Write(raw,180,NodeRecordReader.NativeType);Write(raw,184,pin.Id);})),
                    $"{pin.Ordinal} cyclic sibling chain rejected");
                var parentFrame=directory.Objects.Single(item=>item.Identity==original.ParentIdentity);
                var duplicate=parentFrame with {Identity=parentFrame.Identity with {MemberPath=$"dc-object/999999/2002/{parentFrame.NativeId}"},DirectoryIndex=999999};
                Check(Refused(directory with {Objects=[..directory.Objects,duplicate]}),$"{pin.Ordinal} duplicate typed parent ID ambiguity rejected");
                var foreign=directory with {Revision=new SourceRevision(revision.IndexContentId,new string('0',64))};
                Check(foreign.Revision!=revision&&Eligible(directory,graph with {Revision=foreign.Revision},identity) is null,
                    $"{pin.Ordinal} foreign revision graph cannot be admitted");
                var nonLeaf=graph.Nodes.First(n=>n.Children.Count>0);
                Check(Eligible(directory,graph,nonLeaf.Identity) is null,$"{pin.Ordinal} non-leaf hierarchy target refused");
            }
            Console.WriteLine($"Detached NODE translation round-trip checks: {checks}; no native writes, save or game execution.");
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }

    private static NativeObjectDirectoryDocument Replace(NativeObjectDirectoryDocument directory,NativeObjectFrame changed) =>
        directory with {Objects=directory.Objects.Select(frame=>frame.Identity==changed.Identity?changed:frame).ToArray()};
    private static SceneHierarchy ReadGraph(NativeObjectDirectoryDocument directory,IReadOnlyList<SourceExtent> extents,CancellationToken token)
    {
        var reader=new NodeRecordReader();
        var records=directory.Objects.Where(frame=>frame.NativeType==NodeRecordReader.NativeType)
            .Select(frame=>reader.Read(frame,directory.Revision,extents,token:token).Value??throw new InvalidDataException("NODE parse refused")).ToArray();
        return new SceneHierarchyBuilder().Build(directory,records,token:token);
    }
    private static SceneHierarchyNode? Eligible(NativeObjectDirectoryDocument directory,SceneHierarchy graph,ResourceIdentity identity)
    {
        if(graph.Revision!=directory.Revision||graph.Container!=directory.Identity||graph.Diagnostics.Count!=0||identity.Ordinal!=directory.Identity.Ordinal||
            identity.IndexContentId!=directory.Identity.IndexContentId)return null;
        var byIdentity=graph.Nodes.ToDictionary(node=>node.Identity);
        if(!byIdentity.TryGetValue(identity,out var first)||first.Children.Count!=0||first.Record.FirstChild is not null)return null;
        var seen=new HashSet<ResourceIdentity>();var current=first;
        while(true)
        {
            var node=current.Record;
            if(!seen.Add(node.Identity)||node.Revision!=directory.Revision||node.Flags!=8||node.Pivot!=Vector3.Zero||node.ParentAttachmentIndex!=-1||
                directory.FindNative(NodeRecordReader.NativeType,node.NativeId) is not [var native]||native.Identity!=node.Identity||
                current.TransformStatus!=SceneTransformStatus.Available||!Affine(current.LocalTransform)||!Affine(current.WorldTransform))return null;
            if(node.Parent is null)return current.ParentIdentity is null?first:null;
            if(node.Parent.Namespace!=IdentifierNamespace.Native||node.Parent.ResourceType!=NodeRecordReader.NativeType||node.Parent.Owner!=node.Identity||
                current.ParentResolution is not {Status:ReferenceStatus.Unique,Candidates:[var parent]}||parent!=current.ParentIdentity||
                !byIdentity.TryGetValue(parent,out current!))return null;
        }
    }
    private static bool Affine(SourceTransform? source) => source is not null&&SceneTransformMath.TryRead(source,out var m)&&
        m.M14==0&&m.M24==0&&m.M34==0&&m.M44==1&&float.IsFinite(m.GetDeterminant())&&m.GetDeterminant()!=0;
    private static byte[] Encode(SourceTransform matrix)
    {
        if(matrix.Elements.Count!=16||matrix.Layout!=MatrixLayout.RowMajor||matrix.VectorSide!=VectorMultiplicationSide.Row)
            throw new InvalidDataException("Unexpected matrix profile");
        var bytes=new byte[64];for(int i=0;i<16;i++)Write(bytes,4*i,BitConverter.SingleToUInt32Bits(matrix.Elements[15-i]));return bytes;
    }
    private static bool Same(SourceTransform? a,SourceTransform? b)=>a is null?b is null:b is not null&&Encode(a).AsSpan().SequenceEqual(Encode(b));
    private static uint Word(byte[] bytes,int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset,4));
    private static void Write(byte[] bytes,int offset,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset,4),value);
    private static string Hash(ReadOnlySpan<byte> bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
