using System.Numerics;
using System.Diagnostics;
using Deviant.Assets;
using Deviant.Export.Models;

namespace Deviant.Browser;

public sealed record NativeAnimationFbxSamplingOptions(int MaximumKeys = 2_000_000,
    double MaximumSamplesPerSecond = 1920, double MaximumRotationErrorRadians = 0.0001,
    double MaximumTranslationError = 0.00002, double MaximumScaleError = 0.00002);

/// <summary>Keeps sampled animation buffers charged to their owning session through export.</summary>
public sealed class NativeModelAnimationFbxInputs : IDisposable
{
    private List<IDisposable>? reservations;
    private FbxSkeletonExportInput? skeleton;
    private FbxAnimationExportInput? animation;
    private NativeModelAnimationFbxInputs(FbxSkeletonExportInput skeleton, FbxAnimationExportInput animation,
        List<IDisposable> reservations, AssetMemoryBudget budget)
    { this.skeleton = skeleton; this.animation = animation; this.reservations = reservations; MemoryBudget = budget; }
    public AssetMemoryBudget MemoryBudget { get; }
    public FbxSkeletonExportInput Skeleton => skeleton ?? throw new ObjectDisposedException(nameof(NativeModelAnimationFbxInputs));
    public FbxAnimationExportInput Animation => animation ?? throw new ObjectDisposedException(nameof(NativeModelAnimationFbxInputs));
    public void Dispose()
    {
        var leases = Interlocked.Exchange(ref reservations, null);
        if (leases is null) return;
        skeleton = null; animation = null;
        for (var i = leases.Count - 1; i >= 0; i--) leases[i].Dispose();
    }

