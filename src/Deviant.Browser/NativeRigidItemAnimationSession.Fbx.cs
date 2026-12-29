using System.Numerics;
using Deviant.Assets;
using Deviant.Export.Models;
using Deviant.Formats.Scenes;

namespace Deviant.Browser;

public sealed partial class NativeRigidItemAnimationSession
{
    private sealed record SampledRigidFrame(double Time,SourceTransform[] Matrices,Vector3[] Translation,Vector3[] Scale,Quaternion[] Rotation,Vector3[] Euler);

    /// <summary>Retained strict sampled rigid tracks; owns their memory charge through export.</summary>
    public sealed class RigidFbxInputs : IDisposable
    {
        private List<IDisposable>? reservations;
        private FbxRigidAnimationExportInput? animation;
        internal RigidFbxInputs(FbxRigidAnimationExportInput animation,List<IDisposable> reservations)
        {this.animation=animation;this.reservations=reservations;}
        public FbxRigidAnimationExportInput Animation=>animation??throw new ObjectDisposedException(nameof(RigidFbxInputs));
        public void Dispose()
        {
            var leases=Interlocked.Exchange(ref reservations,null);if(leases is null)return;
            animation=null;for(int i=leases.Count-1;i>=0;i--)leases[i].Dispose();
        }
    }

    public async Task<FbxGeometryExportReport> ExportFbxAsync(string destination,FbxGeometryExportOptions? options=null,
        NativeAnimationFbxSamplingOptions? sampling=null,CancellationToken token=default)
    {
        using var prepared=await CreateFbxInputsAsync(sampling,token).ConfigureAwait(false);
        var decoded=new DecodeResult<GeometryAsset>(Geometry,Catalog,Revision,container.SourceExtents,[],[],[],new Dictionary<string,string>());
        var input=new FbxModelExportInput(decoded,new(Catalog,"rigid-item-source-hierarchy"),MemoryBudget.Reserve)
        {
            ValidateGeometrySourceRevision=ValidateSourceAsync,RigidAnimation=prepared.Animation,CoordinateMetadata=FbxCoordinateMetadataPolicy.PreserveSourceNumbers
        };
        token.ThrowIfCancellationRequested();
        return await new FbxGeometryExporter().ExportAsync(input,Path.GetDirectoryName(source.IndexPath)!,destination,
            options??new FbxGeometryExportOptions(),token).ConfigureAwait(false);
    }

