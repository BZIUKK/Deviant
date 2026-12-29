using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Data;
using System.ComponentModel;
using System.Reflection;
using System.IO;
using Deviant.Archives;
using Deviant.Desktop;
using Deviant.Browser;
class Program
{
 [STAThread] static void Main(string[] args)
 {
  var app=new Application();var dispatcher=Dispatcher.CurrentDispatcher;int exit=1;
  app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml",UriKind.Absolute)});
  var theme=typeof(AnimationRecordView).Assembly.GetType("Deviant.Desktop.ThemePalette")!;
  void ApplyTheme(bool light){theme.GetMethod("Dispose",BindingFlags.Public|BindingFlags.Static)!.Invoke(null,null);theme.GetMethod("Initialize",BindingFlags.Public|BindingFlags.Static)!.Invoke(null,new object?[]{app,light});}
  dispatcher.BeginInvoke(async()=>{
   try {
    var snapshot=await new ArchiveReader().OpenAsync(args[0]);var budget=new AssetMemoryBudget();
    var view=new AnimationRecordView();await view.LoadAsync(snapshot,default,budget);
    var graph=view.GameplayGraph;
    await view.SelectResourceAsync(new(snapshot.IndexContentId,9161));
    if(view.CurrentDocument?.Value is null||((TabControl)view.FindName("InspectorTabs")).SelectedItem!=view.FindName("RawRecordsTab"))throw new Exception("Raw archive selection did not retain original record view.");
    ((TabControl)view.FindName("WorkspaceTabs")).SelectedItem=view.FindName("NamedGameplayTab");
    if(graph.GraphChoices.Count<40)throw new Exception("Graph chooser did not enumerate actual type15000 records.");
    await graph.LoadGraphAsync(4299);
    if(graph.VisibleRows.Count!=21||graph.VisibleRows.First(x=>x.RowIndex==0).Name!="STD_CYC"||graph.VisibleRows.First(x=>x.RowIndex==0).ClipId!=11510)throw new Exception("Actual Animations graph tab failed native name projection.");
    graph.Filter="IDLE03";
    if(graph.VisibleRows.Count!=2||graph.VisibleRows.Any(x=>x.Name!="IDLE03"))throw new Exception("Graph-name filter did not preserve multiple exact uses.");
    graph.Filter="12032";
    if(graph.VisibleRows.Count!=2||graph.VisibleRows.Any(x=>x.ClipId!=12032))throw new Exception("Clip ID filter did not retain both labels.");
    graph.Filter="";
    if(!graph.VisibleRows.Any(x=>x.DurationSeconds is >0&&x.Frames is >0&&x.TrackRows is >0))throw new Exception("No qualified duration/track detail showed.");
    var cancelled=graph.LoadGraphAsync(9176);graph.Cancel();await cancelled;await graph.WaitForIdleAsync();
    if(graph.VisibleRows.Count!=0||graph.IsProcessing)throw new Exception("Cancelled graph read published stale rows or failed to drain.");
    await graph.LoadGraphAsync(9171);
    if(graph.VisibleRows.Count!=421||graph.VisibleRows.First(x=>x.RowIndex==0).Name!="STD_COFFEECYC")throw new Exception("Graph replacement or name projection failed.");
    await graph.LoadGraphAsync(29095);
    var sortGrid=(DataGrid)graph.FindName("GraphRows");
    var sortView=CollectionViewSource.GetDefaultView(sortGrid.ItemsSource);
    sortView.SortDescriptions.Add(new SortDescription(nameof(GameplayAnimationGraphView.Row.Name),ListSortDirection.Descending));
    var chosen=graph.VisibleRows.Single(r=>r.Name=="TOWALK135R"&&r.ClipId==3718);
    sortGrid.SelectedItem=chosen;
    graph.Filter="TOWALK135R";
    var filteredView=CollectionViewSource.GetDefaultView(sortGrid.ItemsSource);
    if(filteredView.SortDescriptions.Count!=1||filteredView.SortDescriptions[0].Direction!=ListSortDirection.Descending||!ReferenceEquals(sortGrid.SelectedItem,chosen))throw new Exception("Sort or exact selected use was lost during filter.");
    var provenance=(TextBox)graph.FindName("Provenance");
    if(!provenance.Text.Contains("dc-object/75/2033/3718")||!provenance.Text.Contains("row 180"))throw new Exception("Selected use provenance no longer identifies the exact named member and graph row.");
    graph.Filter="";
    if(CollectionViewSource.GetDefaultView(sortGrid.ItemsSource).SortDescriptions.Count!=1||!ReferenceEquals(sortGrid.SelectedItem,chosen))throw new Exception("Sort or exact selected usage was lost while clearing filter.");
    graph.Filter="no-such-clip-qa";
    if(sortGrid.SelectedItem is not null||provenance.Text!="")throw new Exception("Excluded exact selection retained stale provenance.");
    graph.Filter="TOWALK135R";
    var known=graph.VisibleRows.Where(r=>r.ClipId==3718).ToArray();
    if(known.Length!=2||known.Any(r=>r.Evidence.Selector is not {ContainerOrdinal:29096,NativeId:3718,ExactMemberPath:"dc-object/75/2033/3718"}))throw new Exception("Named clip locator was not exact.");
    var grid=(DataGrid)graph.FindName("GraphRows");
    var sorted=CollectionViewSource.GetDefaultView(grid.ItemsSource);sorted.SortDescriptions.Clear();sorted.SortDescriptions.Add(new SortDescription(nameof(GameplayAnimationGraphView.Row.Name),ListSortDirection.Ascending));
    var first=sorted.Cast<GameplayAnimationGraphView.Row>().First();
    if(first.Name!=graph.VisibleRows.Select(r=>r.Name).OrderBy(n=>n,StringComparer.CurrentCulture).First())throw new Exception("Name sort failed.");
    var foreign=await GameplayAssignmentEvidence.ReadAsync(snapshot with{IndexContentId="foreign"},budget);
    if(foreign.Assignments.Count!=0||foreign.Warnings.Count!=1)throw new Exception("Foreign archive inherited live assignments.");
    var duplicateRows=snapshot.Records.ToArray();duplicateRows[0]=duplicateRows[0] with {Type=3,Id=141};
    var duplicate=await GameplayAssignmentEvidence.ReadAsync(snapshot with {Records=duplicateRows},budget);
    if(duplicate.Assignments.Count!=131||duplicate.Assignments.Any(a=>a.CatalogId==141)||duplicate.Warnings.Count!=1)throw new Exception("Ambiguous catalog was accepted or independently valid assignments lost.");
    var modifiedGraph=snapshot.Records.ToArray();modifiedGraph[9171]=modifiedGraph[9171] with {StoredSize=modifiedGraph[9171].StoredSize-1};
    var changed=await GameplayAssignmentEvidence.ReadAsync(snapshot with{Records=modifiedGraph},budget);
    if(changed.Assignments.Count!=100||changed.Assignments.Any(a=>a.GraphId==2)||changed.Warnings.Count!=1)throw new Exception("Modified graph source inherited evidence or independently valid assignments lost.");
    await graph.LoadVerifiedAssignmentsAsync();
    if(graph.VerifiedAssignments.Count!=133||graph.AssignedModels.Count!=82)throw new Exception("Actual assignment source validation failed: "+((TextBlock)graph.FindName("AssignmentStatus")).Text);
    if(graph.VerifiedAssignments.Count(a=>a.ObservedActive)!=79||graph.VerifiedAssignments.Count(a=>a.ArchetypeDeclared)!=116||
       graph.VerifiedAssignments.Count(a=>a.ObservedActive&&a.ArchetypeDeclared)!=62||
       graph.VerifiedAssignments.Select(a=>(a.Catalog,a.Database)).Distinct().Count()!=133)
        throw new Exception("Observed and declared links collapsed or duplicated.");
    var overlap=graph.VerifiedAssignments.Single(a=>a.CatalogId==141&&a.GraphId==2);
    var declaredOnly=graph.VerifiedAssignments.Single(a=>a.CatalogId==132&&a.GraphId==2);
    if(overlap.EvidenceLabel!="Observed active + archetype declared"||declaredOnly.ObservedActive||!declaredOnly.ArchetypeDeclared||
       declaredOnly.StoredHeadContext is not null||!declaredOnly.AssignmentLabel.Contains("Archetype declared"))
        throw new Exception("Separate exact evidence classes or unknown name fallback lost.");
    graph.SelectAssignmentEvidence(1);
    if(graph.AssignedModels.Count!=69||graph.GraphChoices.Count!=14||graph.GraphChoices.Any(c=>c.Id==40))
        throw new Exception("Observed-only evidence filter admitted archetype-only graph.");
    graph.SelectAssignmentEvidence(2);
    if(graph.AssignedModels.Count!=70||graph.GraphChoices.Count!=7||!graph.GraphChoices.Any(c=>c.Id==40))
        throw new Exception("Declared evidence filter omitted qualified archetype-only graph.");
    graph.SelectAssignedModels([declaredOnly.SourceRig]);
    if(!graph.GraphChoices.Select(c=>c.Id).Order().SequenceEqual(new uint[]{2,7}))
        throw new Exception("Declared model filter failed exact two graph assignments.");
    graph.SelectAssignedModels([]);
    await graph.LoadGraphAsync(29104);
    var declaredRow=graph.VisibleRows.First(r=>AssignedGameplayClipRequest.CanAttemptPlayback(r.Evidence));
    ((DataGrid)graph.FindName("GraphRows")).SelectedItem=declaredRow;
    var declaredChoices=(ComboBox)graph.FindName("ClipActionModel");
    if(declaredChoices.Items.Count!=4||declaredChoices.SelectedItem is not null||
       !declaredRow.Character.Contains("Archetype declared")||!provenance.Text.Contains("Archetype declared"))
        throw new Exception("Declared-only graph did not expose four explicit model choices and exact provenance.");
    declaredChoices.SelectedItem=declaredChoices.Items.Cast<GameplayAssignedModel>().Single(a=>a.CatalogId==108);
    if(graph.CurrentAssignedClipRequest is not {Model:{CatalogId:108,ObservedActive:false,ArchetypeDeclared:true},Selector.ExactMemberPath:not null} declaredRequest)
        throw new Exception("Explicit declared-only source choice was not exact.");
    var exactDeclared=await declaredRequest.RevalidateAsync(snapshot,budget);
    if(exactDeclared.Model!=declaredRequest.Model||exactDeclared.Clip!=declaredRequest.Clip||exactDeclared.RowIndex!=declaredRequest.RowIndex)
        throw new Exception("Declared-only exact source/clip preflight altered identity or proof class.");
    graph.SelectAssignmentEvidence(0);
    if(graph.AssignedModels.Count!=82||graph.GraphChoices.Count!=48||graph.VisibleRows.Count!=0)
        throw new Exception("All evidence reset retained stale selected row or narrowed graph filter.");
    var kara=graph.VerifiedAssignments.Single(a=>a.CatalogId==982&&a.GraphId==43);
    if(kara.GraphId!=43||kara.Graph.Ordinal!=145117||kara.SourceRig.MemberPath!="dc-object/242/2013/493"||
       !kara.ModelLabel.Contains("Kara MAID01")||!kara.ModelLabel.Contains("stored head context"))throw new Exception("Exact named source model assignment missing.");
    const string head="_CHA_:KARA_MAID01_HEAD_BS";
    string left=head+".L_EyeLid_BS",right=head+".R_EyeLid_BS";
    if(!GameplayAssignmentEvidence.ValidateHeadContextLabels([left,right,"UnknownNewMorph"],head)||
       GameplayAssignmentEvidence.ValidateHeadContextLabels(["Kara - Alias"],head)||
       GameplayAssignmentEvidence.ValidateHeadContextLabels([left],head)||
       GameplayAssignmentEvidence.ValidateHeadContextLabels([left,left,right],head)||
       GameplayAssignmentEvidence.ValidateHeadContextLabels([left,right,"_CHA_:KARA_MAID02_HEAD_BS.L_EyeLid_BS"],head))
        throw new Exception("Optional head-context validation accepted incomplete, ambiguous or alias-only data.");
    var sameLabelDifferentSource=kara with {SourceRig=kara.SourceRig with {Ordinal=kara.SourceRig.Ordinal+1}};
    if(GameplayAssignmentEvidence.DistinctSourceModels([kara,kara,sameLabelDifferentSource]).Count!=2)
        throw new Exception("Distinct model provenance collapsed under same display name.");
    var duplicateKaraRows=snapshot.Records.ToArray();duplicateKaraRows[0]=duplicateKaraRows[0] with {Type=3,Id=982};
    var dupeKara=await GameplayAssignmentEvidence.ReadAsync(snapshot with {Records=duplicateKaraRows},budget);
    if(dupeKara.Assignments.Count!=131||dupeKara.Assignments.Any(a=>a.CatalogId==982)||dupeKara.Warnings.Count!=1)
        throw new Exception("Named ambiguous catalog incorrectly accepted.");
    graph.SelectAssignedModels([kara.SourceRig]);if(!graph.GraphChoices.Select(c=>c.Ordinal).Order().SequenceEqual(new[]{145117L,158299L}))throw new Exception("Named source model did not filter exact graph.");
    await graph.LoadGraphAsync(145117);
    if(graph.VisibleRows.Count!=467||graph.VisibleRows.Any(r=>!r.Character.Contains("Kara MAID01")||r.Evidence.Selector is null))throw new Exception("Named model did not retain exact 467 graph clip references.");
    graph.Filter="Kara MAID01";if(graph.VisibleRows.Count!=467)throw new Exception("Named character filter did not match exact graph rows.");
    sortGrid.SelectedItem=graph.VisibleRows.First();if(!provenance.Text.Contains("dc-object/241/2130/201776")||!provenance.Text.Contains("9670506+37")||!provenance.Text.Contains("KARA_MAID01_HEAD_BS"))throw new Exception("Stored label source extents missing from provenance.");
    await graph.LoadGraphAsync(158299);
    if(graph.VisibleRows.Count!=1068||graph.VisibleRows.Any(r=>!r.Character.Contains("Kara MAID01")||r.Evidence.Selector is null)||
        graph.VisibleRows.Select(r=>r.Evidence.ClipIdentity).Distinct().Count()!=233)
        throw new Exception("Second observed graph lost exact named source assignment or clip references.");
    var walk=graph.VisibleRows.First(r=>r.Name=="TOWALK135R"&&r.ClipId==8928);
    if(walk.Evidence.Selector is not {ContainerOrdinal:158300,NativeId:8928,ExactMemberPath:"dc-object/61/2033/8928"})
        throw new Exception("Second named model graph did not preserve exact walk clip locator.");
    var fugi=graph.VerifiedAssignments.Single(a=>a.CatalogId==1606&&a.GraphId==43);
    if(fugi.SourceRig.MemberPath!="dc-object/194/2013/630"||fugi.SourceRig==kara.SourceRig||fugi.Catalog==kara.Catalog||fugi.StoredHeadContext is not {DisplayName:"Kara FUGI03",LeftExtent.Offset:6724541,RightExtent.Offset:6724586})throw new Exception("Distinct stored Kara source variant not preserved.");
    graph.SelectAssignedModels([kara.SourceRig,fugi.SourceRig]);await graph.LoadGraphAsync(145117);
    var sharedVariantRow=graph.VisibleRows.First(r=>AssignedGameplayClipRequest.CanAttemptPlayback(r.Evidence));sortGrid.SelectedItem=sharedVariantRow;
    var modelChooser=(ComboBox)graph.FindName("ClipActionModel");
    if(!sharedVariantRow.Character.Contains("Kara MAID01")||!sharedVariantRow.Character.Contains("Kara FUGI03")||modelChooser.Items.Count!=2||modelChooser.SelectedItem is not null||graph.CurrentAssignedClipRequest is not null)throw new Exception("Shared graph auto-selected or collapsed distinct Kara variants.");
    graph.SelectAssignedModels([fugi.SourceRig]);await graph.LoadGraphAsync(145117);sortGrid.SelectedItem=graph.VisibleRows.First(r=>AssignedGameplayClipRequest.CanAttemptPlayback(r.Evidence));
    if(graph.CurrentAssignedClipRequest is not {Model.CatalogId:1606,Model.SourceRig.MemberPath:"dc-object/194/2013/630"})throw new Exception("Explicit variant filter did not select exact distinct source rig.");
    var legacy=graph.VerifiedAssignments.Single(a=>a.CatalogId==1879&&a.GraphId==8);
    graph.SelectAssignedModels([legacy.SourceRig]);await graph.LoadGraphAsync(185938);
    if(graph.VisibleRows.Count!=203||graph.VisibleRows.Any(r=>!r.Character.Contains("Character 528 (catalog 1879)")||r.Evidence.ClipIdentity is null))throw new Exception("Older v29 assigned source graph did not retain exact names/model identity.");
    var partner=graph.VerifiedAssignments.Single(a=>a.CatalogId==593&&a.GraphId==57);
    graph.SelectAssignedModels([partner.SourceRig]);await graph.LoadGraphAsync(152432);
    if(graph.VisibleRows.Count!=218||graph.VisibleRows.Any(r=>!r.Character.Contains("Character 222 (catalog 593)")||r.Evidence.ClipIdentity is null))throw new Exception("Partners new assigned source graph not searchable.");
    var connor=graph.VerifiedAssignments.Single(a=>a.CatalogId==1551&&a.GraphId==34);
    var unnamed=graph.VerifiedAssignments.Single(a=>a.CatalogId==3149&&a.GraphId==62);
    if(connor.SourceRig.MemberPath!="dc-object/552/2013/429"||connor.StoredHeadContext is not {DisplayName:"Connor INT02"}||
       unnamed.SourceRig.MemberPath!="dc-object/14/2013/804"||unnamed.StoredHeadContext is not null||!unnamed.ModelLabel.Contains("catalog 3149"))
        throw new Exception("Exact second named source or unnamed source fallback failed.");
    var markus=graph.VerifiedAssignments.Single(a=>a.CatalogId==1050&&a.GraphId==69);
    if(markus.SourceRig.MemberPath!="dc-object/141/2013/618"||markus.StoredHeadContext is not {DisplayName:"Markus EXT02",LeftExtent.Offset:4990821,RightExtent.Offset:4990867})throw new Exception("Exact bulk stored protagonist name provenance failed.");
    graph.SelectAssignedModels([markus.SourceRig]);await graph.LoadGraphAsync(146963);
    if(graph.VisibleRows.Count!=454||graph.VisibleRows.Any(r=>!r.Character.Contains("Markus EXT02")||r.Evidence.ClipIdentity is null))throw new Exception("Bulk Markus graph did not retain exact named model and graph references.");
    graph.SelectAssignedModels([kara.SourceRig,connor.SourceRig]);
    if(!graph.GraphChoices.Select(c=>c.Ordinal).Order().SequenceEqual(new[]{139404L,145117L,158299L}))throw new Exception("Mixed named source filters did not preserve union.");
    await graph.LoadGraphAsync(139404);
    if(graph.VisibleRows.Count!=531||graph.VisibleRows.Any(r=>!r.Character.Contains("Connor INT02")||r.Evidence.Selector is null)||graph.VisibleRows.Select(r=>r.Evidence.ClipIdentity).Distinct().Count()!=160)
        throw new Exception("Connor exact graph row membership lost.");
    graph.Filter="Connor INT02";if(graph.VisibleRows.Count!=531)throw new Exception("Connor named model search failed.");
    sortGrid.SelectedItem=graph.VisibleRows.First();if(!provenance.Text.Contains("CONNOR_INT02_HEAD_BS")||!provenance.Text.Contains("14728063+38"))throw new Exception("Connor name provenance absent.");
    graph.SelectAssignedModels([unnamed.SourceRig]);await graph.LoadGraphAsync(4299);
    if(graph.VisibleRows.Count!=21||graph.VisibleRows.Any(r=>!r.Character.Contains("Character 804 (catalog 3149)")))throw new Exception("Unnamed qualified source graph lost ID fallback.");
    graph.SelectAssignedModels([]);
    var rig28=graph.VerifiedAssignments.First(a=>a.CatalogId==141).SourceRig;
    var rig203=graph.VerifiedAssignments.First(a=>a.CatalogId==300).SourceRig;
    graph.SelectAssignedModels([rig28]);if(!graph.GraphChoices.Select(c=>c.Ordinal).Order().SequenceEqual(new[]{9171L,29098L}))throw new Exception("One source model must retain both distinct observed graphs.");
    graph.SelectAssignedModels([rig28,rig203]);if(!graph.GraphChoices.Select(c=>c.Ordinal).Order().SequenceEqual(new[]{9171L,9176L,29098L}))throw new Exception("Multiple source models did not union graph choices.");
    await graph.LoadGraphAsync(9171);
    if(graph.VisibleRows.Count!=421||graph.VisibleRows.Any(r=>!r.Character.Contains("Character 28 (catalog 141)")||!r.Character.Contains("Character 273 (catalog 892)")))throw new Exception("Shared graph source models did not retain both independent observed assignments.");
    var assignedClip=graph.VisibleRows.First(r=>r.Evidence.Selector is not null);sortGrid.SelectedItem=assignedClip;
    if(!provenance.Text.Contains("dc-object/83/2013/28")||!provenance.Text.Contains("Dynamic rig identity not verified")||!provenance.Text.Contains(assignedClip.Evidence.ClipIdentity!.MemberPath!))throw new Exception("Assigned model and exact selected clip provenance not independent.");
    graph.Filter="Character 28";if(graph.VisibleRows.Count!=421)throw new Exception("Source model filter failed.");
    graph.SelectAssignedModels([]);var unknownOrdinal=graph.GraphChoices.First(c=>!graph.VerifiedAssignments.Any(a=>a.Graph.Ordinal==c.Ordinal)).Ordinal;await graph.LoadGraphAsync(unknownOrdinal);if(graph.VisibleRows.Count==0||graph.VisibleRows.Any(r=>r.Character!="Unknown"))throw new Exception("Unobserved graph acquired assignment.");
    using(var cancel=new CancellationTokenSource()){cancel.CancelAfter(10);await graph.LoadAllGraphsAsync(cancel.Token);if(graph.CurrentBulkIndex is not null||graph.IsBulkMode)throw new Exception("Cancelled partial bulk index was published.");}
    var bulkTimer=System.Diagnostics.Stopwatch.StartNew();
    graph.Filter="";await graph.LoadAllGraphsAsync();
    var bulk=graph.CurrentBulkIndex??throw new Exception("Bulk graph index not published: "+graph.ActivityStatus);
    Console.WriteLine($"Bulk source evidence: graphs={bulk.Graphs.Count}/{bulk.TotalGraphs}, namedRows={bulk.NamedRows}, exactRows={bulk.ExactRows}, distinctClips={bulk.UniqueClips}, unresolved={bulk.UnresolvedRows}, failures={bulk.Failures.Count}, elapsed={bulkTimer.Elapsed.TotalSeconds:F2}s, retainedBudget={budget.UsedBytes:N0}");
    var observedOrdinals=graph.VerifiedAssignments.Where(a=>a.ObservedActive).Select(a=>a.Graph.Ordinal).ToHashSet();
    var knownGraphs=bulk.Graphs.Values.Where(g=>observedOrdinals.Contains(g.Source.Ordinal)).ToArray();
    var unknownGraphs=bulk.Graphs.Values.Where(g=>!observedOrdinals.Contains(g.Source.Ordinal)).ToArray();
    Console.WriteLine($"Observed-graph coverage: knownGraphs={knownGraphs.Length}, knownRows={knownGraphs.Sum(g=>g.Rows.Count)}, knownClips={GameplayAnimationBulkIndex.CountUniqueClips(knownGraphs)}; unknownGraphs={unknownGraphs.Length}, unknownRows={unknownGraphs.Sum(g=>g.Rows.Count)}, unknownClips={GameplayAnimationBulkIndex.CountUniqueClips(unknownGraphs)}");
    if(knownGraphs.Length!=14||knownGraphs.Sum(g=>g.Rows.Count)!=6556||unknownGraphs.Length!=34||unknownGraphs.Sum(g=>g.Rows.Count)!=5584)throw new Exception("Bulk source graph assignment coverage counts changed.");
    var availableOrdinals=graph.VerifiedAssignments.Select(a=>a.Graph.Ordinal).ToHashSet();
    var available=bulk.Graphs.Values.Where(g=>availableOrdinals.Contains(g.Source.Ordinal)).ToArray();
    var noAssignment=bulk.Graphs.Values.Where(g=>!availableOrdinals.Contains(g.Source.Ordinal)).ToArray();
    if(available.Length!=15||noAssignment.Length!=33||!available.Any(g=>g.Source.Ordinal==29104))throw new Exception("Declared graph availability coverage failed.");
    Console.WriteLine($"Combined-graph coverage: known={available.Length} graphs/{available.Sum(g=>g.Rows.Count)} rows/{GameplayAnimationBulkIndex.CountUniqueClips(available)} unique clips; unknown={noAssignment.Length} graphs/{noAssignment.Sum(g=>g.Rows.Count)} rows/{GameplayAnimationBulkIndex.CountUniqueClips(noAssignment)} unique clips");
    if(bulk.Graphs[95831].FormatVersion!=33||bulk.Graphs[156822].FormatVersion!=29||bulk.Graphs[152428].FormatVersion!=30||bulk.Graphs[140732].FormatVersion!=32)throw new Exception("Older native graph versions absent in bulk search.");
    foreach(var failure in bulk.Failures)Console.WriteLine($"  unavailable graph {failure.Id}@{failure.Ordinal}: {failure.Diagnostic}");
    if(!graph.IsBulkMode||bulk.Graphs.Count!=48||bulk.NamedRows!=12140||bulk.UniqueClips!=5228||bulk.Failures.Count!=0||bulk.ExactRows!=bulk.Graphs.Values.Sum(g=>g.Rows.Count(r=>r.ClipIdentity is not null))||graph.VisibleRows.Any(r=>r.DurationSeconds is not null))throw new Exception("Bulk exact name coverage or deferred timing failed.");
    var duplicateNames=graph.VisibleRows.GroupBy(r=>r.Name).FirstOrDefault(g=>g.Select(r=>r.Evidence.ClipIdentity).Distinct().Count()>1);
    if(duplicateNames is null)throw new Exception("Bulk distinct members collapsed under same label.");
    graph.SelectAssignedModels([kara.SourceRig,connor.SourceRig]);
    if(!graph.IsBulkMode||!ReferenceEquals(graph.CurrentBulkIndex,bulk)||graph.VisibleRows.Count!=2066||graph.VisibleRows.Any(r=>r.GraphOrdinal is not (139404 or 145117 or 158299)))throw new Exception("Mixed named filters did not reuse exact all-graph index.");
    graph.Filter="TOWALKR_2";
    var connorBulk=graph.VisibleRows.First(r=>r.GraphOrdinal==139404&&r.ClipId==4479);
    sortGrid.SelectedItem=connorBulk;
    if(!provenance.Text.Contains("139404")||!provenance.Text.Contains("dc-object/39/2033/4479")||!((Button)graph.FindName("OpenSelectedGraph")).IsEnabled)throw new Exception("Exact bulk row provenance/selection missing.");
    await graph.OpenSelectedBulkGraphAsync();
    if(graph.IsBulkMode||sortGrid.SelectedItem is not GameplayAnimationGraphView.Row selected||selected.GraphOrdinal!=139404||selected.Evidence.ClipIdentity!=connorBulk.Evidence.ClipIdentity||selected.RowIndex!=connorBulk.RowIndex||selected.DurationSeconds is null)throw new Exception("Bulk handoff lost exact graph row or did not load timing.");
    await graph.LoadAllGraphsAsync();if(!ReferenceEquals(graph.CurrentBulkIndex,bulk)||!graph.IsBulkMode)throw new Exception("Archive-revision bulk cache was not reused.");
    graph.SelectAssignedModels([kara.SourceRig,connor.SourceRig,markus.SourceRig]);
    if(graph.VisibleRows.Count!=2520)throw new Exception("Three named protagonist bulk filter lost rows.");
    graph.SelectAssignedModels([]);
    if(graph.VisibleRows.Count!=bulk.NamedRows)throw new Exception("Clearing verified filter did not restore unknown rows.");
    if(args.Length>1){
      Directory.CreateDirectory(args[1]);
      foreach(bool light in new[]{true,false}){
        ApplyTheme(light);
        // New detached control after theme application, not a stale cached visual.
        var capture=new AnimationRecordView();await capture.LoadAsync(snapshot,default,budget);
        ((TabControl)capture.FindName("WorkspaceTabs")).SelectedItem=capture.FindName("NamedGameplayTab");
        await capture.GameplayGraph.LoadVerifiedAssignmentsAsync();
        ((Expander)capture.GameplayGraph.FindName("AssignmentExpander")).IsExpanded=true;
        var models=capture.GameplayGraph.VerifiedAssignments.Where(a=>a.CatalogId is 982 or 1551 or 1050).Select(a=>a.SourceRig).Distinct().ToArray();
        capture.GameplayGraph.SelectAssignedModels(models);
        await capture.GameplayGraph.LoadAllGraphsAsync();capture.GameplayGraph.Filter="TOWALK";
        var captureGrid=(DataGrid)capture.GameplayGraph.FindName("GraphRows");captureGrid.SelectedItem=capture.GameplayGraph.VisibleRows.First(r=>r.GraphOrdinal==139404&&r.ClipId==4479);
        CollectionViewSource.GetDefaultView(captureGrid.ItemsSource).SortDescriptions.Add(new SortDescription(nameof(GameplayAnimationGraphView.Row.Name),ListSortDirection.Ascending));
        capture.SetResourceReference(Control.BackgroundProperty,"WindowBackground");
        capture.Measure(new Size(1600,900));capture.Arrange(new Rect(0,0,1600,900));capture.UpdateLayout();
        await dispatcher.InvokeAsync(()=>{},DispatcherPriority.Render);
        var bmp=new RenderTargetBitmap(1600,900,96,96,PixelFormats.Pbgra32);bmp.Render(capture);
        var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));
        using(var file=File.Create(Path.Combine(args[1],light?"VerifiedAssignments-Light.png":"VerifiedAssignments-Dark.png")))enc.Save(file);
        capture.GameplayGraph.SelectAssignmentEvidence(2);
        var declaredModel=capture.GameplayGraph.VerifiedAssignments.Single(a=>a.CatalogId==108&&a.GraphId==40);
        capture.GameplayGraph.SelectAssignedModels([declaredModel.SourceRig]);
        await capture.GameplayGraph.LoadGraphAsync(29104);
        captureGrid.SelectedItem=capture.GameplayGraph.VisibleRows.First(r=>AssignedGameplayClipRequest.CanAttemptPlayback(r.Evidence));
        capture.Measure(new Size(1600,900));capture.Arrange(new Rect(0,0,1600,900));capture.UpdateLayout();
        await dispatcher.InvokeAsync(()=>{},DispatcherPriority.Render);
        var declaredBmp=new RenderTargetBitmap(1600,900,96,96,PixelFormats.Pbgra32);declaredBmp.Render(capture);
        var declaredEnc=new PngBitmapEncoder();declaredEnc.Frames.Add(BitmapFrame.Create(declaredBmp));
        using(var file=File.Create(Path.Combine(args[1],light?"DeclaredAssignments-Light.png":"DeclaredAssignments-Dark.png")))declaredEnc.Save(file);
        await capture.DisposeAsync();
      }
    }
    graph.SelectAssignedModels([kara.SourceRig]);await graph.LoadGraphAsync(158299);
    graph.AssignedClipProvider=(_,_,_)=>Task.FromException(new InvalidDataException("Unsupported exact source model layout."));
    sortGrid.SelectedItem=graph.VisibleRows.Single(r=>r.Name=="TOWALK135R"&&r.ClipId==8928);
    await graph.RunAssignedClipAsync(false);
    if(((Button)graph.FindName("PreviewAssignedClip")).IsEnabled||((Button)graph.FindName("ExportAssignedClip")).IsEnabled||
       !graph.AssignedClipStatus.Contains("Unsupported exact source model layout"))
        throw new Exception("A proven unsupported exact action did not disable its pairing with a diagnostic.");
    graph.AssignedClipProvider=null;
    await view.ClearAsync();if(graph.VisibleRows.Count!=0||graph.GraphChoices.Count!=0||graph.AssignedModels.Count!=0||graph.VerifiedAssignments.Count!=0)throw new Exception("Workspace clear retained graph data.");
    await view.DisposeAsync();if(budget.UsedBytes!=0)throw new Exception("Graph budget did not release.");
    Console.WriteLine("71 actual WPF Animations view checks passed (hidden; no window shown).");exit=0;
   }catch(Exception error){Console.Error.WriteLine(error);}finally{theme.GetMethod("Dispose",BindingFlags.Public|BindingFlags.Static)!.Invoke(null,null);app.Shutdown(exit);}
  });app.Run();Environment.ExitCode=exit;
 }
}
