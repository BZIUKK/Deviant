using Deviant.Assets;

namespace Deviant.Formats.Narrative;

public enum MovieStoredObjectTargetKind { Direct, Fallback }

/// <summary>Exact same-script object/catalog declaration, not a runtime-selected performer.</summary>
public sealed record MovieStoredObjectTarget(ulong AliasKey,MovieStoredObjectTargetKind Kind,ulong ObjectGuid,
    string StoredObjectLabel,MovieAliasTargetContextEvidence Context,uint CatalogId,
    long ObjectGuidOffset,long AliasTargetOffset,long CatalogTypeOffset,long CatalogIdOffset);

public static class MovieStoredObjectEvidenceReader
{
    private const uint GuidField=0x0004EBF4,ParentGuidField=0x0C5D8374,LabelField=0x005278BC,
        ComponentsField=0x076023F3,AttributesField=0x08FD4173,IdHashField=0x04F8E898,
        TypeHashField=0x0069ED58,ObjectIdField=0x090BADA4,ContextField=0x0A65ACB4,
        TypeField=0x0005C065,IdField=0x000004F4;
    private const ulong AliasComponent=0x093609D3,GameObjectAttribute=0x050DC364,
        AliasTarget=0x08E0A244,FallbackTarget=0x0DDDAA74,
        ScriptObjectInstance=0x08DE9AD5,ComInstanceAttribute=0x000106C5,CatalogAttribute=0x098A8317;

