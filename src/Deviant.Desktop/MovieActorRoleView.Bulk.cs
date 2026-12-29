using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;

namespace Deviant.Desktop;

public partial class MovieActorRoleView
{
    public const int BulkPageSize=250;
    public sealed record BulkRow(CinematicActionReference Evidence,IReadOnlyList<CinematicObservedStart> Starts)
    {
        public string ActionName=>Evidence.StoredActionName??"Unknown";
        public string RoleName=>Evidence.RoleName;
        public uint ClipId=>Evidence.RawClip.Id;
        public long? ClipOrdinal=>Evidence.Clip?.Ordinal;
        public long ScriptOrdinal=>Evidence.Script.Ordinal;
        public int ActionOffset=>Evidence.ActionStart;
        public string RelativeTo=>Evidence.RelativeRole?.StoredName??(Evidence.Keys.Secondary==0?"None":"Unknown");
        public string Character=>Evidence.StoredItems.Count==0?"Unresolved":string.Join("; ",Evidence.StoredItems.Select(i=>$"{i.Target.StoredObjectLabel} · catalog {i.Target.CatalogId} ({i.Target.Kind})"));
        public CinematicRigCompatibility? RigCompatibility{get;init;}
        public string RigKeyLabel=>RigCompatibility is not {} r?"Not checked":r.Status switch{CinematicRigKeyStatus.PrimaryKeysMatch=>$"{r.NonRootKeys} primary nonroot keys match",CinematicRigKeyStatus.MissingOrAmbiguousRigKeys=>$"{r.MissingKeys} missing / {r.AmbiguousKeys} ambiguous",_=>r.Status.ToString()};
        public CinematicRegistryRoleEvidence? Registry{get;init;}
        public string RegistryLabel=>Registry is null?"Not indexed":Registry.HasStoredCharacterCatalog?$"{Registry.DeclarationLabel??"(unnamed)"} - authored 3:{Registry.StoredCharacterCatalog!.CatalogId} (container {Registry.Model?.Container?.Ordinal.ToString()??"unresolved"})":Registry.Status==Deviant.Formats.Narrative.GameObjectRegistryStatus.Unique?$"{Registry.DeclarationLabel??"(unnamed)"} - model unresolved":Registry.Status.ToString();
        public string EvidenceLabel=>(Evidence.ClipFrame.Qualified?"Exact framed clip":"Clip frame unresolved")+
            (Starts.Any(s=>s.UniqueInPriorDependencyScope)?"; observed start (scope match)":"")+
            (Starts.Any(s=>!s.UniqueInPriorDependencyScope)?"; ambiguous start candidate":"");
    }
    private MovieCinematicBulkIndex? bulkIndex;
    private bool bulkMode;
    private CinematicActionReference[] matches=[];
    private BulkRow[] pageRows=[];
    private int page;
    private AssetMemoryBudget.Reservation? matchMemory,pageMemory;
    public MovieCinematicBulkIndex? CurrentCinematicIndex=>bulkIndex;
    public IReadOnlyList<BulkRow> VisibleBulkRows=>pageRows;
    public int BulkMatchingCount=>matches.Length;
    public int BulkPage=>page;
    public bool IsBulkMode=>bulkMode;

