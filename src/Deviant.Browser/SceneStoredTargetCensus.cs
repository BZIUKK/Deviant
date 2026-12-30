using System.Diagnostics;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Narrative;

namespace Deviant.Browser;

/// <summary>Counts distinct exact stored declarations, not aliases or inferred runtime entities.
/// A missing current scene witness is explicitly unknown; partial totals cover only checked references.</summary>
public sealed record SceneStoredTargetCensus(int ReferenceCount,int CheckedReferences,int DistinctDeclarations,
    int AuthoredTargets,int NoAuthoredPath,int Malformed,int Ambiguous,int UnqualifiedReferences,
    int? VerifiedTargets,int UnsupportedTargets,bool Partial,string? Notice=null,bool ManifestPartial=false)
{
    public string DisplayText
    {
        get
        {
            if(Notice is not null)return $"{ReferenceCount:N0} stored script references. {Notice}";
            var scope=Partial?$" (partial check: {CheckedReferences:N0}/{ReferenceCount:N0} references, {DistinctDeclarations:N0} declarations classified)":"";
            var verified=VerifiedTargets is int count
                ? $" {count:N0} verified in this loaded view; {AuthoredTargets-count:N0} unverified."
                : " Loaded-view verification unavailable.";
            var uncertain=(UnqualifiedReferences>0?$" {UnqualifiedReferences:N0} unqualified references.":"")+
                (Malformed+Ambiguous>0?$" {Malformed+Ambiguous:N0} malformed or ambiguous declarations.":"")+
                (UnsupportedTargets>0?$" {UnsupportedTargets:N0} unsupported authored targets.":"");
            return $"{ReferenceCount:N0} stored script references. {AuthoredTargets:N0} distinct known authored targets{scope}."+verified+uncertain+
                (ManifestPartial?" Authored capture manifest partial.":"")+
                " Select a script to find its cutscenes. Runtime activation and actor placement unverified.";
        }
    }
}

/// <summary>Pure bounded reduction of an existing registry/scene view. No source opens,
/// archive scans, scene loading, mesh access, or role placement inference.</summary>
public static class SceneStoredTargetCensusReader
{
    public const int MaximumTargets=4096,MaximumReferences=20_000;
    private static readonly TimeSpan MaximumElapsed=TimeSpan.FromSeconds(3);
    private sealed record Key(ResourceIdentity Group,SourceRevision Revision,ulong ChildGuid,ResourceIdentity Catalog,uint CatalogId,
        ResourceIdentity Scene,ulong MeshGuid);
    private sealed record Candidate(SceneScriptGameObjectLink Link,bool Conflict=false);

    /// <summary>The caller already owns the retained registry and validates its current source
    /// before and after this task. Resident metadata stamps are checked once for the entire census.</summary>
    public static SceneStoredTargetCensus ReadCurrent(IReadOnlyList<SceneScriptGameObjectLink> links,SceneLoadedSection section,
        ArchiveSnapshot snapshot,RenderAssetSnapshot? resident,AssetMemoryBudget budget,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(section.Result.Value is not {} scene||section.Result.Revision!=scene.Revision||
            new SourceRevision(snapshot.IndexContentId,snapshot.PhysicalSourceStamp)!=scene.Revision)
            return Unavailable(links.Count,"Stored target check unavailable for this source revision.");
        try
        {
            using var scratch=budget.Reserve(checked(64L*1024+Math.Min(links.Count,MaximumTargets)*1024L),"stored script target census scratch");
            bool Current()=>resident?.CatalogOccurrenceEvidence is {} evidence&&!evidence.Capped&&!evidence.AuthoredTerminalsCapped&&
                SceneLinkedCutsceneContext.HasCurrentEvidence(snapshot,resident,scene.SourceContainer,scene.Revision);
            var current=Current();
            var result=Analyze(links,scene.SourceContainer,scene.Revision,current?resident!.CatalogOccurrenceEvidence:null,
                current?resident!.SourceExtents:null,token:token);
            token.ThrowIfCancellationRequested();
            return current&&!Current()?result with {VerifiedTargets=null}:result;
        }
        catch(ArchiveException error) when(error.Code=="AssetMemoryLimit")
        {return Unavailable(links.Count,"Stored target check unavailable within the current memory budget.");}
    }

