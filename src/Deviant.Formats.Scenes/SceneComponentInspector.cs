using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Deviant.Assets;

namespace Deviant.Formats.Scenes;

/// <summary>
/// Read-only view of components in one already-decoded section/directory. Only exact local native identities resolve.
/// This does not classify common-prefix references as local, recursively discover script ownership, or execute anything.
/// </summary>
public sealed class SceneComponentInspector
{
    public const string Version = "scene-components-entity-v7-1";
    private const int MaximumObjects = 100_000;
    private readonly ResourceIdentity container;
    private readonly SourceRevision revision;
    private readonly Dictionary<ResourceIdentity, NativeObjectFrame> frames = [];
    private readonly Dictionary<(uint Type,uint Id), List<ResourceIdentity>> byPair = [];
    private readonly Dictionary<ResourceIdentity, List<ResourceIdentity>> entitiesByNode = [];
    private readonly SceneEntityReader entityReader = new();
    public ResourceIdentity ContainerIdentity => container;
    public SourceRevision Revision => revision;

    public SceneComponentInspector(SceneSectionDocument section) : this(section, default) { }
    public SceneComponentInspector(SceneSectionDocument section, CancellationToken token)
        : this(section.SourceContainer, section.Revision, section.Objects, token)
    {
        if (section.Identity.IndexContentId != container.IndexContentId || section.Identity.Ordinal != container.Ordinal ||
            section.Hierarchy.Container != container || section.Hierarchy.Revision != revision)
            throw new ArgumentException("Scene component inspection source is inconsistent.", nameof(section));
    }

    public SceneComponentInspector(NativeObjectDirectoryDocument directory) : this(directory, default) { }
    public SceneComponentInspector(NativeObjectDirectoryDocument directory, CancellationToken token)
        : this(directory.Identity, directory.Revision, directory.Objects, token) { }

    private SceneComponentInspector(ResourceIdentity container, SourceRevision revision,
        IReadOnlyList<NativeObjectFrame> objects, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (container.MemberPath is not null || container.IndexContentId != revision.IndexContentId ||
            objects.Count > MaximumObjects)
            throw new ArgumentException("Scene component inspection requires a bounded local directory.");
        this.container = container; this.revision = revision;
        foreach (var frame in objects)
        {
            token.ThrowIfCancellationRequested();
            if (frame.Identity.IndexContentId != container.IndexContentId || frame.Identity.Ordinal != container.Ordinal ||
                frame.Identity.MemberPath is null || frame.PayloadExtent.Container != container ||
                frame.PayloadExtent.Length != frame.RawPayload.Length || frame.PayloadExtent.Offset < 0 ||
                frame.PayloadExtent.Offset > long.MaxValue-frame.PayloadExtent.Length ||
                !frames.TryAdd(frame.Identity,frame))
                throw new ArgumentException("Native component member identity or payload extent is inconsistent.", nameof(objects));
            var key = (frame.NativeType, frame.NativeId);
            if (!byPair.TryGetValue(key, out var list)) byPair.Add(key,list=[]);
            list.Add(frame.Identity);
        }
        // A node is associated solely by the exact ENTITY v7 Node pair, never by order,
        // a same-number archive record, an alias, or a guessed component class name.
        foreach (var frame in objects)
        {
            token.ThrowIfCancellationRequested();
            if (!entityReader.TryRead(frame, out var entity, out _, token) ||
                entity?.Node is not { ResourceType: NodeRecordReader.NativeType } node) continue;
            var resolution = Resolve(node);
            if (resolution.Status != ReferenceStatus.Unique) continue;
            var identity = resolution.Candidates[0];
            if (!entitiesByNode.TryGetValue(identity, out var list)) entitiesByNode.Add(identity,list=[]);
            list.Add(frame.Identity);
        }
    }

