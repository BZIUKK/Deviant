using System.Text;

namespace Deviant.Formats.Narrative;

/// <summary>Exact bounded metadata from a counted native string. Invalid/capped text
/// remains unknown without discarding the original framed action bytes.</summary>
public sealed record MovieAnimationStoredText(string? Text,int ByteLength)
{
    public const int MaximumRetainedBytes=512;
    private static readonly UTF8Encoding StrictUtf8=new(false,true);
    public bool Qualified=>Text is not null;
    internal static MovieAnimationStoredText Read(ReadOnlySpan<byte> bytes)
    {
        if(bytes.Length>MaximumRetainedBytes)return new(null,bytes.Length);
        try
        {
            var value=StrictUtf8.GetString(bytes);
            return new(value.Any(char.IsControl)?null:value,bytes.Length);
        }
        catch(DecoderFallbackException){return new(null,bytes.Length);}
    }
}

/// <summary>Pointer-free ANIM_CHK v15 playback properties. Native property dispatch and
/// serialized field order qualify these labels, not an offline blend or mask evaluation.
/// Raw optional flags/unknown scalars remain lossless; unfamiliar values do not invalidate clips.</summary>
public sealed record MovieAnimationPlaybackProfile(
    byte Absolute,byte StartBlendEnabled,byte Mirror,byte BodyRetarget,byte ResetToStartAtEnd,byte EndBlendEnabled,
    uint StartBlendFrameBits,uint EndBlendFrameBits,uint UnknownScalarBits,uint AnimMask,byte UseAnimOffset,uint SecondaryMaskRaw,
    MovieAnimationStoredText LayerName,int LayerPriority,byte DisableEyes,byte EnableBlendMask,MovieTypedReference RawMotionGraph,
    MovieAnimationStoredText BlendMaskName,byte BlendToMotionGraph,uint RefPoseFractionBits,MovieTypedReference RefAnimData,
    byte AttachAtStart,byte DetachAtStart,byte AttachAtEnd,byte DetachAtEnd,uint RawMpaaMode,byte RawMpaaFlag1,byte RawMpaaFlag2)
{
    public float StartBlendFrames=>BitConverter.UInt32BitsToSingle(StartBlendFrameBits);
    public float EndBlendFrames=>BitConverter.UInt32BitsToSingle(EndBlendFrameBits);
    public float RefPoseFraction=>BitConverter.UInt32BitsToSingle(RefPoseFractionBits);
    public bool KnownFlags=>Absolute<=1&&StartBlendEnabled<=1&&Mirror<=1&&BodyRetarget<=1&&ResetToStartAtEnd<=1&&
        EndBlendEnabled<=1&&UseAnimOffset<=1&&DisableEyes<=1&&EnableBlendMask<=1&&BlendToMotionGraph<=1&&
        AttachAtStart<=1&&DetachAtStart<=1&&AttachAtEnd<=1&&DetachAtEnd<=1;
    public bool HasStoredTransition=>StartBlendEnabled==1||EndBlendEnabled==1;
    public bool HasAdditiveReference=>RefAnimData.Type!=0&&RefAnimData.Id!=0;
    public bool HasGraphReference=>RawMotionGraph.Type!=0&&RawMotionGraph.Id!=0;
    public bool MetadataQualified=>KnownFlags&&LayerName.Qualified&&BlendMaskName.Qualified&&
        (StartBlendEnabled==0||float.IsFinite(StartBlendFrames)&&StartBlendFrames>=0)&&
        (EndBlendEnabled==0||float.IsFinite(EndBlendFrames)&&EndBlendFrames>=0)&&
        (RawMotionGraph.Type==0)==(RawMotionGraph.Id==0)&&(RefAnimData.Type==0)==(RefAnimData.Id==0)&&
        (!HasAdditiveReference||float.IsFinite(RefPoseFraction));
}
