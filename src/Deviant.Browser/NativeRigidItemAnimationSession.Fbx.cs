using System.Numerics;
using Deviant.Assets;
using Deviant.Export.Models;
using Deviant.Formats.Scenes;

namespace Deviant.Browser;

public sealed partial class NativeRigidItemAnimationSession
{
    private sealed record SampledRigidFrame(double Time,SourceTransform[] Matrices,Vector3[] Translation,Vector3[] Scale,Quaternion[] Rotation,Vector3[] Euler);

    public async Task<FbxGeometryExportReport> ExportFbxAsync(string destination,FbxGeometryExportOptions? options=null,
        NativeAnimationFbxSamplingOptions? sampling=null,CancellationToken token=default)
    {
        ObjectDisposedException.ThrowIf(disposed,this);token.ThrowIfCancellationRequested();
        sampling??=new();
        if(sampling.MaximumKeys is <2 or >2_000_000||!double.IsFinite(sampling.MaximumSamplesPerSecond)||sampling.MaximumSamplesPerSecond is <30 or >1920||
            !Positive(sampling.MaximumTranslationError)||!Positive(sampling.MaximumScaleError)||!Positive(sampling.MaximumRotationErrorRadians))
            throw new ArgumentOutOfRangeException(nameof(sampling));
        var tracked=nodes.Select((n,i)=>(n,i)).Where(p=>p.n.Track is not null).ToArray();
        if(tracked.Length==0)throw new InvalidDataException("No exact rigid animated nodes.");
        int maximumFrames=sampling.MaximumKeys/tracked.Length;var frames=new SortedDictionary<double,SampledRigidFrame>();
        var reservations=new List<IDisposable>();double duration=Duration;
        try
        {
            var times=new SortedSet<double>{0,duration};
            for(int i=1;i<samples.Timing.Count;i++)
            {
                double t=i*(double)samples.Timing.Period;if(t<duration)times.Add(t);
                if(times.Count>maximumFrames)throw new InvalidDataException("RigidAnimationFbxKeyLimit");
            }
            SampledRigidFrame? prior=null;
            foreach(var t in times)
            {
                var frame=Retain(t);if(prior is not null)Refine(prior,frame,0);prior=frame;
            }
            // Match the final sequential Euler branch choices used by the existing FBX writer.
            SampledRigidFrame? before=null;Vector3[]? priorEuler=null;
            foreach(var frame in frames.Values)
            {
                token.ThrowIfCancellationRequested();
                var e=frame.Euler.Select((v,i)=>priorEuler is null?v:FbxEulerContinuity.NearestEquivalent(v,priorEuler[i])).ToArray();
                if(before is not null&&!SegmentMatches(before,frame,priorEuler,e))throw new InvalidDataException("RigidAnimationFbxInterpolationTolerance");
                before=frame;priorEuler=e;
            }
            var tracks=tracked.Select((p,i)=>new FbxNodeAnimationTrack(p.n.Key,Array.AsReadOnly(frames.Values
                .Select(frame=>new FbxJointAnimationKey(frame.Time,frame.Matrices[i])).ToArray()))).ToArray();
            var animation=new FbxRigidAnimationExportInput(Clip,Revision,ClipName,Catalog,Revision,duration,tracks,ValidateSourceAsync);
            var decoded=new DecodeResult<GeometryAsset>(Geometry,Catalog,Revision,container.SourceExtents,[],[],[],new Dictionary<string,string>());
            var input=new FbxModelExportInput(decoded,new(Catalog,"rigid-item-source-hierarchy"),MemoryBudget.Reserve)
            {
                ValidateGeometrySourceRevision=ValidateSourceAsync,RigidAnimation=animation,CoordinateMetadata=FbxCoordinateMetadataPolicy.PreserveSourceNumbers
            };
            token.ThrowIfCancellationRequested();
            return await new FbxGeometryExporter().ExportAsync(input,Path.GetDirectoryName(source.IndexPath)!,destination,
                options??new FbxGeometryExportOptions(),token).ConfigureAwait(false);
        }
        finally{for(int i=reservations.Count-1;i>=0;i--)reservations[i].Dispose();}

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
        bool SegmentMatches(SampledRigidFrame a,SampledRigidFrame b,Vector3[]? startEuler=null,Vector3[]? endEuler=null)
        {
            token.ThrowIfCancellationRequested();
            foreach(double fraction in new[]{.25,.5,.75})
            {
                var c=Sample(a.Time+(b.Time-a.Time)*fraction);
                for(int i=0;i<tracked.Length;i++)
                {
                    var e=Vector3.Lerp(startEuler?[i]??a.Euler[i],endEuler?[i]??FbxEulerContinuity.NearestEquivalent(b.Euler[i],a.Euler[i]),(float)fraction);
                    if(FbxEulerContinuity.RotationError(FbxEulerContinuity.ToRotation(e),c.Rotation[i])>sampling.MaximumRotationErrorRadians||
                        Vector3.Distance(Vector3.Lerp(a.Translation[i],b.Translation[i],(float)fraction),c.Translation[i])>sampling.MaximumTranslationError||
                        Vector3.Distance(Vector3.Lerp(a.Scale[i],b.Scale[i],(float)fraction),c.Scale[i])>sampling.MaximumScaleError)return false;
                }
            }
            return true;
        }
        void Refine(SampledRigidFrame a,SampledRigidFrame b,int depth)
        {
            if(SegmentMatches(a,b))return;
            if(depth>=16||b.Time-a.Time<=1d/sampling.MaximumSamplesPerSecond)
                throw new InvalidDataException("RigidAnimationFbxInterpolationTolerance");
            var m=Retain((a.Time+b.Time)/2);Refine(a,m,depth+1);Refine(m,b,depth+1);
        }
    }
    private static bool Positive(double value)=>double.IsFinite(value)&&value>0;
}