    public IReadOnlyList<SceneComponentCard> ReadNode(ResourceIdentity node, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!frames.TryGetValue(node, out var frame) || frame.NativeType != NodeRecordReader.NativeType)
            throw new ArgumentException("Select an exact local node identity.", nameof(node));
        if (!entitiesByNode.TryGetValue(node,out var members)) return [];
        var cards = new List<SceneComponentCard>(members.Count);
        foreach (var identity in members) { token.ThrowIfCancellationRequested(); cards.Add(ReadEntity(identity,token)); }
        return cards.AsReadOnly();
    }

    public SceneComponentCard ReadEntity(ResourceIdentity identity, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!frames.TryGetValue(identity,out var frame))
            throw new ArgumentException("Select an exact local member identity.",nameof(identity));
        var payload = frame.RawPayload;
        var bytes = payload.Span;
        var references = new List<SceneComponentReference>(5);
        var diagnostics = new List<string>();
        SceneEntityRecord? entity = null;
        string? tag = null; uint? version = null; DecodedExtent? header = null;
        byte? transform = null; DecodedExtent? transformExtent = null;
        var unknownAt = 0;

        if (entityReader.TryRead(frame,out entity,out var diagnostic,token) && entity is not null)
        {
            // Read individual base slots at their original offsets, including absent (0/0) slots.
            foreach (var field in new[]{"Node","Reference1","Reference2","Reference3"})
            {
                var extent = entity.FieldExtents[field];
                var at = checked((int)(extent.Offset-frame.PayloadExtent.Offset));
                AddEdge(field,at);
            }
            var start = entity.NextClassOffset;
            unknownAt = start;
            if (entity.ClassCount > 3)
            {
                if (start > bytes.Length-12) diagnostics.Add("SubclassHeaderTruncated");
                else if (!IsTag(bytes.Slice(start,8))) diagnostics.Add("SubclassTagUnsupported");
                else
                {
                    tag = Encoding.ASCII.GetString(bytes.Slice(start,8));
                    version = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(start+8)..]);
                    header = At(start,12);
                    unknownAt = start+12;
                    var decoder=SceneNativeSchemaRegistry.ComponentDecoder(frame.NativeType,tag,version.Value,entity.ClassCount);
                    if (decoder==SceneComponentFieldDecoder.ParticleEmitter)
                    {
                        if (bytes.Length-unknownAt < 8) diagnostics.Add("ParticleReferenceTruncated");
                        else
                        {
                            var type = BinaryPrimitives.ReadUInt32LittleEndian(bytes[unknownAt..]);
                            var id = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(unknownAt+4)..]);
                            if (type == 2019 || (type == 0 && id == 0))
                            { AddEdge("Particle",unknownAt); unknownAt += 8; }
                            else diagnostics.Add("ParticleReferenceTypeUnsupported");
                        }
                    }
                    else if (decoder==SceneComponentFieldDecoder.TransformFlag)
                    {
                        if (unknownAt == bytes.Length) diagnostics.Add("TransformFlagTruncated");
                        else
                        { transform = bytes[unknownAt]; transformExtent = At(unknownAt,1); unknownAt++; }
                    }
                    // Unknown profiles keep all bytes after the observed header. No arbitrary tag scanning.
                    else diagnostics.Add("SubclassFieldsUnqualified");
                }
            }
        }
        else diagnostics.Add(diagnostic ?? "EntityProfileUnsupported");

        return new(frame.Identity,revision,frame.NativeType,frame.NativeId,frame,entity,tag,version,header,
            references.AsReadOnly(),transform,transformExtent,At(unknownAt,bytes.Length-unknownAt),
            payload[unknownAt..],diagnostics.AsReadOnly());

        DecodedExtent At(int at,int length)=>new(container, checked(frame.PayloadExtent.Offset+at),length);
        void AddEdge(string field,int at)
        {
            var reference = SceneEntityReader.ReadReference(payload.Span,at,frame.Identity);
            var resolved = reference is null
                ? new ReferenceResolution(ReferenceStatus.Unresolved,[],"No reference stored.")
                : Resolve(reference);
            references.Add(new(field,frame.Identity,reference,resolved,At(at,8)));
        }
    }

    private ReferenceResolution Resolve(ResourceReference reference)
    {
        // All callers build references from an exact member's own qualified field.
        if (reference.Namespace != IdentifierNamespace.Native || reference.ResourceType is not {} type ||
            !uint.TryParse(reference.Id,NumberStyles.None,CultureInfo.InvariantCulture,out var id) ||
            reference.Owner is not {} owner || !frames.ContainsKey(owner))
            return new(ReferenceStatus.Unresolved,[],"A typed reference from this directory is required.");
        if (!byPair.TryGetValue((type,id),out var candidates))
            return new(ReferenceStatus.Missing,[],"No matching native member in this directory.");
        return new(candidates.Count == 1 ? ReferenceStatus.Unique : ReferenceStatus.Ambiguous, candidates.AsReadOnly());
    }

    private static bool IsTag(ReadOnlySpan<byte> bytes)
    {
        var name = false;
        foreach (var b in bytes)
        {
            if (b is >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9' or (byte)'_') name = true;
            else if (b != (byte)' ') return false;
        }
        return name;
    }
}