    public async Task<RigidFbxInputs> CreateFbxInputsAsync(NativeAnimationFbxSamplingOptions? sampling=null,CancellationToken token=default)
    {
        ObjectDisposedException.ThrowIf(disposed,this);token.ThrowIfCancellationRequested();
        sampling??=new();
        if(sampling.MaximumKeys is <2 or >2_000_000||!double.IsFinite(sampling.MaximumSamplesPerSecond)||sampling.MaximumSamplesPerSecond is <30 or >1920||
            !Positive(sampling.MaximumTranslationError)||!Positive(sampling.MaximumScaleError)||!Positive(sampling.MaximumRotationErrorRadians))
            throw new ArgumentOutOfRangeException(nameof(sampling));
        await ValidateSourceAsync(token).ConfigureAwait(false);
        var tracked=nodes.Select((n,i)=>(n,i)).Where(p=>p.n.Track is not null).ToArray();
        if(tracked.Length==0)throw new InvalidDataException("No exact rigid animated nodes.");
        int maximumFrames=sampling.MaximumKeys/tracked.Length;var frames=new SortedDictionary<double,SampledRigidFrame>();
        var reservations=new List<IDisposable>();double duration=Duration;string lastMismatch="";int lastMismatchNode=-1;double lastMismatchFraction=0;
        try
        {
            var times=new SortedSet<double>{0,duration};
            for(int i=1;i<samples.Timing.Count;i++)
            {
                double t=i*(double)samples.Timing.Period;if(t<duration)times.Add(t);
                if(times.Count>maximumFrames)throw new InvalidDataException("RigidAnimationFbxKeyLimit");
            }
            SampledRigidFrame? prior=null;Vector3[]? priorEuler=null;
            // Match the same chronological continuity used by the FBX writer.
            // Subdivide using each already emitted endpoint, not independent
            // canonical branches which can fail later at accumulated turns.
            foreach(var t in times)
            {
                var frame=Retain(t);
                priorEuler=prior is null?frame.Euler.ToArray():Refine(prior,frame,priorEuler!,0);
                prior=frame;
            }
            var tracks=tracked.Select((p,i)=>new FbxNodeAnimationTrack(p.n.Key,Array.AsReadOnly(frames.Values
                .Select(frame=>new FbxJointAnimationKey(frame.Time,frame.Matrices[i])).ToArray()))).ToArray();
            var animation=new FbxRigidAnimationExportInput(Clip,Revision,ClipName,Catalog,Revision,duration,tracks,ValidateSourceAsync);
            await ValidateSourceAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return new RigidFbxInputs(animation,reservations);
        }
        catch{for(int i=reservations.Count-1;i>=0;i--)reservations[i].Dispose();throw;}
        SampledRigidFrame Retain(double t)
        {
            if(frames.TryGetValue(t,out var prior))return prior;
            if(frames.Count>=maximumFrames)throw new InvalidDataException("RigidAnimationFbxKeyLimit");
            var lease=MemoryBudget.Reserve(checked(tracked.Length*512L+256),"rigid animation FBX sample keys");
            try{var f=Sample(t);frames.Add(t,f);reservations.Add(lease);return f;}catch{lease.Dispose();throw;}
        }
        SampledRigidFrame Sample(double t)
        {
            var loc=LocalPose(t,token);var matrices=new SourceTransform[tracked.Length];
            var move=new Vector3[tracked.Length];var scale=new Vector3[tracked.Length];var rot=new Quaternion[tracked.Length];var euler=new Vector3[tracked.Length];
            for(int i=0;i<tracked.Length;i++)
            {
                var matrix=loc[tracked[i].i];matrices[i]=SceneTransformMath.ToSource(matrix);
                if(!Matrix4x4.Decompose(matrix,out scale[i],out rot[i],out move[i])||rot[i].LengthSquared()<1e-12f)
                    throw new InvalidDataException("RigidAnimationFbxTransformInvalid");
                rot[i]=Quaternion.Normalize(rot[i]);
                var rebuild=Matrix4x4.CreateScale(scale[i])*Matrix4x4.CreateFromQuaternion(rot[i])*Matrix4x4.CreateTranslation(move[i]);
                var values=matrices[i].Elements;var reconstructed=SceneTransformMath.ToSource(rebuild).Elements;
                if(values.Zip(reconstructed,(a,b)=>Math.Abs(a-b)>0.0001*Math.Max(1,Math.Max(Math.Abs(a),Math.Abs(b)))||!float.IsFinite(b)).Any(x=>x))
                    throw new InvalidDataException("RigidAnimationFbxTransformShear");
                euler[i]=FbxEulerContinuity.ToCanonicalXyz(rot[i]);
                if(FbxEulerContinuity.RotationError(FbxEulerContinuity.ToRotation(euler[i]),rot[i])>0.0002)
                    throw new InvalidDataException("RigidAnimationFbxEulerInvalid");
            }
            return new(t,matrices,move,scale,rot,euler);
        }
        bool SegmentMatches(SampledRigidFrame a,SampledRigidFrame b,Vector3[] startEuler,Vector3[] endEuler)
        {
            token.ThrowIfCancellationRequested();
            for(int step=1;step<16;step++)
            {
                double fraction=step/16d;
                var c=Sample(a.Time+(b.Time-a.Time)*fraction);
                for(int i=0;i<tracked.Length;i++)
                {
                    var rotation=FbxEulerContinuity.InterpolateRotation(startEuler[i],endEuler[i],fraction);
                    double re=FbxEulerContinuity.RotationError(rotation,c.Rotation[i]);
                    var translation=AnimationFbxLinearChannels.Measure(a.Translation[i],b.Translation[i],c.Translation[i],fraction);double te=translation.Exact;
                    var scale=AnimationFbxLinearChannels.Measure(a.Scale[i],b.Scale[i],c.Scale[i],fraction);double se=scale.Exact;
                    const double interpolationSafetyMargin=.95;
                    if(!double.IsFinite(re)||!double.IsFinite(te)||!double.IsFinite(se)||
                        re>sampling.MaximumRotationErrorRadians*interpolationSafetyMargin||
                        te>sampling.MaximumTranslationError*interpolationSafetyMargin||
                        se>sampling.MaximumScaleError*interpolationSafetyMargin||
                        !double.IsFinite(translation.Rounded)||!double.IsFinite(scale.Rounded)||
                        translation.Rounded>sampling.MaximumTranslationError||scale.Rounded>sampling.MaximumScaleError)
                    {
                        lastMismatchNode=i;lastMismatchFraction=fraction;
                        lastMismatch=FormattableString.Invariant($"node {tracked[i].n.Key}, seconds {a.Time:G9}..{b.Time:G9}, fraction {fraction:G3}, rotation {re:G9} rad, translation {te:G9}, scale {se:G9}, final-rounded T/S {translation.Rounded:G9}/{scale.Rounded:G9}; refinement guard 95% of tolerance");
                        return false;
                    }
                }
            }
            return true;
        }
        Vector3[] Refine(SampledRigidFrame a,SampledRigidFrame b,Vector3[] startEuler,int depth)
        {
            var endEuler=b.Euler.Select((v,i)=>FbxEulerContinuity.NearestEquivalent(v,startEuler[i])).ToArray();
            if(SegmentMatches(a,b,startEuler,endEuler))return endEuler;
            if(depth>=16||b.Time-a.Time<=1d/sampling.MaximumSamplesPerSecond)
            {
                if(AnimationFbxFailureDiagnostics.IsActive&&lastMismatchNode>=0)
                {
                    int n=lastMismatchNode;
                    AnimationFbxFailureDiagnostics.Report(Clip,Catalog,tracked[n].n.Key,tracked[n].i,a.Time,b.Time,lastMismatchFraction,
                        a.Matrices[n],b.Matrices[n],startEuler[n],endEuler[n],lastMismatch);
                }
                throw new InvalidDataException("RigidAnimationFbxInterpolationTolerance: "+lastMismatch);
            }
            var m=Retain((a.Time+b.Time)/2);
            var middleEuler=Refine(a,m,startEuler,depth+1);
            return Refine(m,b,middleEuler,depth+1);
        }
    }
    private static bool Positive(double value)=>double.IsFinite(value)&&value>0;
}
