using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Export.Models;

internal static class KaraRotationOrderRoundtripProbe
{
    const long ReadCap=512L*1024*1024,FileCap=64L*1024*1024;
    const long TickRate=46_186_158_000;
    static string Hash(ReadOnlySpan<byte> b)=>Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
    static long Tick(double t)=>checked((long)Math.Round(t*TickRate,MidpointRounding.AwayFromZero));
    static string Key(ResourceIdentity id)=>id.Key;
    static string Revision(SourceRevision r)=>r.IndexContentId+":"+r.PhysicalSourceStamp;
    public static async Task RunAsync(string input,string output,Action<NativeAnimationRigBinding,FbxAnimationExportInput,CancellationToken> independent,bool correctedOnly=false)
    {
        output=Path.GetFullPath(output);string local=Path.GetFullPath(".local");
        if(!string.Equals(Path.GetDirectoryName(output),local,StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(output).StartsWith("fbx-roundtrip-kara-order-",StringComparison.Ordinal)||
           Directory.Exists(output)||File.Exists(output)||!Directory.Exists(local)||(File.GetAttributes(local)&FileAttributes.ReparsePoint)!=0||
           new DriveInfo(Path.GetPathRoot(output)!).AvailableFreeSpace<512L*1024*1024)throw new InvalidDataException("New safe canonical output and free-space preflight required.");
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(5));var ct=stop.Token;var watch=Stopwatch.StartNew();long requested=0;
        long admittedCap=correctedOnly?192L*1024*1024:ReadCap;
        void Admit(string stage,long n){ct.ThrowIfCancellationRequested();if(n<0||n>admittedCap-requested)throw new InvalidDataException("Exact rotation-order roundtrip archive cap.");requested+=n;}
        using var admission=AssetLoadDiagnostics.UseArchiveReadAdmission(Admit);
        string idx=ArchiveReader.ResolveIndex(input);Admit("IndexOpen",checked(new FileInfo(idx).Length*2));
        var source=await new ArchiveReader().OpenAsync(idx,cancellationToken:ct);
        if(source.IndexContentId!="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4")throw new InvalidDataException("Pinned archive identity differs.");
        var revision=new SourceRevision(source.IndexContentId,source.PhysicalSourceStamp);
        ResourceIdentity Id(long o)=>new(source.IndexContentId,o);
        var budget=new AssetMemoryBudget(2L*1024*1024*1024);
        // Independent direct matrix reconstruction of all six physical channel orders.
        foreach(var order in Enum.GetValues<FbxRotationOrder>())
        foreach(var e in new[]{new Vector3(20,30,40),new Vector3(-179,89.98f,175),new Vector3(90,-90,180),new Vector3(425,-231,719)})
        {
            var q=FbxEulerContinuity.ToRotation(e,order);var c=FbxEulerContinuity.ToCanonical(q,order);
            var u=FbxEulerContinuity.NearestEquivalent(c,e,order);
            if(RotationDistance(IndependentMatrix(e.X*Math.PI/180,e.Y*Math.PI/180,e.Z*Math.PI/180,order),QuaternionMatrix(q))>1e-5||
                RotationDistance(IndependentMatrix(u.X*Math.PI/180,u.Y*Math.PI/180,u.Z*Math.PI/180,order),QuaternionMatrix(q))>1e-5)
                throw new InvalidDataException("Six-order physical channel inverse mismatch.");
        }
        try{_ =FbxEulerContinuity.ToCanonical(Quaternion.Identity,(FbxRotationOrder)99);throw new Exception("Invalid rotation order accepted.");}
        catch(InvalidDataException){Console.WriteLine("PASS six-order independent matrix controls, invalid enum rejected.");}
        try
        {
            using(var pin=ArchiveSourceSession.Acquire(source,(bytes,reason)=>budget.Reserve(bytes,reason)))
            {
                // Exact previous authored catalog/rig/clip identities. No cinematic corpus rebuild.
                await Model(229093,229094,819,688,"df57a83bf8e189b1785c965cb88921727d68cced115e75f82226f80da7d115a7",
                    correctedOnly?[(232209,28546,true)]:[(146112,21901,false),(232209,28546,true)]);
                if(!correctedOnly)await Model(177407,177508,1250,356,"0eb04814c823e6619133bb7669ee7686e737cf2d8cdd8bf267f6145c2280fefa",[(232207,28527,false)]);
            }
            if(budget.UsedBytes!=0)throw new InvalidDataException("Roundtrip ledger leaked.");
        }
        finally{Console.WriteLine($"DIRECTED ROUNDTRIP requested {requested:N0}; peak ledger {budget.PeakBytes:N0}; final {budget.UsedBytes:N0}; seconds {watch.Elapsed.TotalSeconds:F3}");}

        async Task Model(long catOrd,long modelOrd,uint catalogId,uint rigId,string directoryHash,(long Ord,uint Id,bool Write)[] clips)
        {
            ct.ThrowIfCancellationRequested();var cat=Id(catOrd);var model=Id(modelOrd);var cr=source.Records[(int)catOrd];var mr=source.Records[(int)modelOrd];
            if(cr.Type!=3||cr.Id!=catalogId||mr.Type!=29||cr.StoredSize is <36 or >36884||
                source.Records.Count(r=>r.Type==3&&r.Id==catalogId)!=1||source.Records.Count(r=>r.Type==29&&r.Id==mr.Id)!=1)
                throw new InvalidDataException("Foreign authored source identity.");
            var resolver=new ArchiveResourceResolver(source);var cb=await resolver.ReadAsync(cat,0,(int)cr.StoredSize,ct);
            var table=MovieCinematicBulkIndex.ParseOuterReferences(cb,out int catEnd);
            if(table.GetValueOrDefault((29u,mr.Id))!=1||table.Keys.Count(k=>k.Item1==29)!=1||catEnd+16!=cb.Length||!cb.AsSpan(catEnd,8).SequenceEqual("LOADCONT"u8))
                throw new InvalidDataException("Exact catalog link unavailable.");
            using var container=await NativeContainerLease.OpenMetadataAsync(source,model,budget,ct);
            if(Hash(container.Directory.RawDirectory)!=directoryHash)throw new InvalidDataException("Exact rig directory digest differs.");
            var frame=container.Directory.FindNative(2013,rigId).Single();
            await using var provider=new CatalogReferenceProvider(source,budget);
            using var refs=await provider.ReadAsync(cat,ct);
            var descriptor=new AssetDescriptor(frame.Identity,revision,"Characters","Exact authored model",null,AssetAvailability.Available,AssetCompleteness.Partial,AssetCapabilities.Preview,[],container.SourceExtents);
            var binding=new CharacterModelBindingReader().Read(container,descriptor,cat,refs.Result,new(),ct);
            if(binding.Diagnostic is not null)throw new InvalidDataException(binding.Diagnostic);
            var detail=binding.Lods.First(l=>l.Selection is not null&&l.Diagnostic is null);
            using var rigSession=await NativeSkeletonBindingSession.FromContainerAsync(container,binding,revision,ct);using var rig=rigSession.AcquireLease();
            await using var textureCatalog=new TextureCatalogSession(source,revision,referenceProvider:provider);
            using var pause=textureCatalog.PauseBackgroundDiscovery();await using var texture=new NativeTextureSession(textureCatalog);
            var loader=new NativeModelSession(texture,budget);
            using var snapshot=await loader.LoadSnapshotAsync(container,cat,[detail.Selection!],token:ct,maximumPreviewDimension:128,bindRig:rig);
            var mesh=snapshot.Meshes.Values.Single();
            foreach(var c in clips)
            {
                ct.ThrowIfCancellationRequested();var clipRow=source.Records[(int)c.Ord];if(clipRow.Type!=2033||clipRow.Id!=c.Id)throw new InvalidDataException("Exact clip type/ID differs.");
                using var session=await CompatibleArchiveClipSession.OpenAsync(source,binding,mesh,new(c.Ord,c.Id,TopLevelInline:true),budget,ct);
                if(session.Binding.SkeletonIdentity!=frame.Identity||session.Binding.ClipIdentity!=Id(c.Ord)||session.Selector.InlineSha256 is null)
                    throw new InvalidDataException("Exact clip/rig handoff mismatch.");
                if(c.Write&&session.Selector.InlineSha256!="509bb3fbbed179a9286ae9e8aca73b1d9bf6a87fe03ccabc0219bc3ee1089d6e")
                    throw new InvalidDataException("Prior exact Kara clip digest differs.");
                using var export=await session.CreateFbxInputsAsync(c.Write?"Kara exact cinematic clip 232209":"Exact legacy control",ct);
                var a=export.Animation;var alternatives=a.Tracks.Select((t,i)=>(t,i)).Where(p=>p.t.RotationOrder!=FbxRotationOrder.Xyz).ToArray();
                Console.WriteLine($"STRICT {catOrd}/{c.Ord} joints={a.Tracks.Count}; keys={a.Tracks.Sum(t=>t.Keys.Count)}; alternate orders: {string.Join(", ",alternatives.Select(p=>$"{p.i}={p.t.RotationOrder}"))}");
                if(c.Write)
                {
                    if(alternatives.Length is <1 or >4||!alternatives.Any(p=>p.i==19)||a.Tracks.Count!=435||a.Tracks.Sum(t=>t.Keys.Count)>2_000_000)
                        throw new InvalidDataException("Directed Kara full alternate path did not qualify as expected.");
                    independent(session.Binding,a,ct);
                    await a.ValidateSourceRevision(ct);
                    // One output only, after exact whole-skeleton independent verification.
                    var sk=export.Skeleton;int retainedNodes=sk.Joints.Count;long retainedVertices=session.Skin.Geometry.Value!.Primitives.Sum(p=>(long)p.Positions.Count);
                    var tracks=a.Tracks.Select((t,i)=>Describe(t,sk.Joints[i],i)).ToArray();
                    var sampleTimes=Enumerable.Range(0,9).Select(i=>a.DurationSeconds*i/8).Concat([3.94062516027,3.94114599039]).Order().ToArray();
                    var samples=sampleTimes.Select(t=>{
                        var poses=session.Binding.LocalPose((float)t);var owner=session.Binding.RootLocalAt((float)t);
                        return new{Time=t,Rotations=alternatives.Select(p=>{
                            var matrix=poses[p.i];if(session.Binding.Joints[p.i].ParentOrdinal is null)matrix*=owner;
                            if(!Matrix4x4.Decompose(matrix,out _,out var q,out _))throw new InvalidDataException("Sample source transform invalid.");
                            return new{Ordinal=p.i,Quaternion=new[]{q.X,q.Y,q.Z,q.W}};}).ToArray()};
                    }).ToArray();
                    Directory.CreateDirectory(output);
                    var file=Path.Combine(output,"kara-232209.fbx");
                    var selection=new NativeModelFbxExportSelection(mesh.Key,mesh.Identity,mesh.GroupIndex,detail.LodOrdinal,
                        new(mesh.Identity,mesh.Key,detail.LodOrdinal,mesh.GroupIndex));
                    var report=await new NativeModelFbxExportCoordinator().ExportAsync(snapshot,revision,selection,
                        (_,b,t)=>{t.ThrowIfCancellationRequested();return Task.FromResult(new NativeModelFbxMaterialInputs(b,[]));},
                        t=>{t.ThrowIfCancellationRequested();session.EnsureUnchanged();return Task.CompletedTask;},source.SourceRoot,file,
                        new(Overwrite:false,MediaPackaging:FbxMediaPackaging.Embedded,MaximumBinaryBytes:FileCap,MaximumMediaBytes:1),ct,
                        (_,_,_)=>Task.FromResult(session.Skin),(_,_,_)=>Task.FromResult(export));
                    var info=new FileInfo(file);if(info.Length<=0||info.Length>FileCap||(info.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Owned file bound.");
                    using var f=info.OpenRead();string sha=Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
                    if(sha!=report.OutputSha256)throw new InvalidDataException("Writer digest mismatch.");
                    var receipt=new{File=info.Name,Bytes=info.Length,Sha256=sha,Name=a.Name,Clip=Key(a.Identity),Revision=Revision(a.Revision),Target=Key(a.SkeletonIdentity),Duration=a.DurationSeconds,StopTick=Tick(a.DurationSeconds),
                        Tracks=tracks,Samples=samples,Nodes=retainedNodes,report.MeshCount,Vertices=retainedVertices};
                    using(var mf=new StreamWriter(new FileStream(file+".json",FileMode.CreateNew,FileAccess.Write,FileShare.None)))mf.WriteLine(JsonSerializer.Serialize(receipt));
                    Console.WriteLine($"WROTE actual FBX {info.Length} bytes {sha}");
                }
                else if(alternatives.Length!=0)throw new InvalidDataException("Previously qualified control did not remain XYZ.");
            }
        }
    }
    private static object Describe(FbxJointAnimationTrack track,FbxJointExportInput joint,int ordinal)
    {
        using var tickHash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var lanes=Enumerable.Range(0,9).Select(_=>IncrementalHash.CreateHash(HashAlgorithmName.SHA256)).ToArray();
        try
        {
            Vector3 prior=default;Span<byte> eight=stackalloc byte[8];Span<byte> four=stackalloc byte[4];
            for(int i=0;i<track.Keys.Count;i++)
            {
                var k=track.Keys[i];BinaryPrimitives.WriteInt64LittleEndian(eight,Tick(k.TimeSeconds));tickHash.AppendData(eight);
                var e=k.LocalTransform.Elements;var m=new Matrix4x4(e[0],e[1],e[2],e[3],e[4],e[5],e[6],e[7],e[8],e[9],e[10],e[11],e[12],e[13],e[14],e[15]);
                if(!Matrix4x4.Decompose(m,out var s,out var q,out var t))throw new InvalidDataException("Track sample decomposition.");
                var angles=FbxEulerContinuity.ToCanonical(Quaternion.Normalize(q),track.RotationOrder);
                if(i>0)angles=FbxEulerContinuity.NearestEquivalent(angles,prior,track.RotationOrder);prior=angles;
                float[] values=[t.X,t.Y,t.Z,angles.X,angles.Y,angles.Z,s.X,s.Y,s.Z];
                for(int j=0;j<9;j++){BinaryPrimitives.WriteSingleLittleEndian(four,values[j]);lanes[j].AppendData(four);}
            }
            return new{Ordinal=ordinal,Target=string.IsNullOrWhiteSpace(joint.Name)?$"Joint_{ordinal}":joint.Name!,ParentKey=joint.ParentKey,JointKey=joint.Key,
                Keys=track.Keys.Count,RotationOrder=(int)track.RotationOrder,TimeSha256=Convert.ToHexString(tickHash.GetHashAndReset()).ToLowerInvariant(),
                LaneSha256=lanes.Select(h=>Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant()).ToArray(),
                PoseLocal=joint.PoseLocal.Elements,BindWorld=joint.BindWorld.Elements};
        }
        finally{foreach(var h in lanes)h.Dispose();}
    }
    internal static double[] IndependentMatrix(double x,double y,double z,FbxRotationOrder order)
    {
        int[] axes=order switch{FbxRotationOrder.Xyz=>[0,1,2],FbxRotationOrder.Xzy=>[0,2,1],FbxRotationOrder.Yzx=>[1,2,0],FbxRotationOrder.Yxz=>[1,0,2],FbxRotationOrder.Zxy=>[2,0,1],FbxRotationOrder.Zyx=>[2,1,0],_=>throw new InvalidDataException("Order")};
        double[] a=[x,y,z];
        double[] R(int k){double c=Math.Cos(a[k]),s=Math.Sin(a[k]);return k switch{0=>[1,0,0,0,c,s,0,-s,c],1=>[c,0,-s,0,1,0,s,0,c],_=>[c,s,0,-s,c,0,0,0,1]};}
        double[] Mul(double[] u,double[] v){var r=new double[9];for(int i=0;i<3;i++)for(int j=0;j<3;j++)for(int k=0;k<3;k++)r[i*3+j]+=u[i*3+k]*v[k*3+j];return r;}
        return Mul(Mul(R(axes[0]),R(axes[1])),R(axes[2]));
    }
    static double[] QuaternionMatrix(Quaternion q)
    {double x=q.X,y=q.Y,z=q.Z,w=q.W,n=x*x+y*y+z*z+w*w;return [1-2*(y*y+z*z)/n,2*(x*y+z*w)/n,2*(x*z-y*w)/n,2*(x*y-z*w)/n,1-2*(x*x+z*z)/n,2*(y*z+x*w)/n,2*(x*z+y*w)/n,2*(y*z-x*w)/n,1-2*(x*x+y*y)/n];}
    static double RotationDistance(double[] a,double[] b)=>2*Math.Asin(Math.Clamp(Math.Sqrt(a.Zip(b).Sum(p=>(p.First-p.Second)*(p.First-p.Second))/8),0,1));
}
