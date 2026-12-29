using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Deviant.Assets;

namespace Deviant.Formats.Scenes;

/// <summary>Exact stored local typed relationship only, never a script-owner or runtime edge.</summary>
public sealed record SceneIncomingComponentReference(ResourceIdentity Source,uint SourceType,uint SourceId,ResourceIdentity? SourceNode,
    string Field,ResourceIdentity Target,DecodedExtent Extent);
public sealed record SceneIncomingComponentPage(IReadOnlyList<SceneIncomingComponentReference> Rows,int Total,bool Complete);

/// <summary>
/// Read-only view of components in one already-decoded section/directory. Only exact local native identities resolve.
/// This does not classify common-prefix references as local, recursively discover script ownership, or execute anything.
/// </summary>
public sealed class SceneComponentInspector
{
    public const string Version = "scene-components-entity-v7-1";
    private const int MaximumObjects = 100_000;
    public const int MaximumIncomingReferences=16384,MaximumIncomingPage=32;
    public const long MaximumIncomingEstimatedBytes=8L*1024*1024;
    private const int IncomingEstimatedBytesPerEdge=512;
    private readonly Dictionary<ResourceIdentity,List<SceneIncomingComponentReference>> incomingByTarget=[];
    private int incomingCount;private bool incomingComplete=true;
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
        : this(section,token,MaximumIncomingReferences) { }
    public SceneComponentInspector(SceneSectionDocument section,CancellationToken token,int maximumIncomingReferences)
        : this(section.SourceContainer, section.Revision, section.Objects, token,maximumIncomingReferences)
    {
        if (section.Identity.IndexContentId != container.IndexContentId || section.Identity.Ordinal != container.Ordinal ||
            section.Hierarchy.Container != container || section.Hierarchy.Revision != revision)
            throw new ArgumentException("Scene component inspection source is inconsistent.", nameof(section));
    }

    public SceneComponentInspector(NativeObjectDirectoryDocument directory) : this(directory, default) { }
    public SceneComponentInspector(NativeObjectDirectoryDocument directory, CancellationToken token)
        : this(directory.Identity, directory.Revision, directory.Objects, token,MaximumIncomingReferences) { }