    public static IReadOnlyList<MovieStoredObjectTarget> Read(QdPropertyValueDocument doc,MovieAliasEvidence aliases,CancellationToken token=default)
    {
        if(!aliases.Qualified)return [];
        var nodes=doc.Nodes.ToDictionary(n=>n.NodeId);
        var children=doc.ChildEdges.ToLookup(e=>e.ParentNodeId,e=>nodes[e.TargetNodeId]);
        var records=new List<(QdPropertyValueNode Node,ulong Guid,ulong Parent,string Label,long GuidOffset)>();
        foreach(var obj in doc.Nodes.Where(n=>n.Kind==QdPropertyValueKind.Object))
        {
            token.ThrowIfCancellationRequested();
            var guid=One(obj,GuidField);var parent=One(obj,ParentGuidField);var label=One(obj,LabelField);
            if(guid?.RawValueBytes.Length!=8||!Signed(guid,out ulong key)||key==0||!Signed(parent,out ulong pk)||
                label is not {Kind:QdPropertyValueKind.String,StringIsValidUtf8:true,StringDisplay:{Length:>0} text}||guid.ValueExtent is null)continue;
            records.Add((obj,key,pk,text,guid.ValueExtent.Offset));
        }
        var byGuid=records.ToLookup(r=>r.Guid);
        var groups=records.Where(r=>r.Parent==0&&r.Label=="Objects").ToArray();
        var aliasGroups=records.Where(r=>r.Parent==0&&r.Label=="Aliases").ToArray();
        if(groups.Length!=1||aliasGroups.Length!=1||byGuid[groups[0].Guid].Count()!=1||byGuid[aliasGroups[0].Guid].Count()!=1)return [];
        var models=new Dictionary<ulong,(string Label,long GuidOffset,uint Catalog,long TypeOffset,long IdOffset)>();
        foreach(var r in records.Where(r=>r.Parent==groups[0].Guid))
        {
            token.ThrowIfCancellationRequested();
            if(byGuid[r.Guid].Count()!=1)continue;
            var comps=Matching(r.Node,ComponentsField,[(IdHashField,ScriptObjectInstance)]);
            if(comps.Count!=1)continue;
            var attrs=Matching(comps[0],AttributesField,[(TypeHashField,ComInstanceAttribute),(IdHashField,CatalogAttribute)]);
            if(attrs.Count!=1)continue;
            var type=One(attrs[0],TypeField);var id=One(attrs[0],IdField);
            if(!Signed(type,out ulong typ)||typ!=3||!Signed(id,out ulong catalog)||catalog is 0 or >uint.MaxValue||
                type!.ValueExtent is null||id!.ValueExtent is null)continue;
            models.Add(r.Guid,(r.Label,r.GuidOffset,(uint)catalog,type.ValueExtent.Offset,id.ValueExtent.Offset));
        }
        var output=new List<MovieStoredObjectTarget>();
        foreach(var alias in aliases.Entries)
        {
            token.ThrowIfCancellationRequested();
            var owners=byGuid[alias.Key].Take(2).ToArray();
            if(owners.Length!=1||owners[0].Parent!=aliasGroups[0].Guid||aliases.Resolve(alias.Key).Status!=MovieAliasResolutionStatus.Unique)continue;
            var comps=Matching(owners[0].Node,ComponentsField,[(IdHashField,AliasComponent)]);
            if(comps.Count!=1)continue;
            foreach(var (kind,marker) in new[]{(MovieStoredObjectTargetKind.Direct,AliasTarget),(MovieStoredObjectTargetKind.Fallback,FallbackTarget)})
            {
                var attrs=Matching(comps[0],AttributesField,[(TypeHashField,GameObjectAttribute),(IdHashField,marker)]);
                if(attrs.Count!=1)continue;
                var id=One(attrs[0],ObjectIdField);var context=One(attrs[0],ContextField);
                if(!Signed(id,out ulong obj)||obj==0||id!.ValueExtent is null||!models.TryGetValue(obj,out var model)||
                    context?.ValueExtent is null)continue;
                MovieAliasTargetContextEvidence? ctx=context switch
                {
                    {Kind:QdPropertyValueKind.String,StringIsValidUtf8:true,StringDisplay:""}=>new(MovieAliasTargetContextStatus.Text,0,"",context.ValueExtent.Offset),
                    {Kind:QdPropertyValueKind.SignedInteger,SignedIntegerValue:0}=>new(MovieAliasTargetContextStatus.Numeric,0,ValueOffset:context.ValueExtent.Offset),
                    _=>null
                };
                if(ctx is null)continue; // No absent/nonlocal/ambiguous context substitution.
                output.Add(new(alias.Key,kind,obj,model.Label,ctx,model.Catalog,model.GuidOffset,id.ValueExtent.Offset,model.TypeOffset,model.IdOffset));
            }
        }
        return output.AsReadOnly();

        QdPropertyValueNode[] Fields(QdPropertyValueNode n,uint hash)=>children[n.NodeId].Where(c=>c.PropertyNameHash==hash).ToArray();
        QdPropertyValueNode? One(QdPropertyValueNode n,uint hash){var f=Fields(n,hash);return f.Length==1?f[0]:null;}
        List<QdPropertyValueNode> Matching(QdPropertyValueNode n,uint array,(uint Hash,ulong Value)[] markers)
        {
            var a=One(n,array);if(a is not {Kind:QdPropertyValueKind.Array})return [];
            var result=new List<QdPropertyValueNode>();
            foreach(var c in children[a.NodeId].Where(c=>c.Kind==QdPropertyValueKind.Object&&c.PropertyNameHash==0))
            {
                // A matching duplicate marker is ambiguous, not evidence to silently discard.
                bool plausible=markers.All(m=>Fields(c,m.Hash).Any(f=>Signed(f,out var v)&&v==m.Value));
                if(!plausible)continue;
                if(markers.Any(m=>Fields(c,m.Hash).Length!=1))return [];
                result.Add(c);
            }
            return result;
        }
    }
    private static bool Signed(QdPropertyValueNode? n,out ulong value)
    {
        value=0;if(n is not {Kind:QdPropertyValueKind.SignedInteger,SignedIntegerValue:{} s}||n.RawValueBytes.Length is not(1 or 2 or 4 or 8))return false;
        value=unchecked((ulong)s);return true;
    }
}