    /// <summary>Reduce already source-current declarations and optional settled evidence. For UI
    /// use ReadCurrent, which validates resident stamps and charges the scratch workload.</summary>
    public static SceneStoredTargetCensus Analyze(IReadOnlyList<SceneScriptGameObjectLink> links,ResourceIdentity scene,
        SourceRevision revision,SettledSceneCatalogEvidence? evidence=null,IReadOnlyList<SourceExtent>? verifiedExtents=null,
        int maximumTargets=MaximumTargets,int maximumReferences=MaximumReferences,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(maximumTargets is <1 or >MaximumTargets||maximumReferences is <1 or >MaximumReferences)
            throw new ArgumentOutOfRangeException(nameof(maximumTargets));
        if(scene.IndexContentId!=revision.IndexContentId||scene.MemberPath is not null)
            return Unavailable(links.Count,"Stored target check unavailable for this source revision.");
        bool observed=evidence is {} current&&current.SceneOwner==scene&&current.Revision==revision&&!current.Capped&&
            !current.AuthoredTerminalsCapped&&verifiedExtents is not null;
        var candidates=new Dictionary<Key,Candidate>();var watch=Stopwatch.StartNew();
        int checkedReferences=0,unqualified=0;
        foreach(var link in links)
        {
            token.ThrowIfCancellationRequested();
            if(checkedReferences>=maximumReferences||watch.Elapsed>MaximumElapsed)break;
            if(!TryKey(link,scene,revision,out var key)){checkedReferences++;unqualified++;continue;}
            if(candidates.TryGetValue(key!,out var prior))
            {
                // Repeated script aliases are not additional placements. Conflicting source
                // declarations under the same identity are ambiguous, never first-wins.
                if(!prior.Conflict&&!SameDeclaration(prior.Link,link))candidates[key!]=prior with{Conflict=true};
                checkedReferences++;continue;
            }
            if(candidates.Count>=maximumTargets)break;
            candidates.Add(key!,new(link));checkedReferences++;
        }
        int distinct=0,authored=0,absent=0,malformed=0,ambiguous=0,verified=0,unsupported=0;
        foreach(var candidate in candidates.Values)
        {
            token.ThrowIfCancellationRequested();
            if(watch.Elapsed>MaximumElapsed)break;
            distinct++;
            if(candidate.Conflict){ambiguous++;continue;}
            var link=candidate.Link;var child=link.Declaration!;
            switch(child.AuthoredPathStatus)
            {
                case GameObjectAuthoredPathStatus.Absent:absent++;continue;
                case GameObjectAuthoredPathStatus.Malformed:malformed++;continue;
                case GameObjectAuthoredPathStatus.Ambiguous:ambiguous++;continue;
            }
            if(child.AuthoredPathStatus!=GameObjectAuthoredPathStatus.Qualified||child.AuthoredPath is not {} path)
            {malformed++;continue;}
            authored++;
            if(path.Entries.Count<2||path.Entries[0].Type!=2064||path.Entries.Skip(1).Any(e=>e.Type!=2207))
            {unsupported++;continue;}
            if(!observed)continue;
            var result=SceneAuthoredPathProjection.Project(link,evidence!,token);
            if(result.Receipt is {} receipt&&receipt.TerminalExtents.All(verifiedExtents!.Contains))verified++;
        }
        token.ThrowIfCancellationRequested();
        return new(links.Count,checkedReferences,distinct,authored,absent,malformed,ambiguous,unqualified,
            observed?verified:null,unsupported,checkedReferences!=links.Count||distinct!=candidates.Count,ManifestPartial:observed&&evidence!.ManifestPartial);
    }

