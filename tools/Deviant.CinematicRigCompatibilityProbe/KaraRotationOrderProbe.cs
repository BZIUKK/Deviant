using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Formats.Models;
using Deviant.Formats.Scenes;
using Deviant.Export.Models;

// Diagnostic only: one exact authored rig and inline clip; no geometry, no FBX writing.
internal static class KaraRotationOrderProbe
{
    const long ReadLimit=64L*1024*1024;
    const double RotationLimit=.0001,TranslationLimit=.00002,ScaleLimit=.00002,Guard=.95,Rate=1920;
    const int MaximumKeys=2_000_000,Joint=19;
    static readonly string[] Orders=["XYZ","XZY","YZX","YXZ","ZXY","ZYX"];
    sealed record Local(Quaternion Q,Vector3 T,Vector3 S,double[,] R);
    sealed record Key(double Time,Local Value,Vector3 OrderedAngles);
    static string Hash(ReadOnlySpan<byte> b)=>Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
    public static async Task RunAsync(string input)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(3));var ct=deadline.Token;
        var watch=Stopwatch.StartNew();long bytes=0;
        void Admit(string stage,long n){ct.ThrowIfCancellationRequested();if(n<0||n>ReadLimit-bytes)throw new InvalidDataException("Rotation-order directed archive read cap.");bytes+=n;}
        using var admission=AssetLoadDiagnostics.UseArchiveReadAdmission(Admit);
        var path=ArchiveReader.ResolveIndex(input);Admit("IndexOpen",checked(2*new FileInfo(path).Length));
        var source=await new ArchiveReader().OpenAsync(path,cancellationToken:ct);
        if(source.IndexContentId!="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4")throw new InvalidDataException("Foreign pinned index.");
        var rev=new SourceRevision(source.IndexContentId,source.PhysicalSourceStamp);
        ResourceIdentity Id(long n)=>new(source.IndexContentId,n);
        var budget=new AssetMemoryBudget(512L*1024*1024);
        var cat=source.Records[229093];var containerRow=source.Records[229094];var clipRow=source.Records[232209];
        if(cat.Type!=3||cat.Id!=819||containerRow.Type!=29||clipRow.Type!=2033||clipRow.Id!=28546||
            cat.StoredSize is <36 or >36884||source.Records.Count(r=>r.Type==3&&r.Id==cat.Id)!=1||
            source.Records.Count(r=>r.Type==29&&r.Id==containerRow.Id)!=1)
            throw new InvalidDataException("Exact authored variant not found.");
        var resolver=new ArchiveResourceResolver(source);
        var catBytes=await resolver.ReadAsync(Id(229093),0,(int)cat.StoredSize,ct);
        var refs=Deviant.Browser.MovieCinematicBulkIndex.ParseOuterReferences(catBytes,out int end);
        if(refs.GetValueOrDefault((29u,containerRow.Id))!=1||refs.Keys.Count(k=>k.Item1==29)!=1||
            end!=catBytes.Length-16||!catBytes.AsSpan(end,8).SequenceEqual("LOADCONT"u8))
            throw new InvalidDataException("Exact authored catalog/container link unavailable.");
        using(var lease=await NativeContainerLease.OpenMetadataAsync(source,Id(229094),budget,ct))
        using(var inline=await NativeInlineAnimationClipSession.OpenAsync(source,Id(232209),28546,budget,token:ct))
        using(var rigScratch=budget.Reserve(64L*1024*1024,"directed skeleton node-array diagnosis"))
        using(var sampleScratch=budget.Reserve(32L*1024*1024,"bounded joint-only diagnostic sampling"))
        {
            if(!lease.IsMetadataOnly||Hash(lease.Directory.RawDirectory)!="df57a83bf8e189b1785c965cb88921727d68cced115e75f82226f80da7d115a7")throw new InvalidDataException("Exact rig directory digest differs.");
            var skeleton=lease.Directory.FindNative(2013,688).Single();
            var nodeArray=lease.Directory.FindNative(2138,688).Single();
            if(!new SceneEntityReader().TryRead(skeleton,out var entity,out var error,ct)||entity is null)throw new InvalidDataException(error);
            if(!new NativeSkeletonReader().TryRead(skeleton,entity,out var sk,out error,ct)||sk is null)throw new InvalidDataException(error);
            var prefix=new NativeNodeArrayReader().Read(nodeArray,rev,lease.SourceExtents,token:ct);
            var body=new NativeNodeArrayBodyReader().Read(prefix,token:ct).Value??throw new InvalidDataException("Native node-array body unavailable.");
            if(!new NativeSkeletonNodeArrayBindingReader().TryRead(sk,rev,body,out var rig,out error,ct)||rig is null||rig.Entries.Count!=435)throw new InvalidDataException(error??"Exact skeleton key count differs.");
            // Same source reference globals as CompatibleArchiveClipSession; no mesh load.
            var globals=new Matrix4x4[body.Nodes.Count];var locals=new Matrix4x4[globals.Length];var state=new byte[globals.Length];
            for(int i=0;i<locals.Length;i++){var n=body.Nodes[i];locals[i]=Matrix4x4.CreateScale(n.Components.BasisScale())*Matrix4x4.CreateFromQuaternion(n.Components.QuaternionXyzw())*Matrix4x4.CreateTranslation(n.Components.Translation());}
            Matrix4x4 Global(int i){ct.ThrowIfCancellationRequested();if(state[i]==2)return globals[i];if(state[i]==1)throw new InvalidDataException("Reference cycle.");state[i]=1;uint p=body.Nodes[i].StoredParent;globals[i]=locals[i]*(p==uint.MaxValue?Matrix4x4.Identity:Global(checked((int)p)));state[i]=2;return globals[i];}
            for(int i=0;i<globals.Length;i++)Global(i);
            var reference=NativeAnimationReferencePose.Create(body,globals,token:ct);
            var binding=new NativeAnimationRigBinding(rig,inline.Samples,inline.Identity,inline.Revision,reference);
            int maximumFrames=MaximumKeys/binding.Joints.Count;
            var timing=binding.Timing;double duration=timing.Duration,step=Math.Min(timing.Period,1d/30);
            var times=new SortedSet<double>{0,duration};for(int i=1;i<timing.Count;i++)if(i*(double)timing.Period<duration)times.Add(i*(double)timing.Period);
            for(long i=1;i<Math.Ceiling(duration/step);i++)if(i*step<duration)times.Add(i*step);
            var cache=new Dictionary<int,Local>();const int MaxCached=100_000;
            Local Sample(double t)
            {
                ct.ThrowIfCancellationRequested();float sourceTime=(float)t;int bits=BitConverter.SingleToInt32Bits(sourceTime);
                if(cache.TryGetValue(bits,out var prev))return prev;
                if(cache.Count>=MaxCached)throw new InvalidDataException("Joint-only sample cache bound.");
                var m=binding.LocalPose(sourceTime)[Joint];
                if(binding.Joints[Joint].ParentOrdinal is null)m*=binding.RootLocalAt(sourceTime);
                if(!Matrix4x4.Decompose(m,out var scale,out var q,out var translation))throw new InvalidDataException("Native local decomposition failed.");
                q=Quaternion.Normalize(q);if(!float.IsFinite(q.LengthSquared())||!float.IsFinite(translation.LengthSquared())||!float.IsFinite(scale.LengthSquared()))throw new InvalidDataException("Nonfinite source joint.");
                var r=QuaternionMatrix(q);var v=new Local(q,translation,scale,r);cache.Add(bits,v);return v;
            }
            Console.WriteLine($"SOURCE {skeleton.Identity.Key}, joint {Joint} key {binding.Joints[Joint].Key:X8}; {inline.Extent.PayloadSha256}; {duration:G17}s, {timing.Count} frames, {times.Count} base times, {maximumFrames} joint-wide frame limit; admitted {bytes}");
            // Prove each transform inverse and both branch families using independent direct ordered axis matrices.
            var synthetic=new[]{new Vector3(20,30,40),new Vector3(-177,-89.98f,157),new Vector3(100,90,40),new Vector3(220,-45,178)};
            foreach(string order in Orders)foreach(var e in synthetic)
            {
                var matrix=Direct(e,order);var canonical=Canonical(matrix,order);
                if(Error(Direct(canonical,order),matrix)>1e-5||Error(Direct(Alternate(canonical),order),matrix)>1e-5)throw new InvalidDataException("Six-order inverse or equivalent branch failed.");
            }
            Console.WriteLine("PASS six orders synthetic inverse and equivalent branch (including exact pitch 90).");
            const double exactA=3.94062516,exactB=3.94114599;
            foreach(string order in Orders)
            {
                var emitted=new List<Key>();int refined=0;double max=0;string? failure=null;
                var first=Sample(times.Min);emitted.Add(new(times.Min,first,Canonical(first.R,order)));
                void Append(Key k){if(emitted.Count>=maximumFrames)throw new InvalidDataException("Original frame/key cap.");emitted.Add(k);}
                bool Matches(Key a,Key b,int denominator,double limit,bool record,out string why)
                {
                    why="";for(int k=1;k<denominator;k++)
                    {
                        double f=(double)k/denominator;var actual=Sample(a.Time+(b.Time-a.Time)*f);
                        double re=Error(DirectLerp(a.OrderedAngles,b.OrderedAngles,f,order),actual.R);
                        var tr=AnimationFbxLinearChannels.Measure(a.Value.T,b.Value.T,actual.T,f);var sc=AnimationFbxLinearChannels.Measure(a.Value.S,b.Value.S,actual.S,f);
                        if(record)max=Math.Max(max,re);
                        if(!double.IsFinite(re)||!double.IsFinite(tr.Exact)||!double.IsFinite(sc.Exact)||!double.IsFinite(tr.Rounded)||!double.IsFinite(sc.Rounded)||
                            re>RotationLimit*limit||tr.Exact>TranslationLimit*limit||sc.Exact>ScaleLimit*limit||tr.Rounded>TranslationLimit||sc.Rounded>ScaleLimit)
                        {why=FormattableString.Invariant($"{a.Time:G12}..{b.Time:G12} f={f:G6} rotation={re:G12}, T={tr.Exact:G12}, S={sc.Exact:G12}, rounded={tr.Rounded:G12}/{sc.Rounded:G12}");return false;}
                    }return true;
                }
                Key Refine(Key a,double t,int depth)
                {
                    ct.ThrowIfCancellationRequested();var value=Sample(t);var b=new Key(t,value,Nearest(Canonical(value.R,order),a.OrderedAngles));
                    if(Matches(a,b,16,Guard,false,out string why)){Append(b);return b;}
                    if(depth>=16||t-a.Time<=1d/Rate)throw new InvalidDataException("Terminal guard: "+why);
                    refined++;var middle=Refine(a,(a.Time+t)/2,depth+1);return Refine(middle,t,depth+1);
                }
                try
                {
                    foreach(double t in times.Skip(1))Refine(emitted[^1],t,0);
                    // Independently validate the actual stored float endpoint channel curve; include endpoints and interleaved 1/32 times.
                    foreach(var key in emitted)
                        if(Error(Direct(key.OrderedAngles,order),key.Value.R)>RotationLimit)throw new InvalidDataException("Endpoint orientation exceeds public tolerance.");
                    for(int i=1;i<emitted.Count;i++)
                        if(!Matches(emitted[i-1],emitted[i],32,1,true,out string why))throw new InvalidDataException("Independent 1/32 public limit: "+why);
                }
                catch(InvalidDataException e)when(!e.Message.Contains("cache bound")&&!e.Message.Contains("archive read cap")){failure=e.Message;}
                var aa=Canonical(Sample(exactA).R,order);var bb=Nearest(Canonical(Sample(exactB).R,order),aa);
                double directed=0,other=0;var alt=Unwrap(Alternate(Canonical(Sample(exactB).R,order)),aa);
                for(int i=0;i<=32;i++){double f=i/32d;var truth=Sample(exactA+(exactB-exactA)*f).R;directed=Math.Max(directed,Error(DirectLerp(aa,bb,f,order),truth));other=Math.Max(other,Error(DirectLerp(aa,alt,f,order),truth));}
                Console.WriteLine($"{order}: {(failure is null?"QUALIFIED JOINT ONLY":"REFUSED")} keys={emitted.Count}, refinements={refined}, independent max={max:G12}, exact prior interval nearest={directed:G12}, alternate={other:G12}; {failure}");
            }
            inline.EnsureUnchanged();lease.EnsureUnchanged();Console.WriteLine($"Cached source times {cache.Count}, admitted bytes {bytes}, peak ledger {budget.PeakBytes}, seconds {watch.Elapsed.TotalSeconds:F3}");
        }
        if(budget.UsedBytes!=0)throw new InvalidDataException("Diagnostic ledger leaked.");
        Console.WriteLine("No geometry, file export or production changes; ledger zero.");
    }
    // Angles are in order-sequence coordinates. For odd permutations the
    // third virtual axis is reversed to keep a right-handed orthonormal basis.
    static int[] Axes(string order)=>order.Select(c=>c-'X').ToArray();
    static int Parity(int[] a)=>((a[0]>a[1]?1:0)+(a[0]>a[2]?1:0)+(a[1]>a[2]?1:0))%2==0?1:-1;
    static Vector3 Canonical(double[,] old,string order)
    {
        var a=Axes(order);int sign=Parity(a);
        var r=new double[3,3];for(int i=0;i<3;i++)for(int j=0;j<3;j++)r[i,j]=old[a[i],a[j]]*(i==2?sign:1)*(j==2?sign:1);
        double horizontal=Math.Sqrt(r[0,0]*r[0,0]+r[0,1]*r[0,1]);
        double pitch=Math.Atan2(-r[0,2],horizontal),roll=horizontal>1e-12?Math.Atan2(r[1,2],r[2,2]):0,yaw=horizontal>1e-12?Math.Atan2(r[0,1],r[0,0]):Math.Atan2(-r[1,0],r[1,1]);
        return new((float)(roll*180/Math.PI),(float)(pitch*180/Math.PI),(float)(yaw*180/Math.PI));
    }
    static Vector3 Alternate(Vector3 e)=>new(e.X+180,180-e.Y,e.Z+180);
    static Vector3 Unwrap(Vector3 e,Vector3 p)=>new(Unwrap(e.X,p.X),Unwrap(e.Y,p.Y),Unwrap(e.Z,p.Z));
    static float Unwrap(float e,float p)=>(float)(e+360d*Math.Round((p-(double)e)/360d));
    static Vector3 Nearest(Vector3 e,Vector3 p){var a=Unwrap(e,p);var b=Unwrap(Alternate(e),p);return Vector3.DistanceSquared(p,b)<Vector3.DistanceSquared(p,a)?b:a;}
    static double[,] Direct(Vector3 angles,string order)=>DirectAngles(angles.X,angles.Y,angles.Z,order);
    static double[,] DirectLerp(Vector3 a,Vector3 b,double f,string order)=>DirectAngles(a.X+(b.X-(double)a.X)*f,a.Y+(b.Y-(double)a.Y)*f,a.Z+(b.Z-(double)a.Z)*f,order);
    // Independent direct rotation multiplication in the original XYZ basis,
    // not inverse conjugation of the canonical conversion above.
    static double[,] DirectAngles(double x,double y,double z,string order)
    {var a=Axes(order);return Multiply(Multiply(Rotation(a[0],x),Rotation(a[1],y)),Rotation(a[2],Parity(a)*z));}
    static double[,] Rotation(int axis,double degrees)
    {
        double r=degrees*Math.PI/180,c=Math.Cos(r),s=Math.Sin(r);
        return axis switch{0=>new double[,]{{1,0,0},{0,c,s},{0,-s,c}},1=>new double[,]{{c,0,-s},{0,1,0},{s,0,c}},2=>new double[,]{{c,s,0},{-s,c,0},{0,0,1}},_=>throw new InvalidDataException("Axis")};
    }
    static double[,] Multiply(double[,] a,double[,] b){var r=new double[3,3];for(int i=0;i<3;i++)for(int j=0;j<3;j++)for(int k=0;k<3;k++)r[i,j]+=a[i,k]*b[k,j];return r;}
    static double[,] QuaternionMatrix(Quaternion q)
    {
        double x=q.X,y=q.Y,z=q.Z,w=q.W,n=x*x+y*y+z*z+w*w;
        return new double[,]{{1-2*(y*y+z*z)/n,2*(x*y+z*w)/n,2*(x*z-y*w)/n},{2*(x*y-z*w)/n,1-2*(x*x+z*z)/n,2*(y*z+x*w)/n},{2*(x*z+y*w)/n,2*(y*z-x*w)/n,1-2*(x*x+y*y)/n}};
    }
    // Frobenius geodesic angle for two proper rotations; stable near zero.
    static double Error(double[,] a,double[,] b){double d=0;for(int i=0;i<3;i++)for(int j=0;j<3;j++){double v=a[i,j]-b[i,j];d+=v*v;}return 2*Math.Asin(Math.Clamp(Math.Sqrt(d/8),0,1));}
}
