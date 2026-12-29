using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Export.Models;

internal static class StrictIntervalProbe
{
    private const long ReadMaximum=4L*1024*1024*1024;
    private sealed class ReadLimit:Exception {}
    private sealed class Gate
    {
        private long bytes;private bool denied;private readonly object sync=new();
        public long Bytes{get{lock(sync)return bytes;}}
        public bool Denied{get{lock(sync)return denied;}}
        public void Admit(string stage,long length){lock(sync){if(denied||length<0||length>ReadMaximum-bytes){denied=true;throw new ReadLimit();}bytes+=length;}}
    }
    private sealed record Case(long Catalog,long Container,long Clip,bool Rigid,string Name);
    private static readonly Case[] Cases=[
        new(202850,202851,140776,false,"X0050X_DEFAULTMID_RUN_MK_MANGEN_CYC"),
        new(221695,221796,44874,false,"X0011X_PARKOUR_WALK_MK_MARKUS_NEUTRALCYC01"),
        new(137990,137991,272532,false,"X0903C_ROOF_BRAD_ST_X09CBRADGUN_DEAD"),
        new(86155,86156,86169,true,"X0101M_PARK_CHILDPLAY_CT_X01MBALL_PLAYING"),
        new(128833,128834,262354,true,"X0802M_SHOPWINDOW_MOLOTOVNPC_CT_X08MLIGHTER_GIVE"),
        new(129544,129545,131216,true,"X0602M_DOCKS_TRUCK_KF_X06MCONTAINERC02_DROPCYC02"),
        new(237616,237617,262768,true,"X0802M_NPCWINDOWS_SMASH_CT_X08MMETALBAR02_MIDLE01"),
        new(237616,237617,262772,true,"X0802M_NPCWINDOWS_SMASH_CT_X08MMETALBAR02_MIDLE02_2")
    ];
    public static async Task RunAsync(string input)
    {
        if(AnimationFbxFailureDiagnostics.IsActive)throw new InvalidOperationException("Default observer active.");
        int callbacks=0;
        using(AnimationFbxFailureDiagnostics.Observe(_=>callbacks++))
        {
            if(!AnimationFbxFailureDiagnostics.IsActive)throw new InvalidOperationException("Observer not active.");
            using(AnimationFbxFailureDiagnostics.Observe(_=>throw new InvalidOperationException("Nested observer not retired.")))
                if(!AnimationFbxFailureDiagnostics.IsActive)throw new InvalidOperationException("Nested observer inactive.");
            if(!AnimationFbxFailureDiagnostics.IsActive)throw new InvalidOperationException("Outer observer not restored.");
        }
        if(AnimationFbxFailureDiagnostics.IsActive||callbacks!=0)throw new InvalidOperationException("Observer scope leaked.");
        Console.WriteLine("PASS inactive default and observer nested scope/disposal; actual failures test callback restoration.");
        var gate=new Gate();using var admission=AssetLoadDiagnostics.UseArchiveReadAdmission(gate.Admit);
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(8));var token=stop.Token;var watch=Stopwatch.StartNew();
        var path=ArchiveReader.ResolveIndex(input);
        using var idx=SourceIdentity.OpenPinned(path);using var dep=SourceIdentity.OpenPinned(Path.ChangeExtension(path,".dep"));
        long idxLength=RandomAccess.GetLength(idx),depLength=RandomAccess.GetLength(dep);
        if(idxLength<=0||depLength<=0||depLength>64L*1024*1024)throw new InvalidDataException("Initial archive bounds.");
        gate.Admit("IndexOpen",checked(2*idxLength));gate.Admit("DependencyUpperBound",128L*1024*1024);
        var source=await new ArchiveReader().OpenAsync(path,cancellationToken:token);
        var budget=new AssetMemoryBudget(2L*1024*1024*1024);
        int captured=0,attempted=0;string? halt=null;
        try
        {
            using var cinematic=await MovieCinematicBulkIndex.ReadAsync(source,budget,token:token);
            var plans=new Dictionary<Case,(AuthoredCinematicClipRequest? Skinned,CinematicActionReference? Action,CinematicStoredItemLink? Item)>();
            using(var registry=await CinematicRegistryRoleIndex.ReadAsync(source,cinematic,budget,token))
            using(var compat=await CinematicRigCompatibilityIndex.ReadAsync(source,cinematic,registry,budget,token))
            {
                foreach(var c in Cases)
                {
                    token.ThrowIfCancellationRequested();
                    var rows=cinematic.Rows.Where(a=>a.Clip?.Ordinal==c.Clip&&a.StoredActionName==c.Name).ToArray();
                    if(c.Rigid)
                    {
                        var choices=rows.SelectMany(a=>a.StoredItems.Where(i=>i.Model.Catalog.Ordinal==c.Catalog&&i.Model.Container?.Ordinal==c.Container&&
                            NativeRigidItemAnimationSession.CanAttempt(i)).Select(i=>(Action:a,Item:i))).ToArray();
                        if(choices.Length==0)throw new InvalidDataException("Exact fixed rigid case no longer qualifies.");
                        plans.Add(c,(null,choices[0].Action,choices[0].Item));
                    }
                    else
                    {
                        var a=rows.FirstOrDefault(a=>registry.ForAction(a)?.Model is {Catalog:{} cat,Container:{} container}&&cat.Ordinal==c.Catalog&&container.Ordinal==c.Container&&
                            AuthoredCinematicClipRequest.CanAttempt(registry.ForAction(a),compat.ForAction(a,registry)))
                            ??throw new InvalidDataException("Exact fixed rigged case no longer qualifies.");
                        plans.Add(c,(AuthoredCinematicClipRequest.Create(source,cinematic,registry,compat,a),null,null));
                    }
                }
            }
            Console.WriteLine($"PLAN exact eight cases; admitted index phase {gate.Bytes:N0}; ledger {budget.UsedBytes:N0}");
            foreach(var c in Cases)
            {
                if(gate.Denied||token.IsCancellationRequested){halt=gate.Denied?"Read cap":"Global deadline";break;}
                long before=gate.Bytes,ledger=budget.UsedBytes;var timer=Stopwatch.StartNew();attempted++;
                using var pair=CancellationTokenSource.CreateLinkedTokenSource(token);pair.CancelAfter(TimeSpan.FromSeconds(30));
                var ct=pair.Token;
                try
                {
                    await using var pin=ArchiveSourceSession.Acquire(source,(size,reason)=>budget.Reserve(size,reason));
                    var plan=plans[c];
                    if(c.Rigid)
                    {
                        using var item=await NativeRigidItemAnimationSession.OpenAsync(source,cinematic,plan.Action!,plan.Item!,budget,ct);
                        var receipt=await Capture(async()=>{using var inputs=await item.CreateFbxInputsAsync(token:ct);},ct);
                        if(receipt.Clip!=item.Clip||receipt.Owner!=item.Catalog||receipt.NodeOrdinal<0||receipt.NodeOrdinal>=item.NodeIdentities.Count)
                            throw new InvalidDataException("Foreign rigid failure receipt.");
                        Analyze(c,receipt,t=>item.LocalPose(t,ct)[receipt.NodeOrdinal],ct);
                    }
                    else
                    {
                        var request=plan.Skinned!;await request.RevalidateAsync(source,budget,ct);
                        using var container=await NativeContainerLease.OpenMetadataAsync(source,request.Evidence.Pair.Container,budget,ct);
                        await using var provider=new CatalogReferenceProvider(source,budget);
                        using var references=await provider.ReadAsync(request.Catalog,ct);
                        var descriptor=new AssetDescriptor(request.SourceRig,request.Revision,"Characters","Exact authored model",null,AssetAvailability.Available,
                            AssetCompleteness.Partial,AssetCapabilities.Preview,[],container.SourceExtents);
                        var binding=new CharacterModelBindingReader().Read(container,descriptor,request.Catalog,references.Result,new(),ct);
                        if(binding.Diagnostic is not null)throw new InvalidDataException(binding.Diagnostic);
                        var detail=binding.Lods.First(l=>l.Selection is not null&&l.Diagnostic is null);
                        using var rigSession=await NativeSkeletonBindingSession.FromContainerAsync(container,binding,request.Revision,ct);
                        using var rig=rigSession.AcquireLease();
                        await using var textureCatalog=new TextureCatalogSession(source,request.Revision,referenceProvider:provider);
                        using var pause=textureCatalog.PauseBackgroundDiscovery();await using var texture=new NativeTextureSession(textureCatalog);
                        var loader=new NativeModelSession(texture,budget);
                        using var snapshot=await loader.LoadSnapshotAsync(container,request.Catalog,[detail.Selection!],token:ct,maximumPreviewDimension:128,bindRig:rig);
                        using var session=await CompatibleArchiveClipSession.OpenAsync(source,binding,snapshot.Meshes.Values.Single(),request.Selector,budget,ct);
                        var receipt=await Capture(async()=>{using var inputs=await session.CreateFbxInputsAsync(request.ExportClipName,ct);},ct);
                        if(receipt.Clip!=request.Clip||receipt.Owner!=request.SourceRig||receipt.NodeOrdinal<0||receipt.NodeOrdinal>=session.Binding.Joints.Count)
                            throw new InvalidDataException("Foreign rig failure receipt.");
                        Analyze(c,receipt,t=>{
                            var m=session.Binding.LocalPose((float)t)[receipt.NodeOrdinal];
                            if(session.Binding.Joints[receipt.NodeOrdinal].ParentOrdinal is null)m*=session.Binding.RootLocalAt((float)t);
                            return m;
                        },ct);
                    }
                    captured++;
                }
                catch(ReadLimit){halt="Requested read cap";}
                catch(OperationCanceledException){Console.WriteLine($"INTERVAL NOT QUALIFIED {c.Catalog}/{c.Clip}: deadline");if(token.IsCancellationRequested)halt="Global deadline";}
                catch(ArchiveException e)when(e.Code=="SourceChanged"){halt="Source changed";Console.WriteLine(e.Message);}
                catch(Exception e)when(e is InvalidDataException or IOException or InvalidOperationException or OverflowException)
                {Console.WriteLine($"INTERVAL NOT QUALIFIED {c.Catalog}/{c.Clip}: {e.Message}");}
                finally
                {
                    Console.WriteLine($"CASE {c.Catalog}/{c.Clip}: requested {gate.Bytes-before:N0}; elapsed {timer.Elapsed.TotalSeconds:F3}s; ledger {budget.UsedBytes:N0}");
                    if(budget.UsedBytes!=ledger)halt="Pair ledger changed";
                    if(gate.Denied)halt="Requested read cap";
                    if(token.IsCancellationRequested)halt="Global deadline";
                }
                if(halt is not null)break;
            }
        }
        catch(ReadLimit){halt="Requested read cap";}
        catch(OperationCanceledException){halt="Global deadline";}
        finally
        {
            Console.WriteLine(JsonSerializer.Serialize(new{Planned=Cases.Length,Attempted=attempted,Captured=captured,RequestedBytes=gate.Bytes,
                PeakLedger=budget.PeakBytes,FinalLedger=budget.UsedBytes,Seconds=watch.Elapsed.TotalSeconds,Halt=halt,ObserverActive=AnimationFbxFailureDiagnostics.IsActive}));
        }
        if(gate.Bytes>ReadMaximum||budget.UsedBytes!=0||AnimationFbxFailureDiagnostics.IsActive)
            throw new InvalidOperationException("Probe read, memory or observer scope violation.");
    }
    private static async Task<AnimationFbxFailureReceipt> Capture(Func<Task> sample,CancellationToken token)
    {
        AnimationFbxFailureReceipt? evidence=null;int count=0;
        using(AnimationFbxFailureDiagnostics.Observe(r=>{evidence=r;count++;}))
        {
            // Verify the outer registration is restored after disposing a nested observer.
            using(AnimationFbxFailureDiagnostics.Observe(_=>throw new InvalidOperationException("Nested observer unexpectedly active."))){}
            try{await sample();throw new InvalidOperationException("Strict sampler unexpectedly accepted the prior refusal.");}
            catch(InvalidDataException e)when(e.Message.StartsWith("AnimationFbxInterpolationTolerance:",StringComparison.Ordinal)||
                e.Message.StartsWith("RigidAnimationFbxInterpolationTolerance:",StringComparison.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                if(count!=1||evidence is null||!e.Message.EndsWith(evidence.Diagnostic,StringComparison.Ordinal))
                    throw new InvalidOperationException("Exactly one terminal refusal receipt was required.");
            }
        }
        if(AnimationFbxFailureDiagnostics.IsActive)throw new InvalidOperationException("Observer not retired.");
        return evidence!;
    }
    private static void Analyze(Case c,AnimationFbxFailureReceipt r,Func<double,Matrix4x4> local,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();var first=Matrix(r.StartMatrix);var last=Matrix(r.EndMatrix);
        if(first!=local(r.StartSeconds)||last!=local(r.EndSeconds)||r.EndSeconds<=r.StartSeconds)
            throw new InvalidDataException("Retained source endpoint matrices don't reproduce exact source pose.");
        var a=Decompose(first);var b=Decompose(last);
        var canonicalEnd=FbxEulerContinuity.ToCanonicalXyz(b.Q);
        var endA=Unwrap(canonicalEnd,r.StartEuler);
        var endB=Unwrap(new(canonicalEnd.X+180f,180f-canonicalEnd.Y,canonicalEnd.Z+180f),r.StartEuler);
        var nearest=Vector3.DistanceSquared(r.StartEuler,endB)<Vector3.DistanceSquared(r.StartEuler,endA)?endB:endA;
        if(nearest!=r.EndEuler)throw new InvalidDataException("Observed end branch disagrees with existing chronological branch.");
        var other=nearest==endA?endB:endA;
        double maxOriginal=0,maxOther=0,maxFloatT=0,maxDoubleT=0,maxFloatS=0,maxDoubleS=0,minPitchDistance=90;
        double atOriginal=0,atOther=0,atFloatT=0,atDoubleT=0,atFloatS=0,atDoubleS=0;
        double failR=0,failFT=0,failDT=0,failFS=0,failDS=0;
        var pitchSamples=new List<double>(33);
        for(int i=0;i<=32;i++)
        {
            token.ThrowIfCancellationRequested();double f=i/32d;var pose=Decompose(local(r.StartSeconds+(r.EndSeconds-r.StartSeconds)*f));
            double pitch=FbxEulerContinuity.ToCanonicalXyz(pose.Q).Y;
            pitchSamples.Add(pitch);minPitchDistance=Math.Min(minPitchDistance,Math.Abs(90-Math.Abs(pitch)));
            double e=RotationError(r.StartEuler,r.EndEuler,f,pose.Q),alt=RotationError(r.StartEuler,other,f,pose.Q);
            double ft=Vector3.Distance(Vector3.Lerp(a.T,b.T,(float)f),pose.T),dt=DistanceDouble(a.T,b.T,pose.T,f);
            double fs=Vector3.Distance(Vector3.Lerp(a.S,b.S,(float)f),pose.S),ds=DistanceDouble(a.S,b.S,pose.S,f);
            Max(ref maxOriginal,ref atOriginal,e,f);Max(ref maxOther,ref atOther,alt,f);Max(ref maxFloatT,ref atFloatT,ft,f);
            Max(ref maxDoubleT,ref atDoubleT,dt,f);Max(ref maxFloatS,ref atFloatS,fs,f);Max(ref maxDoubleS,ref atDoubleS,ds,f);
            if(f==r.FailedFraction){failR=e;failFT=ft;failDT=dt;failFS=fs;failDS=ds;}
        }
        var limits=new NativeAnimationFbxSamplingOptions();const double margin=.95;
        bool publicOriginal=maxOriginal<=limits.MaximumRotationErrorRadians&&maxDoubleT<=limits.MaximumTranslationError&&maxDoubleS<=limits.MaximumScaleError;
        bool guardOriginal=maxOriginal<=limits.MaximumRotationErrorRadians*margin&&maxDoubleT<=limits.MaximumTranslationError*margin&&maxDoubleS<=limits.MaximumScaleError*margin;
        double altEndpoint=RotationError(other,other,1,b.Q);
        bool altGuard=maxOther<=limits.MaximumRotationErrorRadians*margin&&maxDoubleT<=limits.MaximumTranslationError*margin&&maxDoubleS<=limits.MaximumScaleError*margin;
        Console.WriteLine(JsonSerializer.Serialize(new{c.Catalog,c.Container,c.Clip,c.Rigid,c.Name,r.TargetKey,r.NodeOrdinal,r.StartSeconds,r.EndSeconds,r.FailedFraction,
            StartMatrix=r.StartMatrix.Elements,EndMatrix=r.EndMatrix.Elements,StartEuler=V(r.StartEuler),EndEuler=V(r.EndEuler),
            CanonicalStart=V(FbxEulerContinuity.ToCanonicalXyz(a.Q)),CanonicalEnd=V(canonicalEnd),AlternativeEnd=V(other),
            StartT=V(a.T),EndT=V(b.T),StartS=V(a.S),EndS=V(b.S),
            MinPitchDistanceDegrees=minPitchDistance,PitchSamples=pitchSamples,
            MaxRotation=maxOriginal,AtRotation=atOriginal,MaxAlternativeRotation=maxOther,AtAlternativeRotation=atOther,AlternativeEndpointError=altEndpoint,
            MaxFloatTranslation=maxFloatT,AtFloatTranslation=atFloatT,MaxDoubleTranslation=maxDoubleT,AtDoubleTranslation=atDoubleT,
            MaxFloatScale=maxFloatS,AtFloatScale=atFloatS,MaxDoubleScale=maxDoubleS,AtDoubleScale=atDoubleS,
            AtFailure=new{Rotation=failR,FloatTranslation=failFT,DoubleTranslation=failDT,FloatScale=failFS,DoubleScale=failDS},
            OriginalPublicAll33=publicOriginal,OriginalGuardAll33=guardOriginal,AlternativeGuardAll33=altGuard,r.Diagnostic}));
    }
    private static (Vector3 T,Vector3 S,Quaternion Q) Decompose(Matrix4x4 m)
    {
        if(!Matrix4x4.Decompose(m,out var s,out var q,out var t)||!float.IsFinite(q.LengthSquared())||q.LengthSquared()<1e-12f)
            throw new InvalidDataException("Exact interval TRS unavailable.");
        return(t,s,Quaternion.Normalize(q));
    }
    private static Matrix4x4 Matrix(SourceTransform t)
    {
        var e=t.Elements;if(e.Count!=16)throw new InvalidDataException("Matrix extent.");
        return new(e[0],e[1],e[2],e[3],e[4],e[5],e[6],e[7],e[8],e[9],e[10],e[11],e[12],e[13],e[14],e[15]);
    }
    private static float[] V(Vector3 v)=>[v.X,v.Y,v.Z];
    private static Vector3 Unwrap(Vector3 a,Vector3 prior)=>new(W(a.X,prior.X),W(a.Y,prior.Y),W(a.Z,prior.Z));
    private static float W(float a,float prior)=>(float)(a+360d*Math.Round((prior-(double)a)/360d));
    private static void Max(ref double value,ref double fraction,double next,double f)
    {if(!double.IsFinite(next))throw new InvalidDataException("Nonfinite independent interval error.");if(next>value){value=next;fraction=f;}}
    private static double DistanceDouble(Vector3 a,Vector3 b,Vector3 c,double f)
    {double x=a.X+(b.X-(double)a.X)*f-c.X,y=a.Y+(b.Y-(double)a.Y)*f-c.Y,z=a.Z+(b.Z-(double)a.Z)*f-c.Z;return Math.Sqrt(x*x+y*y+z*z);}
    private static double RotationError(Vector3 a,Vector3 b,double f,Quaternion q)
    {
        // Independent double XYZ row matrix reconstruction, never sampler interpolation.
        double x=(a.X+(b.X-(double)a.X)*f)*Math.PI/180,y=(a.Y+(b.Y-(double)a.Y)*f)*Math.PI/180,z=(a.Z+(b.Z-(double)a.Z)*f)*Math.PI/180;
        double sx=Math.Sin(x),cx=Math.Cos(x),sy=Math.Sin(y),cy=Math.Cos(y),sz=Math.Sin(z),cz=Math.Cos(z);
        double qx=q.X,qy=q.Y,qz=q.Z,qw=q.W,n=qx*qx+qy*qy+qz*qz+qw*qw;
        double[] stored=[cy*cz,cy*sz,-sy,sx*sy*cz-cx*sz,sx*sy*sz+cx*cz,sx*cy,cx*sy*cz+sx*sz,cx*sy*sz-sx*cz,cx*cy];
        double[] actual=[1-2*(qy*qy+qz*qz)/n,2*(qx*qy+qz*qw)/n,2*(qx*qz-qy*qw)/n,
            2*(qx*qy-qz*qw)/n,1-2*(qx*qx+qz*qz)/n,2*(qy*qz+qx*qw)/n,
            2*(qx*qz+qy*qw)/n,2*(qy*qz-qx*qw)/n,1-2*(qx*qx+qy*qy)/n];
        double sum=0;for(int i=0;i<9;i++){double d=stored[i]-actual[i];sum+=d*d;}
        return 2*Math.Asin(Math.Clamp(Math.Sqrt(sum/8),0,1));
    }
}
