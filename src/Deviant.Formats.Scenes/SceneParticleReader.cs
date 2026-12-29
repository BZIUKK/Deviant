using System.Buffers.Binary;
using Deviant.Assets;

namespace Deviant.Formats.Scenes;
public enum ParticleStoredKind { Float32,UInt32,Byte }
public sealed record ParticleStoredField(string Name,int NativeObjectOffset,ParticleStoredKind Kind,uint Raw,DecodedExtent Extent)
{
    public float? Float=>Kind==ParticleStoredKind.Float32?BitConverter.UInt32BitsToSingle(Raw):null;
}
public sealed record ParticleStoredReference(string Name,int NativeObjectOffset,uint Type,uint Id,DecodedExtent Extent);
public sealed record ParticleOpaqueShaderMember(int Index,uint ByteCount,uint? StoredMode,ReadOnlyMemory<byte> RawIdentifier,DecodedExtent Extent,DecodedExtent? BlobExtent,ReadOnlyMemory<byte> Blob);
public sealed record ParticleOpaqueShaderBlock(int NativeObjectOffset,uint Count,uint? Header1,uint? Header2,IReadOnlyList<ParticleOpaqueShaderMember> Members,DecodedExtent Extent);
public sealed record SceneParticleProfile(ResourceIdentity Identity,SourceRevision Revision,uint NativeType,uint NativeId,uint Version,
    IReadOnlyList<ParticleStoredField> Fields,IReadOnlyList<ParticleStoredReference> References,IReadOnlyList<ParticleOpaqueShaderBlock> ShaderBlocks,
    DecodedExtent BodyExtent,DecodedExtent UnknownExtent,ReadOnlyMemory<byte> UnknownBytes);
public sealed record SceneParticleRelatedProfile(string Relationship,SceneParticleProfile Profile);