    private SceneComponentInspector(ResourceIdentity container, SourceRevision revision,
        IReadOnlyList<NativeObjectFrame> objects, CancellationToken token,int maximumIncomingReferences)
    {
        if(maximumIncomingReferences<0||maximumIncomingReferences>MaximumIncomingReferences)throw new ArgumentOutOfRangeException(nameof(maximumIncomingReferences));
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
            if (!entityReader.TryRead(frame, out var entity, out _, token)||entity is null)continue;
            ResourceIdentity? sourceNode=null;
            if(entity.Node is {ResourceType:NodeRecordReader.NativeType} node&&Resolve(node) is {Status:ReferenceStatus.Unique,Candidates.Count:1} resolution)
            {
                sourceNode=resolution.Candidates[0];
                if(!entitiesByNode.TryGetValue(sourceNode,out var list))entitiesByNode.Add(sourceNode,list=[]);
                list.Add(frame.Identity);
            }
            // Inverse relationships share this exact local ENTITY pass, not another source scan.
            // Node is an existing association, not a duplicate reference row; unknown subclass fields are never inferred.
            if(!incomingComplete||byPair[(frame.NativeType,frame.NativeId)].Count!=1)continue;
            foreach(var name in new[]{"Reference1","Reference2","Reference3"})
                AddIncoming(frame,sourceNode,name,checked((int)(entity.FieldExtents[name].Offset-frame.PayloadExtent.Offset)),maximumIncomingReferences);
            int sub=entity.NextClassOffset;var raw=frame.RawPayload.Span;
            if(frame.NativeType==2220&&entity.ClassCount==4&&sub<=raw.Length-20&&raw.Slice(sub,8).SequenceEqual("PEMITINS"u8)&&
                BinaryPrimitives.ReadUInt32LittleEndian(raw[(sub+8)..])==1&&BinaryPrimitives.ReadUInt32LittleEndian(raw[(sub+12)..])==SceneParticleReader.EmitterType)
                AddIncoming(frame,sourceNode,"Particle",sub+12,maximumIncomingReferences);
        }
    }

    private void AddIncoming(NativeObjectFrame frame,ResourceIdentity? sourceNode,string field,int at,int limit)
    {
        if(!incomingComplete)return;
        var reference=SceneEntityReader.ReadReference(frame.RawPayload.Span,at,frame.Identity);
        if(reference is null||Resolve(reference) is not {Status:ReferenceStatus.Unique,Candidates.Count:1} resolved)return;
        var target=resolved.Candidates[0];
        // A true self-edge is stored but provides no distinct referencing component.
        if(target==frame.Identity)return;
        if(incomingCount>=limit||checked((incomingCount+1L)*IncomingEstimatedBytesPerEdge)>MaximumIncomingEstimatedBytes)
        {incomingComplete=false;return;}
        if(!incomingByTarget.TryGetValue(target,out var rows))incomingByTarget.Add(target,rows=[]);
        rows.Add(new(frame.Identity,frame.NativeType,frame.NativeId,sourceNode,field,target,new(container,checked(frame.PayloadExtent.Offset+at),8)));
        incomingCount++;
    }

    public SceneIncomingComponentPage ReadIncoming(ResourceIdentity node,ResourceIdentity? component,int offset=0,int pageSize=MaximumIncomingPage,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(offset<0||pageSize<1||pageSize>MaximumIncomingPage||!frames.TryGetValue(node,out var nodeFrame)||nodeFrame.NativeType!=NodeRecordReader.NativeType||byPair[(nodeFrame.NativeType,nodeFrame.NativeId)].Count!=1)
            throw new ArgumentException("Select one exact unique local NODE and bounded reference page.");
        if(component is not null&&(!entitiesByNode.TryGetValue(node,out var attached)||!attached.Contains(component)||!frames.TryGetValue(component,out var member)||byPair[(member.NativeType,member.NativeId)].Count!=1))
            throw new ArgumentException("Selected component is not uniquely associated with the exact local NODE.");
        IReadOnlyList<SceneIncomingComponentReference> nodeRows=incomingByTarget.GetValueOrDefault(node)??[];
        IReadOnlyList<SceneIncomingComponentReference> componentRows=component is null?[]:incomingByTarget.GetValueOrDefault(component)??[];
        var rows=nodeRows.Concat(componentRows).Skip(offset).Take(pageSize).ToArray();token.ThrowIfCancellationRequested();
        return new(Array.AsReadOnly(rows),checked(nodeRows.Count+componentRows.Count),incomingComplete);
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
        var particleProfiles=new List<SceneParticleRelatedProfile>();
        SceneLightProfile? lightProfile=null;SceneCameraProfile? cameraProfile=null;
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
                    else if(decoder==SceneComponentFieldDecoder.CameraProfile)
                    {
                        try{cameraProfile=SceneCameraReader.Read(frame,revision,token);unknownAt=checked((int)(cameraProfile.UnknownExtent.Offset-frame.PayloadExtent.Offset));}
                        catch(InvalidDataException error){diagnostics.Add($"Camera {frame.NativeType}/{frame.NativeId}: {error.Message}");}
                    }
                    else if(decoder==SceneComponentFieldDecoder.LightProfile)
                    {
                        try{lightProfile=SceneLightReader.Read(frame,revision,token);if(SceneLightReader.HasConditionalTextureValues(lightProfile.Reference.Type,lightProfile.Reference.Id))AddEdge("Light stored reference",checked((int)(lightProfile.Reference.Extent.Offset-frame.PayloadExtent.Offset)));unknownAt=checked((int)(lightProfile.UnknownExtent.Offset-frame.PayloadExtent.Offset));if(!lightProfile.SubclassQualified)diagnostics.Add("Light subclass version unsupported; base fields retained, subclass raw.");}
                        catch(InvalidDataException error){diagnostics.Add($"Light {frame.NativeType}/{frame.NativeId}: {error.Message}");}
                    }
                    else if(decoder==SceneComponentFieldDecoder.ParticleEmitterProfile)
                    {
                        if(ReadParticle(frame,"Selected particle emitter") is {} profile){foreach(var field in profile.References)AddEdge(field.Name,checked((int)(field.Extent.Offset-frame.PayloadExtent.Offset)));unknownAt=checked((int)(profile.UnknownExtent.Offset-frame.PayloadExtent.Offset));AddShape(profile);}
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
        else if(frame.NativeType==SceneParticleReader.ShapeType){if(ReadParticle(frame,"Selected particle shape") is {} profile){tag="PARTICLE";version=profile.Version;header=At(4,12);unknownAt=checked((int)(profile.UnknownExtent.Offset-frame.PayloadExtent.Offset));foreach(var field in profile.References)AddEdge(field.Name,checked((int)(field.Extent.Offset-frame.PayloadExtent.Offset)));}}
        else diagnostics.Add(diagnostic ?? "EntityProfileUnsupported");
        if(frame.NativeType==2220&&references.SingleOrDefault(r=>r.Field=="Particle") is {Resolution:{Status:ReferenceStatus.Unique,Candidates.Count:1},Reference.ResourceType:SceneParticleReader.EmitterType} edge&&ReadParticle(frames[edge.Resolution.Candidates[0]],"Exact Particle reference (emitter)") is {} linkedEmitter)AddShape(linkedEmitter);

        return new(frame.Identity,revision,frame.NativeType,frame.NativeId,frame,entity,tag,version,header,
            references.AsReadOnly(),transform,transformExtent,At(unknownAt,bytes.Length-unknownAt),
            payload[unknownAt..],diagnostics.AsReadOnly()){ParticleProfiles=particleProfiles.AsReadOnly(),LightProfile=lightProfile,CameraProfile=cameraProfile};

        SceneParticleProfile? ReadParticle(NativeObjectFrame source,string relationship)
        {
            try{var p=SceneParticleReader.Read(source,revision,token);particleProfiles.Add(new(relationship,p));return p;}
            catch(InvalidDataException error){diagnostics.Add($"Particle {source.NativeType}/{source.NativeId}: {error.Message}");return null;}
        }
        void AddShape(SceneParticleProfile emitter)
        {
            if(emitter.References.SingleOrDefault(r=>r.NativeObjectOffset==0x468) is not {Type:SceneParticleReader.ShapeType} shape)return;
            var reference=new ResourceReference(IdentifierNamespace.Native,shape.Id.ToString(CultureInfo.InvariantCulture),emitter.Identity,shape.Type);
            var resolved=Resolve(reference);if(resolved is {Status:ReferenceStatus.Unique,Candidates.Count:1})ReadParticle(frames[resolved.Candidates[0]],"Exact emitter → particle shape reference");
            else diagnostics.Add($"Particle shape {shape.Type}/{shape.Id}: {resolved.Status}");
        }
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