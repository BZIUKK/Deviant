using Deviant.Assets;

namespace Deviant.Formats.Scenes;

/// <summary>A stored native edge, scoped to the owning directory. No runtime behavior is implied.</summary>
public sealed record SceneComponentReference(string Field, ResourceIdentity Source, ResourceReference? Reference,
    ReferenceResolution Resolution, DecodedExtent Extent);

/// <summary>One framed native entity with its first serialized subclass at the qualified ENTITY v7 boundary.</summary>
/// <remarks>Raw memory is a view of the parent scene; keep that scene lease alive while inspecting a card.</remarks>
public sealed record SceneComponentCard(ResourceIdentity Identity, SourceRevision Revision, uint NativeType, uint NativeId,
    NativeObjectFrame Frame, SceneEntityRecord? Entity, string? NativeClassTag, uint? NativeClassVersion,
    DecodedExtent? ClassHeaderExtent, IReadOnlyList<SceneComponentReference> References,
    byte? RawTransformFlag, DecodedExtent? RawTransformFlagExtent,
    DecodedExtent UnknownExtent, ReadOnlyMemory<byte> UnknownBytes, IReadOnlyList<string> Diagnostics)
{
    public IReadOnlyList<SceneParticleRelatedProfile> ParticleProfiles{get;init;}=[];
    public SceneCameraProfile? CameraProfile{get;init;}
    public SceneLightProfile? LightProfile{get;init;}
}