/// <summary>Read-only PARTICLE_EMITTER v21 and PARTICLE_SHAPE v28 profiles. Native callback ordering, not scene IDs.
/// Shader payloads are opaque and never compiled. Unlabeled offsets are raw stored fields, not guessed behavior.</summary>
public static class SceneParticleReader
{
    public const uint EmitterType=2019,ShapeType=2020;
    private const int MaximumPayload=16*1024*1024,MaximumArray=65536;
    public static SceneParticleProfile Read(NativeObjectFrame frame,SourceRevision revision,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();ArgumentNullException.ThrowIfNull(frame);ArgumentNullException.ThrowIfNull(revision);
        var raw=frame.RawPayload;var container=frame.PayloadExtent.Container;
        if(frame.Identity.IndexContentId!=revision.IndexContentId||frame.Identity.MemberPath is null||container.MemberPath is not null||
            frame.Identity.IndexContentId!=container.IndexContentId||frame.Identity.Ordinal!=container.Ordinal||frame.PayloadExtent.Length!=raw.Length||
            frame.PayloadExtent.Offset<0||frame.PayloadExtent.Offset>long.MaxValue-raw.Length||raw.Length>MaximumPayload)
            throw new InvalidDataException("Particle source provenance/extent invalid.");
        int at;uint version;
        if(frame.NativeType==EmitterType&&frame.ClassCount==4&&new SceneEntityReader().TryRead(frame,out var entity,out _,token)&&entity is not null)
        {at=entity.NextClassOffset;version=21;}
        else if(frame.NativeType==ShapeType&&frame.ClassCount==1&&raw.Length>=4&&BinaryPrimitives.ReadUInt32LittleEndian(raw.Span)==1)
        {at=4;version=28;}
        else throw new InvalidDataException("Unqualified particle numeric class or base chain.");
        if(at>raw.Length-12||!raw.Span.Slice(at,8).SequenceEqual("PARTICLE"u8)||BinaryPrimitives.ReadUInt32LittleEndian(raw.Span[(at+8)..])!=version)
            throw new InvalidDataException("Unqualified particle tag/version.");
        at+=12;int start=at;var fields=new List<ParticleStoredField>();var refs=new List<ParticleStoredReference>();var blocks=new List<ParticleOpaqueShaderBlock>();
        if(version==21)
        {
            F(0x1e4,"LifeTime");U(0x418);R(0x468,"Particle shape");F(0x1c0);F(0x1c4);F(0x1c8);B(0x438);U(0x498);
            F(0x1d8,"WindStrength");F(0x1dc,"WindDirection");U(0x3ac,"Distribution");U(0x3a8,"SpecialBehavior");R(0x470,"Reference 0x470");
            F(0x420,"SpawnOnVel");F(0x424,"SpawnOnRot");R(0x480,"Reference 0x480");R(0x478,"Reference 0x478");U(0x4a4,"SecondaryAmount");F(0x4a8,"TrailAmount");U(0x49c,"CollisionLayer");
            uint declared=U(0x530,"Stored float-array count");if(declared>MaximumArray||declared>(raw.Length-at)/4)throw new InvalidDataException("Particle emitter float-array count exceeds bounds.");
            // Retain exact array data through compact typed fields; native member offset is the pointer slot, not an inferred value name.
            for(int j=0;j<declared;j++){token.ThrowIfCancellationRequested();F(0x538,$"Array[{j}] (raw float)");}
            F(0x408);F(0x40c);F(0x410);F(0x4b4);U(0x4a0);B(0x576);F(0x1e0,"WindInfluence");
            for(int native=0x4c0;native<=0x4e4;native+=4)F(native);for(int native=0x4f0;native<=0x50c;native+=4)F(native);B(0x588);
        }
        else
        {
            foreach(int native in new[]{0x98,0xc8,0x38,0x68,0xf8})
            {
                token.ThrowIfCancellationRequested();int bs=at;uint count=Word();if(count>255)throw new InvalidDataException("Particle shape shader member count exceeds native byte iterator.");
                uint? h1=null,h2=null;var members=new List<ParticleOpaqueShaderMember>();
                if(count>0){h1=Word();h2=Word();for(int i=0;i<count;i++)
                {
                    token.ThrowIfCancellationRequested();int ms=at;uint size=Word();if(size==0){members.Add(new(i,0,null,default,At(ms,4),null,default));continue;}
                    if(size>MaximumPayload)throw new InvalidDataException("Particle shape shader payload exceeds bound.");uint mode=Word();Require(16);var id=raw.Slice(at,16);at+=16;
                    int dataStart=at;Require((int)size);var blob=raw.Slice(at,(int)size);at+=(int)size;members.Add(new(i,size,mode,id,At(ms,at-ms),At(dataStart,(int)size),blob));
                }}
                blocks.Add(new(native,count,h1,h2,members.AsReadOnly(),At(bs,at-bs)));
            }
            U(0x128);B(0x12c);B(0x12d);B(0x12e);F(0x130);F(0x134);R(0x220,"Shader reference");F(0x138);F(0x13c);F(0x140);F(0x144);F(0x178,"MaxParticleSize");B(0x30);
            F(0x190,"SpawnVel");F(0x194,"SpawnVelVariation");F(0x198,"SpawnSpread");F(0x1b0,"LifeTime");F(0x1b8,"Weight");
            F(0x1c0,"Vortex0");F(0x1c4,"Vortex1");F(0x1c8,"Vortex2");F(0x1cc,"VortexMid");F(0x1d0,"VortexFreq");F(0x1d4,"Bouncyness");
            F(0x150,"Size0");F(0x154,"Size1");F(0x158,"Size2");F(0x15c,"SizeMid");F(0x160,"SizeVar");F(0x164,"VelStretch");B(0x182,"RotMode");F(0x168,"RotSpeed");B(0x174,"HorizontalAlign");B(0x183,"RenderingBehavior");U(0x1f0,"CollisionBehavior");
            F(0x1d8,"Damping");F(0x19c,"SpawnInertia");F(0x1dc,"Stickyness");F(0x1b4,"LifeVar");F(0x17c,"SizeRatio");B(0x180,"SmoothSize");B(0x181,"VarMode");
            F(0x1bc,"WeightVar");F(0x1a4,"SpawnLODNear");F(0x1a0,"SpawnLODFar");F(0x200,"SpawnProximityLoDNear");F(0x204,"SpawnProximityLoDFar");F(0x208,"SpawnProximityLoDNearValue");F(0x20c,"SpawnProximityLoDFarValue");F(0x210,"SizeLoDNear");F(0x214,"SizeLoDFar");F(0x218,"SizeLoDNearValue");F(0x21c,"SizeLoDFarValue");F(0x16c);
        }
        token.ThrowIfCancellationRequested();return new(frame.Identity,revision,frame.NativeType,frame.NativeId,version,fields.AsReadOnly(),refs.AsReadOnly(),blocks.AsReadOnly(),At(start,at-start),At(at,raw.Length-at),raw[at..]);
        void Require(int size){if(size<0||at>raw.Length-size)throw new InvalidDataException($"Truncated particle field at +{at}.");}
        uint Word(){Require(4);uint v=BinaryPrimitives.ReadUInt32LittleEndian(raw.Span[at..]);at+=4;return v;}
        DecodedExtent At(int n,int len)=>new(container,checked(frame.PayloadExtent.Offset+n),len);
        string Label(int n,string? label)=>label??$"Raw 0x{n:X}";
        void F(int n,string? label=null){int p=at;fields.Add(new(Label(n,label),n,ParticleStoredKind.Float32,Word(),At(p,4)));}
        uint U(int n,string? label=null){int p=at;uint v=Word();fields.Add(new(Label(n,label),n,ParticleStoredKind.UInt32,v,At(p,4)));return v;}
        void B(int n,string? label=null){Require(1);int p=at;fields.Add(new(Label(n,label),n,ParticleStoredKind.Byte,raw.Span[at++],At(p,1)));}
        void R(int n,string name){int p=at;refs.Add(new(name,n,Word(),Word(),At(p,8)));}
    }
}
