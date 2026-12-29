using System.Globalization;
using Deviant.Assets;
using Deviant.Formats.Scenes;

namespace Deviant.Browser;

public sealed record IndexedComponentField(string Name,uint Raw,float? Float);
public sealed record IndexedComponentReference(uint Type,uint Id,ReferenceStatus Status,bool AbsentOrDisabled);
public sealed record SceneStoredComponentFrame(ResourceIdentity Identity,uint NativeType,uint NativeId,DecodedExtent Payload,
    bool Qualified,bool UniqueSource,ParticleIndexLink? Node,string? StoredName,IReadOnlyList<IndexedComponentField> Fields,
    IndexedComponentReference? Reference,int UnknownBytes)
{
    public long SceneOrdinal=>Identity.Ordinal;
    public bool CanNavigate=>Qualified&&UniqueSource&&Node is {Type:NodeRecordReader.NativeType,Status:ReferenceStatus.Unique,Target:not null};
    public string ClassLabel=>NativeType switch{2007=>"Camera",2048=>"Spot light",2049=>"Point light",2050=>"Directional light",2178=>"Projector light",_=>"Unqualified"};
}
public static class SceneStoredComponentIndex
{
    public const int MaximumLights=8192,MaximumCameras=1024,MaximumTotalFrames=12288,MaximumNameCharacters=4*1024*1024;
    private static readonly HashSet<string> LightFields=["Color R","Color G","Color B","Intensity","Radius","ProjectionWidth","ProjectionHeight","ProjectionFar","LightFar"];
    private static readonly HashSet<string> CameraFields=["FieldOfView","AspectRatio","NearClippingDistance","FarClippingDistance","FocusPlane","ManualExposure","LensFocalLength"];
    public static IReadOnlyList<IndexedComponentField> SelectFields(SceneLightProfile light)=>
        Array.AsReadOnly(light.Fields.Where(f=>LightFields.Contains(f.Name)).Select(f=>new IndexedComponentField(f.Name,f.Raw,f.Float)).ToArray());
    public static IReadOnlyList<IndexedComponentField> SelectFields(SceneCameraProfile camera)=>
        Array.AsReadOnly(camera.Fields.Where(f=>CameraFields.Contains(f.Name)).Select(f=>new IndexedComponentField(f.Name,f.Raw,f.Float)).ToArray());
    public static void CheckCaps(int particleFrames,int lights,int cameras,long nameCharacters)
    {
        if(particleFrames<0||particleFrames>SceneParticleIndex.MaximumFrames||lights<0||lights>MaximumLights||cameras<0||cameras>MaximumCameras||
            (long)particleFrames+lights+cameras>MaximumTotalFrames||nameCharacters<0||nameCharacters>MaximumNameCharacters)
            throw new InvalidDataException("Scene component index census metadata cap.");
    }
    public static bool CanOpen(SceneStoredComponentFrame row,SceneLoadedSection section,SourceRevision revision)
    {
        if(!row.CanNavigate||section.Result.Value is not {} doc||doc.Revision!=revision||section.Result.Revision!=revision||
            doc.Hierarchy.Container!=doc.SourceContainer||doc.Hierarchy.Revision!=revision||
            doc.SourceContainer.IndexContentId!=row.Identity.IndexContentId||doc.SourceContainer.Ordinal!=row.SceneOrdinal||
            row.Node?.Target is not {} nodeId)return false;
        var frames=doc.Objects.Where(f=>f.NativeType==row.NativeType&&f.NativeId==row.NativeId).Take(2).ToArray();
        if(frames is not [var frame]||frame.Identity!=row.Identity||frame.PayloadExtent!=row.Payload||
            doc.Hierarchy.Nodes.Count(n=>n.Identity==nodeId)!=1||
            !section.EntitiesByNode.TryGetValue(nodeId,out var entities)||entities.Count(e=>e.Identity==frame.Identity)!=1||
            section.EntitiesByNode.Count(p=>p.Value.Any(e=>e.Identity==frame.Identity))!=1||
            !new SceneEntityReader().TryRead(frame,out var entity,out _)||entity?.Node is not {ResourceType:NodeRecordReader.NativeType} reference||
            !uint.TryParse(reference.Id,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)||id!=row.Node.Id)return false;
        var nodes=doc.Objects.Where(f=>f.NativeType==NodeRecordReader.NativeType&&f.NativeId==id).Take(2).ToArray();
        if(nodes is not [var node]||node.Identity!=nodeId)return false;
        try
        {
            if(row.NativeType==SceneCameraReader.NativeType)
            {
                var camera=SceneCameraReader.Read(frame,revision);
                return row.Fields.SequenceEqual(SelectFields(camera))&&row.UnknownBytes==camera.UnknownBytes.Length;
            }
            if(!SceneLightReader.IsLightType(row.NativeType))return false;
            var light=SceneLightReader.Read(frame,revision);
            return light.SubclassQualified&&light.Name==row.StoredName&&row.Fields.SequenceEqual(SelectFields(light))&&
                row.Reference is { } r&&r.Type==light.Reference.Type&&r.Id==light.Reference.Id&&row.UnknownBytes==light.UnknownBytes.Length;
        }
        catch(InvalidDataException){return false;}
    }
}