using System.Diagnostics;
using System.Globalization;
using Deviant.Assets;

namespace Deviant.Browser;

/// <summary>Bounded immutable filter from existing exact authored declarations. Numeric typed
/// prefix/terminal pairs only; this is a capture preference, never a scene placement proof.
/// All matching native occurrences are still independently validated and duplicates retained.</summary>
public sealed class SceneAuthoredCaptureManifest
{
    public const int MaximumPrefixes=128,MaximumTerminals=256;
    private sealed class Prefix
    {
        internal Dictionary<uint,Prefix> Children {get;}=[];
        internal HashSet<uint> Terminals {get;}=[];
    }
    private readonly Prefix root;
    private SceneAuthoredCaptureManifest(ResourceIdentity scene,SourceRevision revision,Prefix root,int prefixes,int terminals,bool partial)
    {SceneOwner=scene;Revision=revision;this.root=root;PrefixCount=prefixes;TerminalCount=terminals;Partial=partial;}
    public ResourceIdentity SceneOwner{get;}
    public SourceRevision Revision{get;}
    public int PrefixCount{get;}
    public int TerminalCount{get;}
    public bool Partial{get;}
    public bool MatchesSource(ResourceIdentity scene,SourceRevision revision)=>SceneOwner==scene&&Revision==revision;

    /// <summary>Build only from retained, independently qualified current registry links.</summary>
    public static SceneAuthoredCaptureManifest? Create(IReadOnlyList<SceneScriptGameObjectLink> links,ResourceIdentity scene,
        SourceRevision revision,CancellationToken token=default,int maximumPrefixes=MaximumPrefixes,int maximumTerminals=MaximumTerminals)
    {
        token.ThrowIfCancellationRequested();
        if(maximumPrefixes is <1 or >MaximumPrefixes||maximumTerminals is <1 or >MaximumTerminals)
            throw new ArgumentOutOfRangeException(nameof(maximumPrefixes));
        if(scene.MemberPath is not null||scene.IndexContentId!=revision.IndexContentId)return null;
        var root=new Prefix();int prefixCount=0,terminalCount=0,visited=0;bool partial=false;
        var watch=Stopwatch.StartNew();
        foreach(var link in links)
        {
            token.ThrowIfCancellationRequested();
            if(visited++>=SceneStoredTargetCensusReader.MaximumReferences||watch.Elapsed>TimeSpan.FromMilliseconds(300))
            {partial=true;break;}
            if(!SceneStoredTargetCensusReader.TryAuthoredCapturePath(link,scene,revision,out var authored))continue;
            var ancestors=authored!.Entries.Skip(1).Reverse().Select(e=>e.Id).ToArray();
            var terminal=authored.Entries[0].Id;
            var cursor=root;int known=0;
            while(known<ancestors.Length&&cursor.Children.TryGetValue(ancestors[known],out var found)){cursor=found;known++;}
            if(known==ancestors.Length&&cursor.Terminals.Contains(terminal))continue;
            if(ancestors.Length-known>maximumPrefixes-prefixCount||terminalCount>=maximumTerminals)
            {partial=true;continue;}
            for(int i=known;i<ancestors.Length;i++){var added=new Prefix();cursor.Children.Add(ancestors[i],added);cursor=added;prefixCount++;}
            if(cursor.Terminals.Add(terminal))terminalCount++;
        }
        token.ThrowIfCancellationRequested();
        return terminalCount==0?null:new(scene,revision,root,prefixCount,terminalCount,partial);
    }

    public bool IncludesPrefix(IReadOnlyList<ResourceIdentity> instancePath)=>Find(instancePath) is not null;
    public bool IncludesTerminal(IReadOnlyList<ResourceIdentity> instancePath,uint type,uint id)=>
        type==2064&&id!=0&&Find(instancePath)?.Terminals.Contains(id)==true;
    private Prefix? Find(IReadOnlyList<ResourceIdentity> path)
    {
        if(path.Count is <1 or >SceneCatalogOccurrenceLedger.MaximumDepth||path[0].Ordinal!=SceneOwner.Ordinal)return null;
        var cursor=root;
        foreach(var identity in path)
        {
            if(identity.IndexContentId!=Revision.IndexContentId||!TryInstanceId(identity.MemberPath,out var nativeId)||
                !cursor.Children.TryGetValue(nativeId,out var next))return null;
            cursor=next;
        }
        return cursor;
    }
    private static bool TryInstanceId(string? path,out uint id)
    {
        id=0;if(path is null||!path.StartsWith("dc-object/",StringComparison.Ordinal))return false;
        var rest=path.AsSpan(10);int slash=rest.IndexOf('/');
        if(slash<1||!uint.TryParse(rest[..slash],NumberStyles.None,CultureInfo.InvariantCulture,out _))return false;
        rest=rest[(slash+1)..];slash=rest.IndexOf('/');
        return slash>0&&uint.TryParse(rest[..slash],NumberStyles.None,CultureInfo.InvariantCulture,out var type)&&type==2207&&
            uint.TryParse(rest[(slash+1)..],NumberStyles.None,CultureInfo.InvariantCulture,out id)&&id!=0;
    }
}