    internal static bool TryAuthoredCapturePath(SceneScriptGameObjectLink link,ResourceIdentity scene,SourceRevision revision,
        out GameObjectAuthoredPath? authored)
    {
        authored=null;
        if(!TryKey(link,scene,revision,out _)||link.Group is not {Complete:true} group||link.RootDeclaration is not {} mesh||
            SceneAuthoredPathProjection.ResolveLinkedMeshGroup(link,revision,out _,out _)!=SceneAuthoredPathStatus.QualifiedObservedPath||link.Declaration is not {AuthoredPathStatus:GameObjectAuthoredPathStatus.Qualified,AuthoredPath:{} path}||
            path.Context.Identifier!=0||path.Context.ValueOffset is null||
            !(path.Context.Status==MovieAliasTargetContextStatus.Numeric||path.Context.Status==MovieAliasTargetContextStatus.Text&&path.Context.StoredText=="")||
            path.Entries.Count is <2 or >GameObjectRegistryReader.MaximumAuthoredPathEntries||
            path.Entries[0].Type!=2064||path.Entries[0].Id==0||path.Entries.Skip(1).Any(e=>e.Type!=2207||e.Id==0)||
            path.Entries.Select(e=>e.Guid).Distinct().Count()!=path.Entries.Count||
            path.MeshGuidExtent.Length!=8||!WithinGroup(path.MeshGuidExtent)||!WithinGroup(path.ArrayExtent)||
            path.Entries.Any(e=>e.Guid==0||e.GuidExtent.Length!=8||e.TypeExtent.Length is not(1 or 2 or 4 or 8)||
                e.IdExtent.Length is not(1 or 2 or 4 or 8)||!WithinGroup(e.GuidExtent)||!WithinGroup(e.TypeExtent)||!WithinGroup(e.IdExtent)))return false;
        authored=path;return true;
        bool WithinGroup(DecodedExtent extent)=>extent.Container==group.Identity&&extent.Offset>=27&&extent.Length>0&&extent.Offset<=group.Source.Length-extent.Length;
    }
    private static bool TryKey(SceneScriptGameObjectLink link,ResourceIdentity scene,SourceRevision revision,out Key? key)
    {
        key=null;
        if(link.RegistryStatus!=GameObjectRegistryStatus.Unique||link.Revision!=revision||link.Group is not {} group||
            group.Revision!=revision||group.Identity.IndexContentId!=revision.IndexContentId||group.Identity.MemberPath is not null||
            link.Declaration is not {} child||child.GroupIdentity!=group.Identity||child.Guid==0||
            link.Root is not {} root||root.Scene!=scene||root.Catalog.IndexContentId!=revision.IndexContentId||root.Catalog.MemberPath is not null||
            link.RootDeclaration is not {} mesh||mesh.Guid==0||mesh.Catalog?.CatalogId!=root.CatalogId||
            link.Alias.NestedKey is not {Status:MovieAliasNestedKeyStatus.Unique,Key:{} id,Context:{} context}||id!=child.Guid||
            context.Identifier!=0||context.ValueOffset is null||!(context.Status==MovieAliasTargetContextStatus.Numeric||
                context.Status==MovieAliasTargetContextStatus.Text&&context.StoredText=="")||
            !group.Objects.Contains(child)||child.AuthoredPath is {} path&&path.MeshGuid!=mesh.Guid)return false;
        key=new(group.Identity,revision,child.Guid,root.Catalog,root.CatalogId,root.Scene,mesh.Guid);return true;
    }
    private static bool SameDeclaration(SceneScriptGameObjectLink a,SceneScriptGameObjectLink b)=>
        a.Group?.Source==b.Group?.Source&&a.Declaration==b.Declaration&&a.RootDeclaration==b.RootDeclaration&&a.Root==b.Root&&
        a.TargetRegistryResolution==b.TargetRegistryResolution&&a.MeshRegistryResolution==b.MeshRegistryResolution;
    private static SceneStoredTargetCensus Unavailable(int count,string reason)=>new(count,0,0,0,0,0,0,0,null,0,true,reason);
}
