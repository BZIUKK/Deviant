using System.Buffers.Binary;
using System.Text;
using Deviant.Assets;

namespace Deviant.Formats.Scenes;

public enum SceneComponentFieldDecoder { None,ParticleEmitter,TransformFlag,ParticleEmitterProfile,LightProfile,CameraProfile }
public enum SceneSchemaCapability { RawMetadata,GenericPrefix,TypedFields }
public sealed record SceneNativeClassLayer(string Tag,uint Version)
{
    public string Label=>$"{Tag.TrimEnd()} v{Version}";
}
public sealed record SceneNativeSchemaKey(uint NativeType,string Chain,int DeclaredClasses,int ObservedClasses)
{
    public bool HasUnknownDeeperClasses=>ObservedClasses<DeclaredClasses;
}
public sealed record SceneNativeSchemaProfile(SceneNativeSchemaKey Key,SceneSchemaCapability Capability,string Decoder,string Qualification);
// Only the already-qualified ENTITY v7 NODE pair and first PEMITINS v1 typed pair; the remaining body stays opaque.
public sealed record SceneParticleInstancePrefix(uint NodeType,uint NodeId,uint EmitterType,uint EmitterId);

/// <summary>Exact numeric class, serialized tag/version chain and class count. Capability describes available
/// field reader, not a claim every payload qualifies. Unknown deeper layers are never guessed or tag-scanned.</summary>
public static class SceneNativeSchemaRegistry
{
    private static readonly Dictionary<(uint NativeType,string Chain,int Classes),string> Typed=new()
    {
        [(2002,"NODE    :5",1)]="NODE v5 (hierarchy and transforms; raw fields retained)",
        [(2220,"COM_CONT:6/LOADCONT:2/ENTITY  :7/PEMITINS:1",4)]="PEMITINS v1 (typed particle reference; remainder raw)",
        [(2019,"COM_CONT:6/LOADCONT:2/ENTITY  :7/PARTICLE:21",4)]="PARTICLE_EMITTER v21 (stored fields, particle-shape ref and raw fields)",
        [(2020,"PARTICLE:28",1)]="PARTICLE_SHAPE v28 (stored parameters, opaque shader block tables)",
        [(2064,"COM_CONT:6/LOADCONT:2/ENTITY  :7/TRANSFOR:2",4)]="TRANSFOR v2 (raw flag; remainder raw)",
        [(2207,"COM_CONT:6/LOADCONT:2/ENTITY  :7/ENTCATLG:2",4)]="ENTCATLG v2 (name/catalog pair)",
        [(2202,"SCN_GLBL:17",1)]="SCN_GLBL v17 (typed references, raw payload)",
        [(2193,"FX_EVNT_:3",1)]="FX_EVNT v3 (event records and opaque bytecode)",
        [(2007,"COM_CONT:6/LOADCONT:2/ENTITY  :7/CAMERA__:20",4)]="CAMERA v20 (stored optics and exposure properties)",
        [(2048,"COM_CONT:6/LOADCONT:2/ENTITY  :7/LIGHTABC:25/SPTLIGHT:33",5)]="LIGHTABC v25 / SPTLIGHT v33 (stored light fields)",
        [(2049,"COM_CONT:6/LOADCONT:2/ENTITY  :7/LIGHTABC:25/PTLIGHT_:28",5)]="LIGHTABC v25 / PTLIGHT v28 (stored light fields)",
        [(2050,"COM_CONT:6/LOADCONT:2/ENTITY  :7/LIGHTABC:25/DIRLIGHT:30",5)]="LIGHTABC v25 / DIRLIGHT v30 (stored light fields)",
        [(2178,"COM_CONT:6/LOADCONT:2/ENTITY  :7/LIGHTABC:25/PRJLIGHT:8",5)]="LIGHTABC v25 / PRJLIGHT v8 (stored light fields)",
        [(2211,"COM_CONT:6/LOADCONT:2/ENTITY  :7/IBLLIGHT:13",4)]="IBLLIGHT v13 (existing texture/light projection)"
    };
    public static SceneComponentFieldDecoder ComponentDecoder(uint nativeType,string serializedTag,uint version,uint classes)
    {
        if(classes==5&&serializedTag=="LIGHTABC"&&version==25&&SceneLightReader.IsLightType(nativeType))return SceneComponentFieldDecoder.LightProfile;
        if(classes!=4||!Typed.ContainsKey((nativeType,$"COM_CONT:6/LOADCONT:2/ENTITY  :7/{serializedTag}:{version}",(int)classes)))return SceneComponentFieldDecoder.None;
        return nativeType switch{2220=>SceneComponentFieldDecoder.ParticleEmitter,2064=>SceneComponentFieldDecoder.TransformFlag,2019=>SceneComponentFieldDecoder.ParticleEmitterProfile,2007=>SceneComponentFieldDecoder.CameraProfile,_=>SceneComponentFieldDecoder.None};
    }
    public static SceneNativeSchemaProfile Describe(SceneNativeSchemaKey key)
    {
        if(!key.HasUnknownDeeperClasses&&Typed.TryGetValue((key.NativeType,key.Chain,key.DeclaredClasses),out var decoder))
            return new(key,SceneSchemaCapability.TypedFields,decoder,"Exact profile reader available; required payload validation still applies.");
        bool entity=key.Chain.StartsWith("COM_CONT:6/LOADCONT:2/ENTITY  :7",StringComparison.Ordinal);
        if(entity)return new(key,SceneSchemaCapability.GenericPrefix,"ENTITY v7 base typed reference slots",key.HasUnknownDeeperClasses?"Deeper class boundary unqualified; base only, subclass raw.":"No dedicated subclass field reader; retained as raw.");
        if(key.Chain.StartsWith("COM_CONT:6/LOADCONT:2",StringComparison.Ordinal))return new(key,SceneSchemaCapability.GenericPrefix,"COM_CONT v6/LOADCONT v2 prefix","Other class bodies not qualified by scene inspector.");
        return new(key,SceneSchemaCapability.RawMetadata,"No scene-specific field reader","Observed metadata only; raw fields remain unknown.");
    }
    public static async Task<SceneNativeSchemaProfile> ReadPrefixAsync(uint nativeType,long payloadOffset,long payloadLength,
        Func<long,int,CancellationToken,Task<byte[]>> read,CancellationToken token=default,Action<SceneParticleInstancePrefix?>? observeInstance=null)
    {
        token.ThrowIfCancellationRequested();ArgumentNullException.ThrowIfNull(read);
        if(payloadOffset<0||payloadLength<0||payloadOffset>long.MaxValue-payloadLength)throw new InvalidDataException("Invalid native payload extent.");
        if(payloadLength<16)return Describe(new(nativeType,"<short>",0,0));
        var header=await Exact(0,16).ConfigureAwait(false);uint classes=Word(header,0);var first=Layer(header.AsSpan(4));
        if(classes is <1 or >64||first is null)return Describe(new(nativeType,"<unqualified>",classes<=int.MaxValue?(int)classes:0,0));
        var chain=new List<SceneNativeClassLayer>{first};
        if(first==new SceneNativeClassLayer("COM_CONT",6)&&classes>=2&&payloadLength>=20)
        {
            uint references=Word(await Exact(16,4).ConfigureAwait(false),0);long load=20L+9L*references;
            if(references<=4096&&load<=payloadLength-12&&Layer(await Exact(load,12).ConfigureAwait(false)) is {} second&&second==new SceneNativeClassLayer("LOADCONT",2))
            {
                chain.Add(second);long pos=load+12;
                if(classes>=3&&pos<=payloadLength-12&&Layer(await Exact(pos,12).ConfigureAwait(false)) is {} third)
                {
                    chain.Add(third);
                    if(third==new SceneNativeClassLayer("ENTITY  ",7)&&classes>=4&&pos<=payloadLength-61)
                    {
                        byte[]? instance=null;
                        // One contiguous qualified body-prefix read replaces the existing fourth-tag read; no full payload copy.
                        if(nativeType==2220&&classes==4&&observeInstance is not null&&pos<=payloadLength-69)
                        {
                            try{instance=await Exact(pos+12,57).ConfigureAwait(false);}
                            catch(InvalidDataException error) when(!error.Message.Contains("cap",StringComparison.OrdinalIgnoreCase)){/* optional prefix unavailable; retain ordinary schema header */}
                        }
                        var fourth=instance is null?Layer(await Exact(pos+49,12).ConfigureAwait(false)):Layer(instance.AsSpan(37,12));
                        if(fourth is null)return Describe(new(nativeType,string.Join('/',chain.Select(l=>$"{l.Tag}:{l.Version}")),(int)classes,chain.Count));
                        chain.Add(fourth);
                        if(nativeType==2220&&classes==4&&fourth==new SceneNativeClassLayer("PEMITINS",1)&&observeInstance is not null)
                            observeInstance(instance is null?null:new(Word(instance,0),Word(instance,4),Word(instance,49),Word(instance,53)));
                        if(classes==5&&fourth==new SceneNativeClassLayer("LIGHTABC",25)&&SceneLightReader.IsLightType(nativeType)&&
                            await SceneLightReader.LocateSubclassAsync(payloadOffset+pos+61,payloadLength-pos-61,read,token).ConfigureAwait(false) is {} relative&&
                            Layer(await Exact(pos+61+relative,12).ConfigureAwait(false)) is {} fifth)chain.Add(fifth);
                    }
                }
            }
        }
        return Describe(new(nativeType,string.Join('/',chain.Select(l=>$"{l.Tag}:{l.Version}")),(int)classes,chain.Count));
        async Task<byte[]> Exact(long offset,int length){token.ThrowIfCancellationRequested();if(offset<0||offset>payloadLength-length)throw new InvalidDataException("Native class header exceeds payload.");var bytes=await read(checked(payloadOffset+offset),length,token).ConfigureAwait(false);if(bytes.Length!=length)throw new InvalidDataException("Native class prefix short read.");return bytes;}
    }
    private static SceneNativeClassLayer? Layer(ReadOnlySpan<byte> bytes)
    {
        if(bytes.Length!=12)return null;bool any=false;
        foreach(byte b in bytes[..8]){if(b is >=65 and <=90 or >=48 and <=57 or 95)any=true;else if(b!=32)return null;}
        return any?new(Encoding.ASCII.GetString(bytes[..8]),Word(bytes,8)):null;
    }
    private static uint Word(ReadOnlySpan<byte> bytes,int at)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]);
}
