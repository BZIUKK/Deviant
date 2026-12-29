using System.Collections.Immutable;
using System.Numerics;
using Deviant.Assets;

namespace Deviant.Browser;

/// <summary>Detached replacement of one exact rendered occurrence. Reset uses the original values, not a lossy inverse multiplication.</summary>
public sealed record SceneSubtreePreviewEntry(string Key,string GeometryKey,ResourceIdentity Entity,ResourceIdentity Node,
    ImmutableArray<ResourceIdentity> InstancePath,Matrix4x4 BeforeWorld,Matrix4x4 AfterWorld,GeometryBounds BeforeBounds,GeometryBounds AfterBounds);

/// <summary>Source-bound in-memory preview plan only. It is not a native subtree, save recipe, or renderer mutation.</summary>
public sealed class SceneSubtreePreviewPlan
{
    internal RenderAssetSnapshot Source{get;}
    public SourceRevision Revision{get;}
    public string SelectedKey{get;}
    public ImmutableArray<ResourceIdentity> InstancePath{get;}
    public Matrix4x4 SelectedWorld{get;}
    public Vector3 Position{get;}
    public Vector3 RotationDegrees{get;}
    public Vector3 Scale{get;}
    public Matrix4x4 Delta{get;}
    public ImmutableArray<SceneSubtreePreviewEntry> Entries{get;}
    internal SceneSubtreePreviewPlan(RenderAssetSnapshot source,string selectedKey,ImmutableArray<ResourceIdentity> path,
        Matrix4x4 selectedWorld,Vector3 position,Vector3 rotationDegrees,Vector3 scale,Matrix4x4 delta,ImmutableArray<SceneSubtreePreviewEntry> entries)
    {Source=source;Revision=source.Revision;SelectedKey=selectedKey;InstancePath=path;SelectedWorld=selectedWorld;Position=position;
        RotationDegrees=rotationDegrees;Scale=scale;Delta=delta;Entries=entries;}
}

public static class SceneSubtreePreviewPlanner
{
    public const int MaximumOccurrences=128,MaximumHierarchyNodes=512,MaximumSourceRows=100000;

