using System.Buffers.Binary;
using Deviant.Assets;

namespace Deviant.Formats.Scenes;

public enum CameraStoredKind { Float32,UInt32,Byte }
public sealed record CameraStoredField(string Name,CameraStoredKind Kind,uint Raw,DecodedExtent Extent)
{public float? Float=>Kind==CameraStoredKind.Float32?BitConverter.UInt32BitsToSingle(Raw):null;}
public sealed record SceneCameraProfile(ResourceIdentity Identity,SourceRevision Revision,uint NativeId,DecodedExtent BodyExtent,IReadOnlyList<CameraStoredField> Fields,DecodedExtent UnknownExtent,ReadOnlyMemory<byte> UnknownBytes);

/// <summary>Native CAMERA v20 stored property profile; no inferred camera trajectory, projection or runtime execution.</summary>
public static class SceneCameraReader
{
    public const uint NativeType=2007,Version=20;
    public static SceneCameraProfile Read(NativeObjectFrame frame,SourceRevision revision,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(frame);ArgumentNullException.ThrowIfNull(revision);token.ThrowIfCancellationRequested();
        var raw=frame.RawPayload;var container=frame.PayloadExtent.Container;
        if(frame.Identity.IndexContentId!=revision.IndexContentId||frame.Identity.MemberPath is null||container.MemberPath is not null||
           container.IndexContentId!=frame.Identity.IndexContentId||container.Ordinal!=frame.Identity.Ordinal||frame.PayloadExtent.Length!=raw.Length||
           frame.PayloadExtent.Offset<0||frame.PayloadExtent.Offset>long.MaxValue-raw.Length||raw.Length>1024*1024)
            throw new InvalidDataException("Invalid camera source extent or revision.");
        if(frame.NativeType!=NativeType||frame.ClassCount!=4||!new SceneEntityReader().TryRead(frame,out var entity,out _,token)||entity is null)
            throw new InvalidDataException("Unqualified CAMERA numeric class or parent chain.");
        int at=entity.NextClassOffset;Require(12);
        if(!raw.Span.Slice(at,8).SequenceEqual("CAMERA__"u8)||BinaryPrimitives.ReadUInt32LittleEndian(raw.Span[(at+8)..])!=Version)
            throw new InvalidDataException("Unsupported CAMERA version.");
        at+=12;int start=at;var fields=new List<CameraStoredField>();
        B("TakeScreenshot");F("FieldOfView");F("AspectRatio");F("Scale");F("NearClippingDistance");F("FarClippingDistance");
        B("EnableDepthOfField");B("Enable Asymmetrical Lens");
        F("NearDepthOfField");F("FarDepthOfField");F("FocusPlane");F("FocusRange");F("FocusBias");F("FocusSafeRange");
        F("CircleOfConfusion");F("FocusFarRange");F("FocusFarSafeRange");F("LensFocalLength");F("LensApertureFstop");
        B("EnableMacro");B("EnableAutoComputeFocusPlanes");U("ToneMappingOperator");F("ManualExposure");F("MiddleGrey");F("Tau");
        B("EnableHDR");B("AutoExposure");B("AutoMiddleGrey");F("MinKey");F("MaxKey");B("EnableBloom");
        F("BrightBlurRadius");F("BrightThreshold");F("BrightMax");F("BrightIntensity");F("BloomSaturation");F("ObjectBrightThreshold");
        // Native writer stores +254/+248/+24c/+250, not object-memory order. Components remain raw slots.
        F("BloomColor1 raw +0x254");F("BloomColor1 raw +0x248");F("BloomColor1 raw +0x24C");F("BloomColor1 raw +0x250");
        B("EnableStars");U("StarsNbrBranches");F("StarsDiffraction");F("StarsIntensity");F("StarsSize");F("StarsAngle");U("ExposureMode");F("ShutterSpeed");F("ISO");
        token.ThrowIfCancellationRequested();
        return new(frame.Identity,revision,frame.NativeId,At(start,at-start),fields.AsReadOnly(),At(at,raw.Length-at),raw[at..]);
        DecodedExtent At(int pos,int length)=>new(container,checked(frame.PayloadExtent.Offset+pos),length);
        void Require(int length){if(at>raw.Length-length)throw new InvalidDataException($"Truncated required CAMERA field at +{at}.");}
        void B(string name){Require(1);int pos=at;fields.Add(new(name,CameraStoredKind.Byte,raw.Span[at++],At(pos,1)));}
        void ReadWord(string name,CameraStoredKind kind){Require(4);int pos=at;uint value=BinaryPrimitives.ReadUInt32LittleEndian(raw.Span[at..]);at+=4;fields.Add(new(name,kind,value,At(pos,4)));}
        void U(string name)=>ReadWord(name,CameraStoredKind.UInt32);
        void F(string name)=>ReadWord(name,CameraStoredKind.Float32);
    }
}