    public async Task LoadBulkAsync(CancellationToken token=default)
    {
        Cancel();ClearRows();var source=snapshot;var memory=budget;if(source is null||memory is null)return;
        scopeClip=null;updating=true;
        try{OtherUses.IsChecked=false;OtherUses.IsEnabled=false;Filter="";ScriptOrdinals.Text="";BulkEvidenceFilter.SelectedIndex=0;BulkSort.SelectedIndex=0;BulkDescending.IsChecked=false;}
        finally{updating=false;}
        if(bulkIndex is {} existing)
        {
            try{existing.EnsureCurrent(source);ShowBulk();return;}
            catch(ArchiveException){existing.Dispose();bulkIndex=null;ReleaseRegistryRoles();}
        }
        var own=cancellation=CancellationTokenSource.CreateLinkedTokenSource(token);var current=generation;
        RoleStatus.Text="Reading bounded cinematic dependency candidates.";UpdateButtons();
        var progress=new Progress<CinematicIndexProgress>(p=>{if(current==generation)RoleStatus.Text=$"Indexing {p.Visited:N0}/{p.Total:N0} script candidates; {p.CompleteActions:N0} complete actions; {p.NamedRoles:N0} named roles. Script bytes {p.ScriptBytes:N0}; clip header bytes {p.ClipHeaderBytes:N0}.";});
        var work=Task.Run(()=>MovieCinematicBulkIndex.ReadAsync(source,memory,progress,own.Token),own.Token);
        active.Add(work);MovieCinematicBulkIndex? candidate=null;
        try
        {
            candidate=await work;own.Token.ThrowIfCancellationRequested();if(current!=generation||!ReferenceEquals(snapshot,source))return;
            bulkIndex=candidate;candidate=null;ShowBulk();
        }
        catch(OperationCanceledException){if(current==generation)RoleStatus.Text="Cinematic indexing cancelled. No partial index published.";}
        catch(Exception error){if(current==generation)RoleStatus.Text=$"Cinematic indexing unavailable: {error.Message}";}
        finally{candidate?.Dispose();active.Remove(work);if(current==generation){cancellation=null;UpdateButtons();}own.Dispose();}
    }
    private void ShowBulk()
    {
        if(bulkIndex is null)return;
        bulkMode=true;BulkControls.Visibility=Visibility.Visible;BulkPages.Visibility=Visibility.Visible;
        StoredActionColumn.Visibility=Visibility.Visible;CinematicEvidenceColumn.Visibility=Visibility.Visible;RegistryRoleColumn.Visibility=Visibility.Visible;RigKeyColumn.Visibility=Visibility.Visible;RoleRows.CanUserSortColumns=false;
        RefreshBulk();
    }
    private void ClearBulkPage()
    {
        bulkMode=false;matches=[];pageRows=[];page=0;matchMemory?.Dispose();matchMemory=null;pageMemory?.Dispose();pageMemory=null;
        if(BulkControls is null)return;
        BulkControls.Visibility=Visibility.Collapsed;BulkPages.Visibility=Visibility.Collapsed;
        StoredActionColumn.Visibility=Visibility.Collapsed;CinematicEvidenceColumn.Visibility=Visibility.Collapsed;RegistryRoleColumn.Visibility=Visibility.Collapsed;RigKeyColumn.Visibility=Visibility.Collapsed;RoleRows.CanUserSortColumns=true;
    }
    public void SelectBulkEvidence(int filter)
    {
        if(filter is <0 or >14)throw new ArgumentOutOfRangeException(nameof(filter));
        BulkEvidenceFilter.SelectedIndex=filter;
    }
    public void SelectBulkSort(int sort,bool descending=false)
    {
        if(sort is <0 or >3)throw new ArgumentOutOfRangeException(nameof(sort));
        updating=true;try{BulkSort.SelectedIndex=sort;BulkDescending.IsChecked=descending;}finally{updating=false;}
        if(bulkMode)RefreshBulk();
    }
    private void RefreshBulk()
    {
        if(!bulkMode||bulkIndex is not {} index||snapshot is not {} source||budget is not {} memory)return;
        try
        {
            index.EnsureCurrent(source);
            if(registryRoleIndex is {} registry){try{registry.EnsureCurrent(source);}catch(ArchiveException){ReleaseRegistryRoles();}}
            var prior=(RoleRows.SelectedItem as BulkRow)?.Evidence;var term=Filter.Trim();
            bool TextMatch(CinematicActionReference r)=>term.Length==0||(r.StoredActionName?.Contains(term,StringComparison.OrdinalIgnoreCase)??false)||
                r.RoleName.Contains(term,StringComparison.OrdinalIgnoreCase)||RegistryMatches(registryRoleIndex?.ForAction(r),term)||r.StoredItems.Any(i=>i.Target.StoredObjectLabel.Contains(term,StringComparison.OrdinalIgnoreCase)||i.Target.CatalogId.ToString(CultureInfo.InvariantCulture).Contains(term,StringComparison.OrdinalIgnoreCase))||(r.RelativeRole?.StoredName.Contains(term,StringComparison.OrdinalIgnoreCase)??false)||
                (r.ParentRole?.StoredName.Contains(term,StringComparison.OrdinalIgnoreCase)??false)||r.RawClip.Id.ToString(CultureInfo.InvariantCulture).Contains(term,StringComparison.OrdinalIgnoreCase)||
                (r.Clip?.Ordinal.ToString(CultureInfo.InvariantCulture).Contains(term,StringComparison.OrdinalIgnoreCase)??false)||
                r.Script.Ordinal.ToString(CultureInfo.InvariantCulture).Contains(term,StringComparison.OrdinalIgnoreCase);
            bool EvidenceMatch(CinematicActionReference r)=>BulkEvidenceFilter.SelectedIndex switch{
                1=>r.PrimaryRole is not null,2=>r.PrimaryRole is null,3=>r.ClipFrame.Qualified,4=>!r.ClipFrame.Qualified,
                5=>index.ObservedStarts(r).Any(s=>s.UniqueInPriorDependencyScope),
                6=>index.ObservedStarts(r).Any(s=>!s.UniqueInPriorDependencyScope),7=>r.StoredItems.Count>0,8=>r.StoredItems.Any(i=>i.Target.Kind==Deviant.Formats.Narrative.MovieStoredObjectTargetKind.Fallback),9=>r.StoredItems.Any(i=>i.Target.Kind==Deviant.Formats.Narrative.MovieStoredObjectTargetKind.Direct),10=>registryRoleIndex?.ForAction(r)?.HasStoredCharacterCatalog==true,11=>registryRoleIndex?.ForAction(r)?.Status==Deviant.Formats.Narrative.GameObjectRegistryStatus.Unique,12=>RigResult(r)?.Status==CinematicRigKeyStatus.PrimaryKeysMatch,13=>RigResult(r)?.Status==CinematicRigKeyStatus.MissingOrAmbiguousRigKeys,14=>RigResult(r) is {} k&&k.Status is not(CinematicRigKeyStatus.PrimaryKeysMatch or CinematicRigKeyStatus.MissingOrAmbiguousRigKeys),_=>true};
            var filtered=index.Rows.Where(r=>TextMatch(r)&&EvidenceMatch(r));
            var desc=BulkDescending.IsChecked==true;
            IOrderedEnumerable<CinematicActionReference> sorted=BulkSort.SelectedIndex switch
            {
                1=>desc?filtered.OrderByDescending(r=>r.StoredActionName,StringComparer.OrdinalIgnoreCase):filtered.OrderBy(r=>r.StoredActionName,StringComparer.OrdinalIgnoreCase),
                2=>desc?filtered.OrderByDescending(r=>r.RoleName,StringComparer.OrdinalIgnoreCase):filtered.OrderBy(r=>r.RoleName,StringComparer.OrdinalIgnoreCase),
                3=>desc?filtered.OrderByDescending(r=>r.RawClip.Id):filtered.OrderBy(r=>r.RawClip.Id),
                _=>desc?filtered.OrderByDescending(r=>r.Script.Ordinal):filtered.OrderBy(r=>r.Script.Ordinal)
            };
            using var sorting=memory.Reserve(checked(4096L+index.Rows.Count*40L),"cinematic result filter/sort scratch");
            var newMatches=sorted.ThenBy(r=>r.Script.Ordinal).ThenBy(r=>r.ActionStart).ToArray();
            var reserve=memory.Reserve(checked(4096L+newMatches.LongLength*8L),"cinematic matched row references");
            matchMemory?.Dispose();matchMemory=reserve;matches=newMatches;
            var selected=prior is null?-1:Array.IndexOf(matches,prior);
            page=selected>=0?selected/BulkPageSize:0;ShowBulkPage(prior);
        }
        catch(Exception ex){RoleStatus.Text=$"Cinematic results unavailable: {ex.Message}";ClearRows();}
    }
    public void ChangeBulkPage(int requested)
    {
        if(!bulkMode||bulkIndex is null||snapshot is null)return;
        try{bulkIndex.EnsureCurrent(snapshot);}catch(ArchiveException ex){RoleStatus.Text=ex.Message;ClearRows();return;}
        int last=Math.Max(0,(matches.Length-1)/BulkPageSize);page=Math.Clamp(requested,0,last);ShowBulkPage(null);
    }
    private void ShowBulkPage(CinematicActionReference? prior)
    {
        if(bulkIndex is not {} index||budget is not {} memory)return;
        var newRows=matches.Skip(page*BulkPageSize).Take(BulkPageSize).Select(r=>new BulkRow(r,index.ObservedStarts(r)){Registry=registryRoleIndex?.ForAction(r),RigCompatibility=RigResult(r)}).ToArray();
        var reserve=memory.Reserve(checked(4096L+newRows.Length*256L),"cinematic page rows");
        pageMemory?.Dispose();pageMemory=reserve;pageRows=newRows;RoleRows.ItemsSource=pageRows;
        RoleRows.SelectedItem=prior is null?null:pageRows.FirstOrDefault(r=>ReferenceEquals(r.Evidence,prior));
        int pages=Math.Max(1,(matches.Length+BulkPageSize-1)/BulkPageSize);
        BulkPageLabel.Text=$"Page {page+1:N0}/{pages:N0}";BulkPrevious.IsEnabled=page>0;BulkNext.IsEnabled=page+1<pages;
        RoleStatus.Text=$"{matches.Length:N0} matching actions; {index.Rows.Count:N0} complete frames across {index.QualifiedScripts:N0}/{index.VisitedScripts:N0} visited scripts ({index.Scope.Candidates.Count:N0} candidates). "+
            $"{index.KnownRoleRows:N0} named role rows, {index.FramedClipRows:N0} exact framed references to {index.DistinctExactClips:N0} distinct archive clips; "+
            $"{index.RejectedActions:N0} rejected frame candidates, {index.VisitedScripts-index.QualifiedScripts:N0} scripts without qualified actions. {index.StoredItemLinks:N0} stored item/catalog links across {index.StoredItemCatalogs:N0} catalog IDs; runtime model selection unresolved."+(registryRoleIndex is {} ri?$" {ri.Roles.Count:N0} registry-role keys; {ri.Roles.Where(r=>r.HasStoredCharacterCatalog).Sum(r=>r.Actions):N0} actions with authored character catalog. {ri.AuthoredPathsRetained:N0} distinct typed authored paths retained{(ri.AuthoredPathsPartial?" (partial)":"")}.":" Character catalog resolution is opt-in.")+RigSummary()+
            (index.LimitDiagnostic is {} limit?" Partial index: "+limit:"")+(matches.Length==0?" No matching qualified action in this scope.":"");
        UpdateButtons();
    }
    private void ShowBulkProvenance(BulkRow row)
    {
        var a=row.Evidence;var target=a.PrimaryRole?.NestedKey;var context=target?.Context;
        string ctx=context is null?"Unknown":context.Status switch
        {
            Deviant.Formats.Narrative.MovieAliasTargetContextStatus.Text=>$"Text \"{context.StoredText}\" (identifier {context.Identifier?.ToString("X16")??"unknown"})",
            Deviant.Formats.Narrative.MovieAliasTargetContextStatus.Numeric=>$"Numeric 0x{context.Identifier:X16}",
            _=>context.Status.ToString()
        };
        RoleProvenance.Text=$"Stored action name: {row.ActionName} (not original clip filename)\nScript archive {a.Script.Ordinal}, SHA-256 {a.ScriptSha256}\nAction [{a.ActionStart}, {a.ActionEnd}), SHA-256 {a.ActionSha256}\n"+
            $"Entity 0x{a.Keys.Primary:X16}: {a.RoleName} ({a.PrimaryRoleStatus})\nRelativeTo 0x{a.Keys.Secondary:X16}: {row.RelativeTo}\nParentEntity 0x{a.Keys.ParentEntity:X16}: {a.ParentRole?.StoredName??(a.Keys.ParentEntity==0?"None":"Unknown")}\n"+
            (target?.Key is {} oid?$"Alias target ObjectId 0x{oid:X16}; Context {ctx}\n":"Alias target unresolved.\n")+
            $"Typed clip {a.RawClip.Type}:{a.RawClip.Id}; exact archive {a.Clip?.Ordinal.ToString()??"Unknown"}; {a.ClipFrame.Diagnostic}\n"+
            (a.AuxiliaryGraph is {} graph?$"Exact auxiliary graph reference archive {graph.Ordinal}; not assignment of every graph clip.\n":"")+
            (row.Starts.Count>0?string.Join("\n",row.Starts.Select(s=>$"Native action initialization observation {s.ObservationOrdinal}: "+(s.UniqueInPriorDependencyScope?"one source extent in prior dependency scope":"one of "+s.CandidateCount+" repeated candidate extents; exact played extent unresolved")))+"\n":"No independent observed action-start evidence.\n")+
            RegistryProvenance(row.Registry)+ "\n"+RigProvenance(row.RigCompatibility)+"\n"+
            (a.StoredItems.Count==0?"No actual character/prop model, source rig, per-frame playback, or rendered deformation claim.":string.Join("\n\n",a.StoredItems.Select(ItemProvenance)));
    }
    private static string ItemProvenance(CinematicStoredItemLink i)=>
        $"Stored {i.Target.Kind} object target (not observed runtime selection): {i.Target.StoredObjectLabel}\n"+
        $"Object Guid 0x{i.Target.ObjectGuid:X16}, stored byte {i.Target.ObjectGuidOffset}; alias ObjectId byte {i.Target.AliasTargetOffset}; explicit {i.Target.Context.Status} Context 0, byte {i.Target.Context.ValueOffset}.\n"+
        $"Typed Catalog 3:{i.Target.CatalogId}, bytes {i.Target.CatalogTypeOffset}/{i.Target.CatalogIdOffset}, archive {i.Model.Catalog.Ordinal}; SHA-256 {i.Model.CatalogSha256??"unknown"}.\n"+
        $"Container archive {i.Model.Container?.Ordinal.ToString()??"unknown"}, catalog entry {i.Model.CatalogEntry?.ToString()??"unknown"}; standalone NODE {i.Model.NodeCount?.ToString()??"unknown"}, SKELETON {i.Model.SkeletonCount?.ToString()??"unknown"}, NODEAR {i.Model.NodeArrayCount?.ToString()??"unknown"}, mesh data {i.Model.MeshDataCount?.ToString()??"unknown"}. {i.Model.Diagnostic}\n"+
        $"Track table count {i.Tracks.TrackCount?.ToString()??"unknown"}; {i.Tracks.Diagnostic}\n"+
        (i.MatchingTrackNodes.Count>0?"Exact nonroot track-key / NODE Word172+176 correspondence: "+string.Join(", ",i.MatchingTrackNodes.Select(n=>$"{n.Identity.MemberPath} 0x{n.Word172:X8}"))+"; not runtime application proof.\n":"")+
        i.PlaybackDiagnostic;
    private async void IndexAll_Click(object sender,RoutedEventArgs e)=>await LoadBulkAsync();
    private void BulkFilterChanged(object sender,RoutedEventArgs e){if(!updating&&bulkMode)RefreshBulk();}
    private void BulkPrevious_Click(object sender,RoutedEventArgs e)=>ChangeBulkPage(page-1);
    private void BulkNext_Click(object sender,RoutedEventArgs e)=>ChangeBulkPage(page+1);
}