    public static SceneSubtreePreviewPlan Create(RenderAssetSnapshot source,SourceRevision expected,string selectedKey,
        Vector3 position,Vector3 rotationDegrees,Vector3 scale,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(source);ArgumentNullException.ThrowIfNull(expected);token.ThrowIfCancellationRequested();
        if(source.Revision!=expected||source.IncompletePreviewReason is not null||source.HasSkippedGeometry||source.SourceExtents.Count==0||
            source.Coverage.OutsideOccurrences!=0||source.Coverage.TestedOccurrences!=source.Occurrences.Count||
            source.Coverage.IncludedOccurrences!=source.Occurrences.Count||source.Issues.Any(i=>!i.Code.StartsWith("Material",StringComparison.Ordinal)&&i.Code!="UnsupportedConvertedTextureChunk"))
            throw new InvalidDataException("Subtree preview requires a source-verified complete rendered layout, not omitted geometry or uncertain traversal.");
        if(source.Hierarchy.Count>MaximumSourceRows||source.Occurrences.Count>MaximumSourceRows)
            throw new InvalidDataException("Subtree preview source row cap.");
        if(!Finite(position)||!Finite(rotationDegrees)||!Finite(scale)||!Within(position,-10000,10000)||
            !Within(rotationDegrees,-360,360)||!Within(scale,.01f,100))
            throw new ArgumentException("Use finite positions (-10000 to 10000), rotations (-360 to 360 degrees), and positive scales (0.01 to 100).");
        using var sourceLease=source.AcquireLease();
        using var scratch=source.MemoryBudget.Reserve(checked(4096L+source.Hierarchy.Count*256L+source.Occurrences.Count*256L),"detached subtree preview planning");
        var nodes=new Dictionary<string,RenderHierarchyNode>(StringComparer.Ordinal);
        var children=new Dictionary<string,List<RenderHierarchyNode>>(StringComparer.Ordinal);
        foreach(var node in source.Hierarchy)
        {
            token.ThrowIfCancellationRequested();
            if(!nodes.TryAdd(node.Key,node))throw new InvalidDataException("Ambiguous rendered hierarchy key.");
            if(node.ParentKey is {} parent){if(!children.TryGetValue(parent,out var list))children[parent]=list=[];list.Add(node);}
        }
        if(!nodes.TryGetValue(selectedKey,out var selected)||!Identity(selected.Node)||!FiniteAffine(selected.World)||!FiniteAffine(selected.Local))
            throw new InvalidDataException("Selected exact rendered hierarchy node unavailable.");
        string suffix=">"+selected.Node.Key;
        if(!selected.Key.EndsWith(suffix,StringComparison.Ordinal)||selected.Key.Length<=suffix.Length)
            throw new InvalidDataException("Selected hierarchy node has no exact owner path.");
        string ownerPath=selected.Key[..^suffix.Length];
        bool Canonical(RenderHierarchyNode n)=>Identity(n.Node)&&n.Key==ownerPath+">"+n.Node.Key&&FiniteAffine(n.Local)&&FiniteAffine(n.World);
        // Validate all same-owner hierarchy chains, including a disconnected occurrence that
        // could otherwise be accidentally omitted from the selected subtree.
        var qualified=new HashSet<string>(StringComparer.Ordinal);
        foreach(var candidate in nodes.Values.Where(n=>n.Key.StartsWith(ownerPath+">",StringComparison.Ordinal)))
        {
            token.ThrowIfCancellationRequested();var current=candidate;var chain=new HashSet<string>(StringComparer.Ordinal);
            while(!qualified.Contains(current.Key))
            {
                token.ThrowIfCancellationRequested();
                if(!Canonical(current)||!chain.Add(current.Key)||chain.Count>MaximumHierarchyNodes)
                    throw new InvalidDataException("Unqualified, cyclic or nested rendered owner hierarchy.");
                if(current.ParentKey is null)break;
                if(!nodes.TryGetValue(current.ParentKey,out current!))throw new InvalidDataException("Rendered owner hierarchy parent missing.");
            }
            qualified.UnionWith(chain);
        }
        // Require the selected ancestor chain to reach a real rendered root of this exact owner path.
        var ancestors=new HashSet<string>(StringComparer.Ordinal);var ancestor=selected;
        while(true)
        {
            token.ThrowIfCancellationRequested();
            if(!Canonical(ancestor)||!ancestors.Add(ancestor.Key)||ancestors.Count>MaximumHierarchyNodes)
                throw new InvalidDataException("Unqualified or cyclic rendered ancestor chain.");
            if(ancestor.ParentKey is null)break;
            if(!nodes.TryGetValue(ancestor.ParentKey,out ancestor!))throw new InvalidDataException("Rendered hierarchy parent missing.");
        }
        var descendants=new Dictionary<string,RenderHierarchyNode>(StringComparer.Ordinal);var pending=new Stack<RenderHierarchyNode>();pending.Push(selected);
        while(pending.Count>0)
        {
            token.ThrowIfCancellationRequested();var node=pending.Pop();
            if(!Canonical(node)||!descendants.TryAdd(node.Key,node)||descendants.Count>MaximumHierarchyNodes)
                throw new InvalidDataException("Unqualified, cyclic, ambiguous or over-cap rendered subtree.");
            if(children.TryGetValue(node.Key,out var list))foreach(var child in list)pending.Push(child);
        }
        // Validate EVERY represented occurrence in this owner path so a missing mesh node cannot be
        // silently omitted from a child set. A nested catalogue path has no proven parent NODE edge.
        var occurrenceKeys=new HashSet<string>(StringComparer.Ordinal);
        var byNode=new Dictionary<string,RenderOccurrence>(StringComparer.Ordinal);
        ImmutableArray<ResourceIdentity> path=default;
        foreach(var o in source.Occurrences)
        {
            token.ThrowIfCancellationRequested();
            if(!occurrenceKeys.Add(o.Key))throw new InvalidDataException("Ambiguous rendered occurrence key.");
            string prefix=string.Join(">",o.InstancePath.Select(p=>p.Key));
            if(prefix.StartsWith(ownerPath+">",StringComparison.Ordinal))
                throw new InvalidDataException("Nested catalogue descendants have no qualified parent edge.");
            if(prefix!=ownerPath)continue;
            if(o.InstancePath.Count==0||o.InstancePath.Any(p=>!Identity(p))||o.InstancePath.Distinct().Count()!=o.InstancePath.Count||
                !Identity(o.Node)||!Identity(o.Entity)||o.PlacementOrigin!=RenderPlacementOrigin.SceneOccurrence||
                o.Key!=ownerPath+">"+o.Entity.Key)
                throw new InvalidDataException("Unqualified rendered owner occurrence identity.");
            if(path.IsDefault)path=o.InstancePath.ToImmutableArray();
            if(!path.SequenceEqual(o.InstancePath))throw new InvalidDataException("Ambiguous owner path.");
            string key=ownerPath+">"+o.Node.Key;
            if(!nodes.TryGetValue(key,out var node)||!Canonical(node)||node.OccurrenceKey!=o.Key||node.World!=o.World||!byNode.TryAdd(key,o))
                throw new InvalidDataException("Missing or ambiguous occurrence NODE membership.");
        }
        if(path.IsDefault)throw new InvalidDataException("Selected owner path has no rendered occurrences.");
        if(qualified.Any(key=>nodes[key].OccurrenceKey is not null&&!byNode.ContainsKey(key)))
            throw new InvalidDataException("Rendered owner hierarchy occurrence missing.");
        // Require all hierarchy occurrence membership in the selected set to have a matching resident source mesh,
        // including hidden/omitted rows. Nonrendered nodes are accepted only as ancestors of represented leaves.
        var chosen=new List<RenderOccurrence>();
        foreach(var node in descendants.Values)
        {
            token.ThrowIfCancellationRequested();
            if(node.OccurrenceKey is null)
            {
                if(!children.TryGetValue(node.Key,out var list)||list.Count==0)throw new InvalidDataException("Rendered subtree contains a terminal node with no occurrence.");
                continue;
            }
            if(!byNode.TryGetValue(node.Key,out var o)||o.Key!=node.OccurrenceKey||!o.SourceVisibilityKnown||!o.SourceVisible||
                !FiniteAffine(o.World)||!ValidBounds(o.WorldBounds)||!source.Meshes.TryGetValue(o.GeometryKey,out var mesh)||mesh.Geometry.Primitives.Count==0)
                throw new InvalidDataException("Rendered subtree has hidden, omitted, invalid or unavailable geometry.");
            if(chosen.Count>=MaximumOccurrences)throw new InvalidDataException("Rendered subtree occurrence cap.");
            chosen.Add(o);
        }
        if(chosen.Count==0)throw new InvalidDataException("Selected rendered subtree has no qualified occurrences.");
        var pivot=selected.World.Translation;
        bool noOp=position==Vector3.Zero&&rotationDegrees==Vector3.Zero&&scale==Vector3.One;
        var r=rotationDegrees*(MathF.PI/180f);
        var delta=noOp?Matrix4x4.Identity:Matrix4x4.CreateTranslation(-pivot)*Matrix4x4.CreateScale(scale)*
            Matrix4x4.CreateRotationX(r.X)*Matrix4x4.CreateRotationY(r.Y)*Matrix4x4.CreateRotationZ(r.Z)*Matrix4x4.CreateTranslation(pivot+position);
        if(!FiniteAffine(delta))throw new ArgumentException("Invalid common subtree world delta.");
        var entries=ImmutableArray.CreateBuilder<SceneSubtreePreviewEntry>(chosen.Count);
        foreach(var o in chosen.OrderBy(o=>o.Key,StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var world=noOp?o.World:o.World*delta;
            var bounds=noOp?o.WorldBounds:TransformBounds(o.WorldBounds,delta);
            if(!FiniteAffine(world)||!ValidBounds(bounds))throw new ArgumentException("Invalid replacement world or bounds.");
            entries.Add(new(o.Key,o.GeometryKey,o.Entity,o.Node,path,o.World,world,o.WorldBounds,bounds));
        }
        return new(source,selected.Key,path,selected.World,position,rotationDegrees,scale,delta,entries.MoveToImmutable());
        bool Identity(ResourceIdentity id)=>id.IndexContentId==source.Revision.IndexContentId&&id.Ordinal>=0&&
            id.MemberPath is not null&&id.MemberPath.StartsWith("dc-object/",StringComparison.Ordinal)&&!id.MemberPath.Contains('>');
    }

    public static bool IsCurrent(SceneSubtreePreviewPlan plan,RenderAssetSnapshot source,SourceRevision expected,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(plan);token.ThrowIfCancellationRequested();
        if(!ReferenceEquals(plan.Source,source)||plan.Revision!=expected)return false;
        try
        {
            var verified=Create(source,expected,plan.SelectedKey,plan.Position,plan.RotationDegrees,plan.Scale,token);
            return verified.SelectedWorld==plan.SelectedWorld&&verified.Delta==plan.Delta&&verified.InstancePath.SequenceEqual(plan.InstancePath)&&
                verified.Entries.Length==plan.Entries.Length&&verified.Entries.Zip(plan.Entries).All(pair=>Same(pair.First,pair.Second));
        }
        catch(InvalidDataException){return false;}
        catch(ArgumentException){return false;}
        catch(ObjectDisposedException){return false;}
        static bool Same(SceneSubtreePreviewEntry a,SceneSubtreePreviewEntry b)=>a.Key==b.Key&&a.GeometryKey==b.GeometryKey&&a.Entity==b.Entity&&a.Node==b.Node&&
            a.InstancePath.SequenceEqual(b.InstancePath)&&a.BeforeWorld==b.BeforeWorld&&a.AfterWorld==b.AfterWorld&&a.BeforeBounds==b.BeforeBounds&&a.AfterBounds==b.AfterBounds;
    }
    private static GeometryBounds TransformBounds(GeometryBounds bounds,Matrix4x4 delta)
    {
        var min=new Vector3(float.PositiveInfinity);var max=new Vector3(float.NegativeInfinity);
        for(int i=0;i<8;i++)
        {
            var p=new Vector3((i&1)==0?bounds.Minimum.X:bounds.Maximum.X,(i&2)==0?bounds.Minimum.Y:bounds.Maximum.Y,(i&4)==0?bounds.Minimum.Z:bounds.Maximum.Z);
            var value=Vector3.Transform(p,delta);
            if(!Finite(value))throw new ArgumentException("Nonfinite transformed source bounds.");
            min=Vector3.Min(min,value);max=Vector3.Max(max,value);
        }
        return new(min,max);
    }
    private static bool FiniteAffine(Matrix4x4 m)=>m.M14==0&&m.M24==0&&m.M34==0&&m.M44==1&&
        Finite(new(m.M11,m.M12,m.M13))&&Finite(new(m.M21,m.M22,m.M23))&&Finite(new(m.M31,m.M32,m.M33))&&
        Finite(m.Translation)&&float.IsFinite(m.GetDeterminant())&&m.GetDeterminant()!=0;
    private static bool ValidBounds(GeometryBounds b)=>Finite(b.Minimum)&&Finite(b.Maximum)&&b.Minimum.X<=b.Maximum.X&&b.Minimum.Y<=b.Maximum.Y&&b.Minimum.Z<=b.Maximum.Z;
    private static bool Finite(Vector3 v)=>float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z);
    private static bool Within(Vector3 v,float min,float max)=>v.X>=min&&v.X<=max&&v.Y>=min&&v.Y<=max&&v.Z>=min&&v.Z<=max;
}