    /// <summary>The mapping is the caller's qualified source-node ordinal to exported joint key join.
    /// Source owner motion is folded into every hierarchy root; bind geometry and bind matrices are retained.</summary>
    public static async Task<NativeModelAnimationFbxInputs> CreateAsync(NativeAnimationRigBinding binding,
        FbxSkeletonExportInput skeleton, IReadOnlyDictionary<int, string> jointKeysBySourceOrdinal,
        string clipName, AssetMemoryBudget budget, Func<CancellationToken, Task> validateClipSourceRevision,
        NativeAnimationFbxSamplingOptions? options = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(binding); ArgumentNullException.ThrowIfNull(skeleton);
        ArgumentNullException.ThrowIfNull(jointKeysBySourceOrdinal); ArgumentNullException.ThrowIfNull(budget);
        ArgumentNullException.ThrowIfNull(validateClipSourceRevision); ArgumentException.ThrowIfNullOrWhiteSpace(clipName);
        token.ThrowIfCancellationRequested(); options ??= new();
        if (options.MaximumKeys is < 2 or > 2_000_000 || !double.IsFinite(options.MaximumSamplesPerSecond) ||
            options.MaximumSamplesPerSecond is < 30 or > 1920 ||
            !Positive(options.MaximumRotationErrorRadians) || !Positive(options.MaximumTranslationError) || !Positive(options.MaximumScaleError))
            throw new ArgumentOutOfRangeException(nameof(options));
        if (binding.SkeletonIdentity != skeleton.Identity || binding.Revision != skeleton.Revision ||
            binding.ClipIdentity.IndexContentId != skeleton.Revision.IndexContentId ||
            binding.Joints.Count != skeleton.Joints.Count || jointKeysBySourceOrdinal.Count != binding.Joints.Count)
            throw new InvalidDataException("AnimationFbxSourceMismatch");
        using var mappingReservation = budget.Reserve(checked(binding.Joints.Count * 8192L + 8192), "FBX animation mapping and sampling scratch");
        var joints = skeleton.Joints.ToDictionary(joint => joint.Key, StringComparer.Ordinal);
        var keys = new string[binding.Joints.Count];
        var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in binding.Joints)
        {
            token.ThrowIfCancellationRequested();
            if ((uint)node.NodeOrdinal >= keys.Length || !jointKeysBySourceOrdinal.TryGetValue(node.NodeOrdinal, out var key) ||
                string.IsNullOrWhiteSpace(key) || !unique.Add(key) || !joints.TryGetValue(key, out var joint))
                throw new InvalidDataException("AnimationFbxJointMappingInvalid");
            if (node.ParentOrdinal is { } parent)
            {
                if (!jointKeysBySourceOrdinal.TryGetValue(parent, out var parentKey) || joint.ParentKey != parentKey)
                    throw new InvalidDataException("AnimationFbxHierarchyMismatch");
            }
            else if (joint.ParentKey is not null) throw new InvalidDataException("AnimationFbxHierarchyMismatch");
            keys[node.NodeOrdinal] = key;
        }
        var hierarchy = binding.Joints.ToDictionary(node => node.NodeOrdinal);
        foreach (var node in binding.Joints)
        {
            var seen = new HashSet<int>(); int? current = node.NodeOrdinal;
            while (current is { } ordinal)
            {
                token.ThrowIfCancellationRequested();
                if (!seen.Add(ordinal) || !hierarchy.TryGetValue(ordinal, out var ancestor))
                    throw new InvalidDataException("AnimationFbxHierarchyMismatch");
                current = ancestor.ParentOrdinal;
            }
        }
        var timing = binding.Timing;
        double duration = timing.Duration;
        if (!Positive(duration) || !float.IsFinite(timing.Period) || timing.Period <= 0 || timing.Count < 2)
            throw new InvalidDataException("AnimationFbxTimingInvalid");
        if (1d / timing.Period > options.MaximumSamplesPerSecond)
            throw new InvalidDataException("AnimationFbxSamplingRateLimit");
        int maximumFrames = options.MaximumKeys / keys.Length;
        if (maximumFrames < 2) throw new InvalidDataException("AnimationFbxKeyLimit");
        await skeleton.ValidateSourceRevision(token).ConfigureAwait(false);
        await validateClipSourceRevision(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var reservations = new List<IDisposable>();
        var frames = new SortedDictionary<double, SampledFrame>();
        string lastMismatch = "";int lastMismatchNode=-1;double lastMismatchFraction=0;bool lastMismatchRotationOnly=false;
        var orders=new FbxRotationOrder[keys.Length];
        const int MaximumAlternateNodes=4;
        int alternateNodes=0;Stopwatch? alternateClock=null;
        var alternateOrderCandidates=new[]{FbxRotationOrder.Xzy,FbxRotationOrder.Yzx,FbxRotationOrder.Yxz,FbxRotationOrder.Zxy,FbxRotationOrder.Zyx};
        try
        {
            // Keep the native/30Hz base timeline. Higher sampling ceiling permits refinement only where the same error limits require it.
            double step = Math.Min(timing.Period, 1d / 30);
            long regularCount = checked((long)Math.Ceiling(duration / step));
            if (regularCount + 1 > maximumFrames) throw new InvalidDataException("AnimationFbxKeyLimit");
            using var timelineReservation = budget.Reserve(checked(Math.Min(maximumFrames, regularCount + timing.Count + 1) * 128L), "FBX animation sampling timeline");
            var times = new SortedSet<double> { 0, duration };
            // Include native frame boundaries, so a segment never hides a source interpolation kink.
            for (int i = 1; i < timing.Count; i++) { token.ThrowIfCancellationRequested(); double t = i * (double)timing.Period; AddTime(t); }
            for (long i = 1; i < regularCount; i++) { token.ThrowIfCancellationRequested(); double t = i * step; AddTime(t); }
            if (times.Count > maximumFrames) throw new InvalidDataException("AnimationFbxKeyLimit");
            // First try the ordinary XYZ path unchanged. A terminal rotation-only
            // failure can qualify one fixed alternative order for that exact joint.
            // Retire the whole attempted timeline and repeat chronological validation;
            // preceding branch choices must agree with the emitted final channels.
            while(true)
            {
                SampledFrame? previous = null;
                Vector3[]? previousEuler = null;
                try
                {
                    foreach(var time in times)
                    {
                        var current=Retain(time);
                        previousEuler=previous is null
                            ? current.Values.Select((value,node)=>Euler(value,node)).ToArray()
                            : Refine(previous,current,previousEuler!,0);
                        previous=current;
                    }
                    break;
                }
                catch(RetryRotationOrder)
                {
                    for(int i=reservations.Count-1;i>=0;i--)reservations[i].Dispose();
                    reservations.Clear();frames.Clear();
                }
            }
            var tracks = new FbxJointAnimationTrack[keys.Length];
            for (int node = 0; node < keys.Length; node++)
            {
                token.ThrowIfCancellationRequested();
                tracks[node] = new(keys[node], Array.AsReadOnly(frames.Values.Select(frame =>
                    new FbxJointAnimationKey(frame.Time, frame.Transforms[node])).ToArray())){RotationOrder=orders[node]};
            }
            await skeleton.ValidateSourceRevision(token).ConfigureAwait(false);
            await validateClipSourceRevision(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var animation = new FbxAnimationExportInput(binding.ClipIdentity, binding.Revision, clipName,
                skeleton.Identity, skeleton.Revision, duration, Array.AsReadOnly(tracks), async cancellation =>
                {
                    await skeleton.ValidateSourceRevision(cancellation).ConfigureAwait(false);
                    await validateClipSourceRevision(cancellation).ConfigureAwait(false);
                });
            return new(skeleton, animation, reservations, budget);

            void AddTime(double time)
            {
                if (time >= duration || times.Contains(time)) return;
                if (times.Count >= maximumFrames) throw new InvalidDataException("AnimationFbxKeyLimit");
                times.Add(time);
            }

            SampledFrame Retain(double time)
            {
                if (frames.TryGetValue(time, out var existing)) return existing;
                if (frames.Count >= maximumFrames) throw new InvalidDataException("AnimationFbxKeyLimit");
                var lease = budget.Reserve(checked(keys.Length * 512L + 256), "FBX animation sampled keys");
                try { var frame = Sample(time); frames.Add(time, frame); reservations.Add(lease); return frame; }
                catch { lease.Dispose(); throw; }
            }
            SampledFrame Sample(double time)
            {
                token.ThrowIfCancellationRequested();
                var locals = binding.LocalPose((float)time); var owner = binding.RootLocalAt((float)time);
                var transforms = new SourceTransform[keys.Length]; var values = new LocalTrs[keys.Length];
                if (locals.Length != keys.Length) throw new InvalidDataException("AnimationFbxJointMappingInvalid");
                foreach (var node in binding.Joints)
                {
                    token.ThrowIfCancellationRequested();
                    var matrix = locals[node.NodeOrdinal];
                    if (node.ParentOrdinal is null) matrix *= owner;
                    values[node.NodeOrdinal] = Decompose(matrix);
                    transforms[node.NodeOrdinal] = new(Array.AsReadOnly(new[] { matrix.M11,matrix.M12,matrix.M13,matrix.M14,
                        matrix.M21,matrix.M22,matrix.M23,matrix.M24,matrix.M31,matrix.M32,matrix.M33,matrix.M34,
                        matrix.M41,matrix.M42,matrix.M43,matrix.M44 }), MatrixLayout.RowMajor, VectorMultiplicationSide.Row);
                }
                return new(time, transforms, values);
            }
            bool SegmentMatches(SampledFrame first, SampledFrame last, Vector3[] firstEuler, Vector3[] lastEuler)
            {
                token.ThrowIfCancellationRequested(); bool matches = true;
                for (int sampleIndex = 1; sampleIndex < 16; sampleIndex++)
                {
                    double fraction=sampleIndex/16d;
                    if(alternateNodes>0&&alternateClock!.Elapsed>=TimeSpan.FromSeconds(20))throw new InvalidDataException("AnimationFbxInterpolationTolerance: Alternate rotation-order work limit.");
                    var actual = Sample(first.Time + (last.Time - first.Time) * fraction);
                    for (int node = 0; node < keys.Length; node++)
                    {
                        var a = first.Values[node]; var b = last.Values[node]; var c = actual.Values[node];
                        var predicted = FbxEulerContinuity.InterpolateRotation(firstEuler[node],lastEuler[node],fraction,orders[node]);
                        double rotationError = FbxEulerContinuity.RotationError(predicted, c.Rotation);
                        var translation = AnimationFbxLinearChannels.Measure(a.Translation,b.Translation,c.Translation,fraction);
                        double translationError=translation.Exact;
                        var scale = AnimationFbxLinearChannels.Measure(a.Scale,b.Scale,c.Scale,fraction);double scaleError=scale.Exact;
                        // Leave a small conservative margin for extrema between the
                        // discrete probes. The public tolerance remains unchanged.
                        const double interpolationSafetyMargin = .95;
                        bool rotationFailed=!double.IsFinite(rotationError)||rotationError>options.MaximumRotationErrorRadians*interpolationSafetyMargin;
                        bool linearFailed=!double.IsFinite(translationError)||!double.IsFinite(scaleError)||
                            translationError>options.MaximumTranslationError*interpolationSafetyMargin||
                            scaleError>options.MaximumScaleError*interpolationSafetyMargin||
                            !double.IsFinite(translation.Rounded)||!double.IsFinite(scale.Rounded)||
                            translation.Rounded>options.MaximumTranslationError||scale.Rounded>options.MaximumScaleError;
                        if(rotationFailed||linearFailed)
                        {
                            lastMismatchNode=node;lastMismatchFraction=fraction;
                            lastMismatchRotationOnly=rotationFailed&&double.IsFinite(rotationError)&&!linearFailed;
                            lastMismatch = FormattableString.Invariant($"joint {keys[node]}, seconds {first.Time:G9}..{last.Time:G9}, fraction {fraction:G3}, rotation {rotationError:G9} rad, translation {translationError:G9}, scale {scaleError:G9}, final-rounded T/S {translation.Rounded:G9}/{scale.Rounded:G9}; refinement guard 95% of tolerance");
                            matches = false; break;
                        }
                    }
                    if (!matches) break;
                }
                return matches;
            }
            Vector3[] Refine(SampledFrame first, SampledFrame last, Vector3[] firstEuler, int depth)
            {
                var lastEuler = last.Values.Select((value,node) =>
                    FbxEulerContinuity.NearestEquivalent(Euler(value,node),firstEuler[node],orders[node])).ToArray();
                if (SegmentMatches(first,last,firstEuler,lastEuler)) return lastEuler;
                if (depth >= 16 || last.Time - first.Time <= 1d / options.MaximumSamplesPerSecond)
                {
                    if(lastMismatchRotationOnly&&lastMismatchNode>=0&&orders[lastMismatchNode]==FbxRotationOrder.Xyz&&alternateNodes<MaximumAlternateNodes)
                    {
                        int failed=lastMismatchNode;
                        alternateClock??=Stopwatch.StartNew();
                        foreach(var candidate in alternateOrderCandidates)
                        {
                            token.ThrowIfCancellationRequested();
                            if(alternateClock.Elapsed>=TimeSpan.FromSeconds(20))break;
                            if(QualifyAlternate(failed,candidate))
                            {
                                orders[failed]=candidate;alternateNodes++;
                                throw new RetryRotationOrder();
                            }
                        }
                    }
                    if(AnimationFbxFailureDiagnostics.IsActive&&lastMismatchNode>=0)
                    {
                        int n=lastMismatchNode;
                        AnimationFbxFailureDiagnostics.Report(binding.ClipIdentity,binding.SkeletonIdentity,keys[n],n,first.Time,last.Time,lastMismatchFraction,
                            first.Transforms[n],last.Transforms[n],firstEuler[n],lastEuler[n],lastMismatch);
                    }
                    throw new InvalidDataException("AnimationFbxInterpolationTolerance: " + lastMismatch);
                }
                var middle = Retain((first.Time + last.Time) / 2);
                var middleEuler = Refine(first, middle, firstEuler, depth + 1);
                return Refine(middle, last, middleEuler, depth + 1);
            }
            Vector3 Euler(LocalTrs value,int node)
            {
                if(orders[node]==FbxRotationOrder.Xyz)return value.Euler;
                var e=FbxEulerContinuity.ToCanonical(value.Rotation,orders[node]);
                if(FbxEulerContinuity.RotationError(FbxEulerContinuity.ToRotation(e,orders[node]),value.Rotation)>options.MaximumRotationErrorRadians)
                    throw new InvalidDataException("AnimationFbxEulerInvalid");
                return e;
            }

            bool QualifyAlternate(int node,FbxRotationOrder order)
            {
                // A candidate is only a bounded whole-joint preflight. The final
                // full-skeleton sampler rechecks every accepted interval after
                // the normal timeline is rebuilt with this fixed order.
                const double guard=.95;
                int retainedFrames=1;
                bool WithinTime()=>alternateClock!.Elapsed<TimeSpan.FromSeconds(20);
                LocalTrs JointAt(double time)
                {
                    token.ThrowIfCancellationRequested();
                    var matrix=binding.LocalPose((float)time)[node];
                    if(binding.Joints[node].ParentOrdinal is null)matrix*=binding.RootLocalAt((float)time);
                    return Decompose(matrix);
                }
                var first=JointAt(times.Min);
                var prior=(Time:times.Min,Value:first,Angles:FbxEulerContinuity.ToCanonical(first.Rotation,order));
                foreach(double t in times.Skip(1))
                {
                    var b=JointAt(t);
                    if(!RefineJoint(prior,t,b,0,out prior))return false;
                }
                return true;
                bool RefineJoint((double Time,LocalTrs Value,Vector3 Angles) a,double t,LocalTrs b,int depth,
                    out (double Time,LocalTrs Value,Vector3 Angles) result)
                {
                    token.ThrowIfCancellationRequested();result=default;
                    if(!WithinTime())return false;
                    var e=FbxEulerContinuity.NearestEquivalent(FbxEulerContinuity.ToCanonical(b.Rotation,order),a.Angles,order);
                    if(FbxEulerContinuity.RotationError(FbxEulerContinuity.ToRotation(e,order),b.Rotation)>options.MaximumRotationErrorRadians)return false;
                    bool matched=true;
                    for(int i=1;i<16;i++)
                    {
                        if(!WithinTime())return false;
                        double f=i/16d;var c=JointAt(a.Time+(t-a.Time)*f);
                        double re=FbxEulerContinuity.RotationError(FbxEulerContinuity.InterpolateRotation(a.Angles,e,f,order),c.Rotation);
                        var tr=AnimationFbxLinearChannels.Measure(a.Value.Translation,b.Translation,c.Translation,f);
                        var sc=AnimationFbxLinearChannels.Measure(a.Value.Scale,b.Scale,c.Scale,f);
                        if(!double.IsFinite(re)||!double.IsFinite(tr.Exact)||!double.IsFinite(sc.Exact)||!double.IsFinite(tr.Rounded)||!double.IsFinite(sc.Rounded)||
                            re>options.MaximumRotationErrorRadians*guard||tr.Exact>options.MaximumTranslationError*guard||sc.Exact>options.MaximumScaleError*guard||
                            tr.Rounded>options.MaximumTranslationError||sc.Rounded>options.MaximumScaleError)
                        {matched=false;break;}
                    }
                    if(matched)
                    {
                        if(++retainedFrames>maximumFrames)return false;
                        result=(t,b,e);return true;
                    }
                    if(depth>=16||t-a.Time<=1d/options.MaximumSamplesPerSecond)return false;
                    double mid=(a.Time+t)/2;
                    return RefineJoint(a,mid,JointAt(mid),depth+1,out var middle)&&RefineJoint(middle,t,b,depth+1,out result);
                }
            }
        }
        catch
        {
            for (var i = reservations.Count - 1; i >= 0; i--) reservations[i].Dispose();
            throw;
        }
    }
    private sealed class RetryRotationOrder:Exception {}
    private sealed record SampledFrame(double Time, SourceTransform[] Transforms, LocalTrs[] Values);
    private readonly record struct LocalTrs(Vector3 Translation, Vector3 Scale, Quaternion Rotation, Vector3 Euler);
    private static bool Positive(double value) => double.IsFinite(value) && value > 0;
    private static LocalTrs Decompose(Matrix4x4 matrix)
    {
        if (!Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var translation) ||
            !Finite(scale) || !Finite(translation) || !float.IsFinite(rotation.LengthSquared()) || rotation.LengthSquared() < 1e-12f)
            throw new InvalidDataException("AnimationFbxTransformInvalid");
        rotation = Quaternion.Normalize(rotation);
        var rebuilt = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
        var a = Elements(matrix); var b = Elements(rebuilt);
        for (int i = 0; i < 16; i++)
            if (!float.IsFinite(a[i]) || Math.Abs(a[i] - b[i]) > 0.0001 * Math.Max(1, Math.Max(Math.Abs(a[i]), Math.Abs(b[i]))))
                throw new InvalidDataException("AnimationFbxTransformShear");
        var euler = FbxEulerContinuity.ToCanonicalXyz(rotation);
        if (FbxEulerContinuity.RotationError(FbxEulerContinuity.ToRotation(euler), rotation) > 0.0002) throw new InvalidDataException("AnimationFbxEulerInvalid");
        return new(translation, scale, rotation, euler);
    }
    private static float[] Elements(Matrix4x4 m) => [m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44];
    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
