using System.Globalization;
using Deviant.Assets;
using Deviant.Formats.Scenes;

namespace Deviant.Browser;

public sealed record ParticleIndexLink(uint Type,uint Id,ReferenceStatus Status,ResourceIdentity? Target);
public sealed record ParticleIndexFrame(ResourceIdentity Identity,uint NativeType,uint NativeId,DecodedExtent Payload,
    bool Qualified,bool UniqueSource,ParticleIndexLink? Node,ParticleIndexLink? Relation,float? LifeTime,float? WindStrength,
    float? SpawnVel,float? MaxParticleSize,int UnknownBytes);
public sealed record ParticleEmitterInstanceSummary(int ExactEmitterReferences,int ExactNodeReferences,bool Complete);
public sealed record ParticleInstanceLinkCoverage(long Prefixes,long Sampled,long ExactEmitterReferences,long ExactNodeReferences,long AbsentEmitter,long Other,long Truncated)
{public long Skipped=>Prefixes-Sampled;}
public sealed record ParticleInstanceClassification(ParticleIndexLink Emitter,ParticleIndexLink Node,bool UniqueSource);
public sealed record ParticleEmitterIndexRow(ParticleIndexFrame Emitter,ParticleIndexFrame? Shape)
{
    public ParticleEmitterInstanceSummary? Instances{get;init;}
    public long SceneOrdinal=>Emitter.Identity.Ordinal;
    public bool CanNavigate=>Emitter.NativeType==SceneParticleReader.EmitterType&&Emitter.Qualified&&Emitter.UniqueSource&&
        Emitter.Node is {Type:NodeRecordReader.NativeType,Status:ReferenceStatus.Unique,Target:not null};
}
public static class SceneParticleIndex
{
    public const int MaximumFrames=4096,MaximumInstancePrefixes=32768;
    public static ParticleInstanceClassification ClassifyInstance(ResourceIdentity scene,uint nativeId,SceneParticleInstancePrefix value,
        IReadOnlyDictionary<(uint,uint),int> counts,IReadOnlyDictionary<(uint,uint),int> positions)=>new(
            Resolve(scene,value.EmitterType,value.EmitterId,SceneParticleReader.EmitterType,counts,positions),
            Resolve(scene,value.NodeType,value.NodeId,NodeRecordReader.NativeType,counts,positions),counts.GetValueOrDefault((2220u,nativeId))==1);
    public static IReadOnlyList<ParticleEmitterIndexRow> Join(IReadOnlyList<ParticleIndexFrame> frames)
    {
        if(frames.Count>MaximumFrames)throw new InvalidDataException("Particle index frame cap.");
        var shapes=frames.Where(f=>f.NativeType==SceneParticleReader.ShapeType&&f.Qualified&&f.UniqueSource)
            .GroupBy(f=>f.Identity).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single());
        return Array.AsReadOnly(frames.Where(f=>f.NativeType==SceneParticleReader.EmitterType).Select(f=>
            new ParticleEmitterIndexRow(f,f.Relation is {Status:ReferenceStatus.Unique,Type:SceneParticleReader.ShapeType,Target:{ } target}
                && target.Ordinal==f.Identity.Ordinal&&target.IndexContentId==f.Identity.IndexContentId ? shapes.GetValueOrDefault(target) : null))
            .OrderBy(r=>r.SceneOrdinal).ThenBy(r=>r.Emitter.NativeId).ThenBy(r=>r.Emitter.Identity.MemberPath,StringComparer.Ordinal).ToArray());
    }

    /// <summary>Local typed pair resolution only. Directory positions must be exact and unique.</summary>
    public static ParticleIndexLink Resolve(ResourceIdentity scene,uint type,uint id,uint requiredType,
        IReadOnlyDictionary<(uint,uint),int> counts,IReadOnlyDictionary<(uint,uint),int> positions)
    {
        if(type==0&&id==0)return new(type,id,ReferenceStatus.Unresolved,null);
        if(type!=requiredType)return new(type,id,ReferenceStatus.Unresolved,null);
        int n=counts.GetValueOrDefault((type,id));
        if(n!=1)return new(type,id,n==0?ReferenceStatus.Missing:ReferenceStatus.Ambiguous,null);
        return positions.TryGetValue((type,id),out int index)&&index>=0 ?
            new(type,id,ReferenceStatus.Unique,scene with{MemberPath=$"dc-object/{index}/{type}/{id}"}) :
            new(type,id,ReferenceStatus.Unresolved,null);
    }
    /// <summary>Reverify exact source member and ENTITY/NODE association against the actual opened section.</summary>
    public static bool CanOpen(ParticleEmitterIndexRow row,SceneLoadedSection section,SourceRevision revision)
    {
        if(!row.CanNavigate||section.Result.Value is not {} doc||doc.Revision!=revision||section.Result.Revision!=revision||
            doc.Hierarchy.Container!=doc.SourceContainer||doc.Hierarchy.Revision!=revision||
            doc.SourceContainer.IndexContentId!=row.Emitter.Identity.IndexContentId||doc.SourceContainer.Ordinal!=row.SceneOrdinal||
            row.Emitter.Node?.Target is not {} nodeId)return false;
        var frames=doc.Objects.Where(f=>f.NativeType==SceneParticleReader.EmitterType&&f.NativeId==row.Emitter.NativeId).Take(2).ToArray();
        if(frames is not [var frame]||frame.Identity!=row.Emitter.Identity||frame.PayloadExtent!=row.Emitter.Payload||
            doc.Hierarchy.Nodes.Count(n=>n.Identity==nodeId)!=1||
            !section.EntitiesByNode.TryGetValue(nodeId,out var entities)||entities.Count(e=>e.Identity==frame.Identity)!=1||
            section.EntitiesByNode.Count(p=>p.Value.Any(e=>e.Identity==frame.Identity))!=1||
            !new SceneEntityReader().TryRead(frame,out var entity,out _)||entity?.Node is not {ResourceType:NodeRecordReader.NativeType} reference||
            !uint.TryParse(reference.Id,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)||id!=row.Emitter.Node.Id)return false;
        var nodeFrames=doc.Objects.Where(f=>f.NativeType==NodeRecordReader.NativeType&&f.NativeId==id).Take(2).ToArray();
        if(nodeFrames is not [var nodeFrame]||nodeFrame.Identity!=nodeId)return false;
        try
        {
            var profile=SceneParticleReader.Read(frame,revision);
            var stored=profile.References.Single(r=>r.Name=="Particle shape");
            return row.Emitter.Relation is { } indexed&&stored.Type==indexed.Type&&stored.Id==indexed.Id;
        }
        catch(InvalidDataException){return false;}
    }
}