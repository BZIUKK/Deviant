using System.Buffers.Binary;
using Deviant.Assets;
using Deviant.Formats.Models;
using Deviant.Formats.Scenes;

namespace Deviant.Browser;

/// <summary>Independent native secondary scalar state. The numeric values are not interpreted
/// as morphs, skeletal transforms, materials, or render instructions.</summary>
public static class NativeSecondaryAnimationProjection
{
    public sealed record TargetRow(uint Key,ushort ScalarOrdinal,ushort RawMirrorOrdinal,uint PrimarySelector,
        float StoredDefault,uint RawDescriptorWord0,uint RawDescriptorWord2,uint RawDescriptorWord3);
    public sealed record BoundTargetTable(ResourceIdentity SkeletonIdentity,ResourceIdentity NodeArrayIdentity,
        SourceRevision Revision,int PrimaryCount,int StoredScalarCount,IReadOnlyList<TargetRow> Rows);
    public enum TrackStatus { Eligible, Absent, MaskExcluded }
    public sealed record TrackOutcome(int SourceTrack,uint Key,ushort? ScalarOrdinal,uint? PrimarySelector,TrackStatus Status);
    public sealed record Projection(ResourceIdentity ClipIdentity,string ClipSha256,ResourceIdentity SkeletonIdentity,
        ResourceIdentity NodeArrayIdentity,SourceRevision Revision,int StoredScalarCount,IReadOnlyList<TrackOutcome> Tracks);
    /// <summary>Read exact already-retained NODEAR secondary defaults, descriptor and key table.
    /// The nonmirrored scalar target ordinal is zero-based; its descriptor's +4 u32 gives the primary mask selector.</summary>
    public static BoundTargetTable? AuditBoundTarget(NativeSkeletonNodeArrayBindingDocument rig,NativeNodeArrayBodyDocument body,
        SourceRevision current,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(rig is null||body is null||current is null||rig.Revision!=current||body.Revision!=current||
            rig.NodeArrayIdentity!=body.Identity||rig.NodeArrayExtent!=body.Extent||body.BodyVersion!=14||
            rig.Entries.Count is <1 or >8192||body.Nodes.Count!=rig.Entries.Count||body.Descriptors.Count!=rig.Entries.Count)return null;
        for(int i=0;i<rig.Entries.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            if(rig.Entries[i].Ordinal!=i||rig.Entries[i].Node!=body.Nodes[i]||rig.Entries[i].Descriptor!=body.Descriptors[i])return null;
        }
        var defaults=Find("SecondaryWords",4);var descriptors=Find("SecondaryFourWordRecords",16);var keys=Find("SecondaryKeyIndexRecords",8);
        if(defaults is null||descriptors is null||keys is null||defaults.Count!=descriptors.Count||defaults.Count!=keys.Count||
            defaults.Count is <0 or >8192||defaults.Extent.Offset+defaults.Extent.Length!=descriptors.Extent.Offset||
            descriptors.Extent.Offset+descriptors.Extent.Length!=keys.Extent.Offset)return null;
        int count=defaults.Count;var rows=new TargetRow[count];
        for(int i=0;i<count;i++)
        {
            token.ThrowIfCancellationRequested();var key=keys.RawBytes.Span.Slice(i*8,8);
            ushort ordinal=BinaryPrimitives.ReadUInt16LittleEndian(key[4..]);
            if(ordinal>=count)return null;
            var descriptor=descriptors.RawBytes.Span.Slice(ordinal*16,16);
            uint owner=BinaryPrimitives.ReadUInt32LittleEndian(descriptor[4..]);
            float value=BinaryPrimitives.ReadSingleLittleEndian(defaults.RawBytes.Span[(ordinal*4)..]);
            rows[i]=new(BinaryPrimitives.ReadUInt32LittleEndian(key),ordinal,BinaryPrimitives.ReadUInt16LittleEndian(key[6..]),owner,value,
                BinaryPrimitives.ReadUInt32LittleEndian(descriptor),BinaryPrimitives.ReadUInt32LittleEndian(descriptor[8..]),BinaryPrimitives.ReadUInt32LittleEndian(descriptor[12..]));
        }
        if(!ValidRows(rig.Entries.Count,count,rows,token))return null;
        return new(rig.SkeletonIdentity,rig.NodeArrayIdentity,current,rig.Entries.Count,count,Array.AsReadOnly(rows));

        NodeArrayRawSection? Find(string name,int stride)
        {
            var found=body.RemainingTables.Where(t=>t.Name==name).Take(2).ToArray();
            if(found.Length!=1)return null;var section=found[0];var extent=section.Extent;
            if(section.StoredStride!=stride||section.Count is <0 or >8192||section.RawBytes.Length!=(long)section.Count*stride||
                extent.Length!=section.RawBytes.Length||extent.Container!=body.Extent.Container||
                body.Extent.Offset<0||body.Extent.Length<0||body.Extent.Offset>long.MaxValue-body.Extent.Length||
                extent.Offset<body.Extent.Offset||extent.Offset>body.Extent.Offset+body.Extent.Length-extent.Length)return null;
            return section;
        }
    }
    public static IReadOnlyList<TrackOutcome>? Diagnose(int primaryCount,int storedScalarCount,IReadOnlyList<TargetRow> targets,
        IReadOnlyList<uint> sourceKeys,CinematicIntervalSweep.MaskEligibility mask,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(!ValidRows(primaryCount,storedScalarCount,targets,token)||sourceKeys is null||sourceKeys.Count is <1 or >8192||
            mask is null||mask.RigOrdinals is null||mask.RigOrdinals.Count>primaryCount)return null;
        var enabled=new bool[primaryCount+1];enabled[0]=mask.SelectorZeroEligible;
        foreach(int ordinal in mask.RigOrdinals)
        {
            token.ThrowIfCancellationRequested();
            if(ordinal<0||ordinal>=primaryCount||enabled[ordinal+1])return null;enabled[ordinal+1]=true;
        }
        var rows=new TrackOutcome[sourceKeys.Count];int at=0;
        for(int i=0;i<rows.Length;i++)
        {
            token.ThrowIfCancellationRequested();uint key=sourceKeys[i];
            if(i!=0&&sourceKeys[i-1]>=key)return null;
            while(at<targets.Count&&targets[at].Key<key){token.ThrowIfCancellationRequested();at++;}
            if(at>=targets.Count||targets[at].Key!=key)rows[i]=new(i,key,null,null,TrackStatus.Absent);
            else
            {
                var target=targets[at];rows[i]=new(i,key,target.ScalarOrdinal,target.PrimarySelector,
                    enabled[target.PrimarySelector]?TrackStatus.Eligible:TrackStatus.MaskExcluded);
            }
        }
        return Array.AsReadOnly(rows);
    }
    public static Projection? Project(BoundTargetTable target,NativeSkeletonNodeArrayBindingDocument rig,
        NativeInlineAnimationClipSession source,CinematicIntervalSweep.MaskEligibility mask,SourceRevision current,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(target is null||rig is null||source is null||current is null||target.Revision!=current||rig.Revision!=current||source.Revision!=current||
            target.SkeletonIdentity!=rig.SkeletonIdentity||target.NodeArrayIdentity!=rig.NodeArrayIdentity||target.PrimaryCount!=rig.Entries.Count||
            source.Extent.PayloadSha256 is not {Length:64} digest)return null;
        source.EnsureUnchanged();var samples=source.Samples.Secondary;
        if(samples is null||source.Samples.SecondaryDiagnostic is not null||samples.Tracks.Count!=source.SecondaryTrackCount)return null;
        var rows=Diagnose(target.PrimaryCount,target.StoredScalarCount,target.Rows,samples.Tracks.Select(t=>t.Key).ToArray(),mask,token);
        source.EnsureUnchanged();
        return rows is null?null:new(source.Identity,digest,rig.SkeletonIdentity,rig.NodeArrayIdentity,current,target.StoredScalarCount,rows);
    }
    /// <summary>Exact separate scalar buffer, initialized from stored defaults and updated only at
    /// qualified selected target ordinals. Runtime scalar request count may be smaller; no render claim.</summary>
    public static IReadOnlyList<float>? Sample(Projection projection,BoundTargetTable target,NativeSkeletonNodeArrayBindingDocument rig,
        NativeInlineAnimationClipSession source,CinematicIntervalSweep.MaskEligibility mask,float seconds,SourceRevision current,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(projection is null||source is null||!float.IsFinite(seconds)||seconds<0||seconds>source.Samples.Timing.Duration)return null;
        var exact=Project(target,rig,source,mask,current,token);
        if(exact is null||projection.Revision!=exact.Revision||projection.ClipIdentity!=exact.ClipIdentity||projection.ClipSha256!=exact.ClipSha256||
            projection.SkeletonIdentity!=exact.SkeletonIdentity||projection.NodeArrayIdentity!=exact.NodeArrayIdentity||
            projection.StoredScalarCount!=exact.StoredScalarCount||projection.Tracks is null||!projection.Tracks.SequenceEqual(exact.Tracks))return null;
        var output=new float[target.StoredScalarCount];foreach(var row in target.Rows)output[row.ScalarOrdinal]=row.StoredDefault;
        foreach(var track in exact.Tracks)
        {
            token.ThrowIfCancellationRequested();
            if(track.Status==TrackStatus.Eligible)output[track.ScalarOrdinal!.Value]=source.Samples.Secondary!.Sample(seconds,track.SourceTrack);
        }
        source.EnsureUnchanged();return Array.AsReadOnly(output);
    }
    private static bool ValidRows(int primaryCount,int scalarCount,IReadOnlyList<TargetRow> rows,CancellationToken token)
    {
        if(primaryCount is <1 or >8192||scalarCount is <0 or >8192||rows is null||rows.Count!=scalarCount)return false;
        var ordinals=new HashSet<ushort>();uint previous=0;
        for(int i=0;i<rows.Count;i++)
        {
            token.ThrowIfCancellationRequested();var row=rows[i];
            if(row is null||row.ScalarOrdinal>=scalarCount||row.PrimarySelector>primaryCount||!float.IsFinite(row.StoredDefault)||
                !ordinals.Add(row.ScalarOrdinal)||i!=0&&row.Key<=previous)return false;
            previous=row.Key;
        }
        return true;
    }
}
