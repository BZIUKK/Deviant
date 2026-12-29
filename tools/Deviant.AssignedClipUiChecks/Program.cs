using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Catalog;
using Deviant.Desktop;

internal static class Program
{
    [STAThread] static void Main(string[] args)
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source=new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml") });
        var theme=typeof(AudioWindow).Assembly.GetType("Deviant.Desktop.ThemePalette")!;
        void Theme(bool light)
        {
            theme.GetMethod("Dispose",BindingFlags.Public|BindingFlags.Static)!.Invoke(null,null);
            theme.GetMethod("Initialize",BindingFlags.Public|BindingFlags.Static)!.Invoke(null,new object?[]{app,light});
        }
        Theme(true);
        int exit=1,checks=0;
        void Assert(bool condition,string message)
        {if(!condition)throw new InvalidOperationException(message);Console.WriteLine("PASS "+message);checks++;}
        var dispatcher=Dispatcher.CurrentDispatcher;
        dispatcher.BeginInvoke(async()=>{
            AudioWindow? window=null;CacheManager? cache=null;
            using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(8));
            var token=limit.Token;
            try
            {
                var output=Path.GetFullPath(args[1]);
                if(Directory.Exists(output))throw new InvalidOperationException("Choose a fresh isolated output directory.");
                Directory.CreateDirectory(output);
                cache=new CacheManager(Path.Combine(output,"settings"),new CacheSettings(Path.Combine(output,"cache"),4L*1024*1024*1024,1){AssetMemoryMiB=2048,AnimatedBackground=false});
                window=new AudioWindow(cache,new AliasStore(Path.Combine(output,"library")));
                await window.OpenArchiveAsync(args[0],token);
                Assert(window.IsWorkspaceValidated,"actual archive admission");
                await window.OpenHomeViewAsync("animation",token);
                var graph=window.AnimationBrowser.GameplayGraph;
                var grid=(DataGrid)graph.FindName("GraphRows");
                var choose=(ComboBox)graph.FindName("ClipActionModel");
                var preview=(Button)graph.FindName("PreviewAssignedClip");
                var export=(Button)graph.FindName("ExportAssignedClip");
                await graph.LoadVerifiedAssignmentsAsync(token);
                await graph.LoadGraphAsync(graph.GraphChoices.First(c=>!graph.VerifiedAssignments.Any(a=>a.Graph.Ordinal==c.Ordinal)).Ordinal,token);
                grid.SelectedItem=graph.VisibleRows.First(r=>AssignedGameplayClipRequest.CanAttemptPlayback(r.Evidence));
                Assert(!preview.IsEnabled&&!export.IsEnabled&&graph.AssignedClipStatus.Contains("No verified source model"),"unknown graph actions disabled with reason");
                await graph.LoadGraphAsync(9171,token);grid.SelectedItem=graph.VisibleRows.First();
                Assert(choose.Items.Count==33&&choose.SelectedItem is null&&!preview.IsEnabled&&!export.IsEnabled,"shared graph requires explicit source model choice");
                choose.SelectedItem=choose.Items.Cast<GameplayAssignedModel>().Single(a=>a.CatalogId==892);
                Assert(preview.IsEnabled&&graph.CurrentAssignedClipRequest is {} shared&&shared.Model.CatalogId==892,"shared graph explicit model exact");
                graph.SelectAssignedModels([]);
                await graph.LoadGraphAsync(158299,token);
                var walk=graph.VisibleRows.Single(r=>r.Name=="TOWALK135R"&&r.ClipId==8928);
                grid.SelectedItem=walk;
                Assert(preview.IsEnabled&&export.IsEnabled&&graph.CurrentAssignedClipRequest is {Model.CatalogId:982,StoredGraphLabel:"TOWALK135R",Selector.ExactMemberPath:"dc-object/61/2033/8928"},"exact named Kara clip action ready");
                var request=graph.CurrentAssignedClipRequest!;
                Assert(!AssignedGameplayClipRequest.CanAttemptPlayback(walk.Evidence with{DurationSeconds=null})&&!AssignedGameplayClipRequest.CanAttemptPlayback(walk.Evidence with{DurationSeconds=float.PositiveInfinity}),"unsupported timing disables exact action admission");
                Assert(request.ExportFileLabel=="Kara MAID01 - TOWALK135R","suggested exported filename retains exact model and selected stored label");
                var labels=graph.VisibleRows.GroupBy(r=>r.Evidence.ClipIdentity).First(g=>g.Select(r=>r.Name).Distinct().Count()>1).DistinctBy(r=>r.Name).Take(2).ToArray();
                grid.SelectedItem=labels[0];var exactA=graph.CurrentAssignedClipRequest;
                grid.SelectedItem=labels[1];var exactB=graph.CurrentAssignedClipRequest;
                Assert(exactA is not null&&exactB is not null&&exactA.Clip==exactB.Clip&&exactA.StoredGraphLabel!=exactB.StoredGraphLabel&&exactA.RowIndex!=exactB.RowIndex,
                    "multiple stored labels for same exact clip retain individual row identity");
                grid.SelectedItem=walk;
                try{await (request with {StoredGraphLabel="wrong"}).RevalidateAsync(window.CurrentSession!.Snapshot,new AssetMemoryBudget(),token);throw new Exception("Wrong stored label accepted");}
                catch(InvalidDataException){Assert(true,"wrong selected label rejected");}
                foreach(bool light in new[]{true,false})
                {
                    Theme(light);
                    // Detached actual control, not a mock: lay out only after exact rows are filtered.
                    var capture=new AnimationRecordView();var captureBudget=new AssetMemoryBudget();
                    await capture.LoadAsync(window.CurrentSession!.Snapshot,token,captureBudget);
                    ((TabControl)capture.FindName("WorkspaceTabs")).SelectedItem=capture.FindName("NamedGameplayTab");
                    var cg=capture.GameplayGraph;cg.AssignedClipProvider=graph.AssignedClipProvider;
                    await cg.LoadVerifiedAssignmentsAsync(token);var kara=cg.VerifiedAssignments.First(a=>a.CatalogId==982).SourceRig;
                    cg.SelectAssignedModels([kara]);((Expander)cg.FindName("AssignmentExpander")).IsExpanded=true;
                    await cg.LoadGraphAsync(158299,token);cg.Filter="TOWALK135R";
                    ((DataGrid)cg.FindName("GraphRows")).SelectedItem=cg.VisibleRows.Single(r=>r.ClipId==8928&&r.Name=="TOWALK135R");
                    capture.SetResourceReference(Control.BackgroundProperty,"WindowBackground");
                    capture.Measure(new Size(1600,900));capture.Arrange(new Rect(0,0,1600,900));capture.UpdateLayout();
                    await dispatcher.InvokeAsync(()=>{},DispatcherPriority.Render);
                    var bmp=new RenderTargetBitmap(1600,900,96,96,PixelFormats.Pbgra32);bmp.Render(capture);
                    var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));using var file=File.Create(Path.Combine(output,light?"AssignedActions-Light.png":"AssignedActions-Dark.png"));enc.Save(file);
                    await capture.DisposeAsync();Assert(captureBudget.UsedBytes==0,"theme capture releases its asset budget");
                }
                var stale=graph.RunAssignedClipAsync(false,token);grid.SelectedItem=null;await stale;await graph.WaitForIdleAsync();
                Assert(!window.ModelBrowser.HasAnimation&&!preview.IsEnabled&&graph.CurrentAssignedClipRequest is null,"stale row cancellation cannot open preview");
                grid.SelectedItem=walk;
                preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await graph.WaitForIdleAsync();
                Console.WriteLine("Named-preview status: "+graph.AssignedClipStatus+" | "+window.CharactersBrowser.ActivityStatus);
                var model=window.ModelBrowser;
                Assert(model.HasAnimation&&window.CharactersBrowser.SelectedIdentity==request.Model.SourceRig&&window.CharactersBrowser.ModelBinding?.CatalogIdentity==request.Model.Catalog,"actual named clip action opens exact Characters rig/catalog");
                var name=(TextBlock)model.FindName("ModelAnimationName");
                Assert(name.Text.Contains("TOWALK135R")&&name.Text.Contains("Kara MAID01"),"actual preview retains selected graph label and model variant");
                var tab=(TabItem)model.FindName("ModelAnimationTab");
                Assert(tab.IsSelected,"animation controls selected");
                await model.RestoreAnimationPlayheadAsync(.9);
                Assert(model.PauseAnimationForExport()>.8,"actual playback seeks selected clip");
                var poseSequence=(ulong)typeof(AssetViewport).GetField("poseSequence",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(model.Viewport)!;
                Assert(poseSequence>=2,"actual model viewport consumes multiple pose frames");
                var pathPicker=typeof(AudioWindow).GetProperty("CharacterFbxPathPicker",BindingFlags.Instance|BindingFlags.NonPublic)!;
                Assert(((Button)window.CharactersBrowser.FindName("ExportFbxButton")).IsEnabled,"preview enables existing animated FBX path");
                await window.OpenHomeViewAsync("animation",token);
                await graph.LoadGraphAsync(158299,token);grid.SelectedItem=graph.VisibleRows.Single(r=>r.Name=="TOWALK135R"&&r.ClipId==8928);
                pathPicker.SetValue(window,(Func<string?>)(()=>null));export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await graph.WaitForIdleAsync();
                Assert(graph.AssignedClipStatus.Contains("cancelled")&&model.HasAnimation,"direct export save-dialog cancellation preserves valid preview");
                Assert(((Button)window.CharactersBrowser.FindName("ExportFbxButton")).IsEnabled,"cancel leaves export enabled");
                await window.OpenHomeViewAsync("animation",token);
                await graph.LoadGraphAsync(158299,token);grid.SelectedItem=graph.VisibleRows.Single(r=>r.Name=="TOWALK135R"&&r.ClipId==8928);
                var cancelPath=Path.Combine(output,"cancelled-Kara.fbx");
                pathPicker.SetValue(window,(Func<string?>)(()=>cancelPath));
                var cancelTask=graph.RunAssignedClipAsync(true,token);
                var deadline=System.Diagnostics.Stopwatch.StartNew();
                while(!cancelTask.IsCompleted&&(!window.CharactersBrowser.IsExporting||model.HasAnimation)&&deadline.Elapsed<TimeSpan.FromSeconds(60))
                    await Task.Delay(25,token);
                Assert(!cancelTask.IsCompleted&&window.CharactersBrowser.IsExporting,"actual direct animated export in flight");
                var getActivity=typeof(AudioWindow).GetMethod("GetWorkspaceActivity",BindingFlags.Instance|BindingFlags.NonPublic)!;
                Assert(getActivity.Invoke(window,null) is WorkspaceActivityProgress {IsActive:true},"workspace processing active during named export");
                ((Button)window.CharactersBrowser.FindName("CancelExportButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await cancelTask;await graph.WaitForIdleAsync();
                Assert(!File.Exists(cancelPath)&&graph.AssignedClipStatus.Contains("cancelled")&&model.HasAnimation,"actual in-flight export cancellation restores exact preview without file");
                Assert(getActivity.Invoke(window,null) is WorkspaceActivityProgress {IsActive:false},"workspace processing settled after cancel");
                await window.OpenHomeViewAsync("animation",token);
                await graph.LoadGraphAsync(158299,token);grid.SelectedItem=graph.VisibleRows.Single(r=>r.Name=="TOWALK135R"&&r.ClipId==8928);
                var path=Path.Combine(output,"Kara-TOWALK135R.fbx");
                pathPicker.SetValue(window,(Func<string?>)(()=>path));
                export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await graph.WaitForIdleAsync();
                Console.WriteLine("Export status: "+graph.AssignedClipStatus);
                Assert(File.Exists(path)&&new FileInfo(path).Length>1_000_000&&graph.AssignedClipStatus.Contains("complete"),"actual named animated FBX action produced file");
                Assert(model.HasAnimation&&((Button)window.CharactersBrowser.FindName("ExportFbxButton")).IsEnabled,"export restores paused exact preview and export button");
                Assert(((TextBlock)model.FindName("ModelAnimationName")).Text.Contains("TOWALK135R"),"restored preview retains exact selected name");
                Assert(getActivity.Invoke(window,null) is WorkspaceActivityProgress {IsActive:false},"workspace processing settled after export");
                await window.OpenHomeViewAsync("animation",token);
                var connor=graph.VerifiedAssignments.Single(a=>a.CatalogId==1551);
                graph.SelectAssignedModels([connor.SourceRig]);await graph.LoadGraphAsync(139404,token);
                grid.SelectedItem=graph.VisibleRows.First(r=>r.Name=="TOWALKR_2"&&r.ClipId==4479);
                Assert(graph.CurrentAssignedClipRequest is {Model.CatalogId:1551,StoredGraphLabel:"TOWALKR_2",Selector.ExactMemberPath:"dc-object/39/2033/4479"},"exact named Connor source action");
                var connorRequest=graph.CurrentAssignedClipRequest!;
                preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await graph.WaitForIdleAsync();
                Console.WriteLine("Connor preview: "+graph.AssignedClipStatus+" | "+window.CharactersBrowser.ActivityStatus);
                Assert(model.HasAnimation&&window.CharactersBrowser.SelectedIdentity==connorRequest.Model.SourceRig&&window.CharactersBrowser.ModelBinding?.CatalogIdentity==connorRequest.Model.Catalog,"Connor actual preview uses exact distinct source rig and catalog");
                Assert(((TextBlock)model.FindName("ModelAnimationName")).Text.Contains("Connor INT02")&&((TextBlock)model.FindName("ModelAnimationName")).Text.Contains("TOWALKR_2"),"Connor preview exact model and graph name");
                await model.RestoreAnimationPlayheadAsync(.85);Assert(model.PauseAnimationForExport()>.8,"Connor viewport consumes a real animation playhead");
                await window.OpenHomeViewAsync("animation",token);
                await graph.LoadGraphAsync(139404,token);grid.SelectedItem=graph.VisibleRows.First(r=>r.Name=="TOWALKR_2"&&r.ClipId==4479);
                var connorPath=Path.Combine(output,"Connor-TOWALKR_2.fbx");pathPicker.SetValue(window,(Func<string?>)(()=>connorPath));
                export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await graph.WaitForIdleAsync();
                Console.WriteLine("Connor export: "+graph.AssignedClipStatus);
                Assert(File.Exists(connorPath)&&new FileInfo(connorPath).Length>1_000_000&&graph.AssignedClipStatus.Contains("complete"),"actual named Connor animated FBX produced file");
                Assert(model.HasAnimation&&((TextBlock)model.FindName("ModelAnimationName")).Text.Contains("Connor INT02")&&getActivity.Invoke(window,null) is WorkspaceActivityProgress {IsActive:false},"Connor preview restored and processing settled");
                Console.WriteLine($"{checks} actual WPF named action checks passed.");exit=0;
            }
            catch(Exception error){Console.Error.WriteLine(error);}
            finally
            {
                try
                {
                    if(window is not null)
                    {
                        var budget=(AssetMemoryBudget)typeof(AudioWindow).GetField("renderMemoryBudget",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;
                        var closed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        window.Closed+=(_,_)=>closed.TrySetResult();
                        window.Close();await closed.Task.WaitAsync(TimeSpan.FromSeconds(45));
                        if(exit==0)
                        {
                            var stage=(string)typeof(AudioWindow).GetProperty("CloseStage",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;
                            Assert(stage=="Closed"&&budget.UsedBytes==0,"actual workspace close drains asset budget without errors");
                        }
                    }
                }
                catch(Exception closeError){Console.Error.WriteLine(closeError);exit=1;}
                finally{cache?.Dispose();}
                theme.GetMethod("Dispose",BindingFlags.Public|BindingFlags.Static)!.Invoke(null,null);app.Shutdown(exit);
            }
        });
        app.Run();Environment.ExitCode=exit;
    }
}
