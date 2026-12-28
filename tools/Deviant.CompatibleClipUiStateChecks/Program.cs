using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Desktop;
internal static class Program
{
    [STAThread] private static int Main()
    {
        var app=new App();app.InitializeComponent();
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var view=new CharactersView();
        var rev=new SourceRevision("fixture-index","fixture-revision");
        var id=new ResourceIdentity(rev.IndexContentId,100,"dc-object/2/2013/6");
        var cat=new ResourceIdentity(rev.IndexContentId,99);
        var container=new ResourceIdentity(rev.IndexContentId,100);
        var mesh=new ResourceIdentity(rev.IndexContentId,100,"dc-object/1/2130/7");
        var desc=new AssetDescriptor(id,rev,"character-model","Example rig",null,AssetAvailability.Available,AssetCompleteness.Complete,AssetCapabilities.Preview|AssetCapabilities.Fbx,[],[]);
        var extent=new DecodedExtent(container,0,1);
        var lod=new CharacterMeshLodBinding(0,1,new(IdentifierNamespace.Native,"7",container,2130),new(ReferenceStatus.Unique,[mesh]),mesh,0,1,"Example skin",new(mesh,0),extent,extent,extent,null);
        var binding=new CharacterModelBindingResult(id,cat,container,rev,2013,6,0,0,null,null,new(ReferenceStatus.Unique,[container]),[],[],[lod],new(15,1,0,[],false,extent),null);
        view.PreviewProvider=(_,_)=>Task.CompletedTask;
        view.PoseImportProvider=(_,_,_,_)=>Task.CompletedTask;
        view.CompatibleClipProvider=(_,_,_,_)=>Task.CompletedTask;
        int exportCalls=0; view.ExportProvider=(_,_,_,_)=>{exportCalls++;return Task.CompletedTask;};
        view.SetEntries([desc],rev);view.SelectResource(id);view.SetModelBinding(binding);
        var export=(Button)view.FindName("ExportFbxButton");var queue=(Button)view.FindName("QueueModel");
        var previewMethod=typeof(CharactersView).GetMethod("PreviewSelectedWithProviderAsync",BindingFlags.Instance|BindingFlags.NonPublic)!;
        Task Begin(Func<AssetDescriptor,CancellationToken,Task> provider)=>(Task)previewMethod.Invoke(view,[CancellationToken.None,provider])!;
        static void Assert(bool value,string message){if(!value)throw new InvalidOperationException(message);Console.WriteLine("PASS "+message);}
        static void Drain(Task t){if(!t.IsCompleted){var frame=new DispatcherFrame();t.ContinueWith(_=>Dispatcher.CurrentDispatcher.BeginInvoke((Action)(()=>frame.Continue=false)),TaskScheduler.FromCurrentSynchronizationContext());Dispatcher.PushFrame(frame);}t.GetAwaiter().GetResult();}
        Assert(export.Visibility==Visibility.Visible&&export.IsEnabled,"eligible export begins enabled");
        var startExport=typeof(CharactersView).GetMethod("StartExport",BindingFlags.Instance|BindingFlags.NonPublic)!; var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task=Begin(async(_,_)=>{view.SetCompatibleClipExportState(true);await ready.Task;});
        Assert(!export.IsEnabled&&!queue.IsEnabled,"preview in flight blocks export and queue");
        startExport.Invoke(view,null);Assert(exportCalls==0,"direct export request during preview is rejected"); ready.SetResult();Drain(task);
        Assert(export.IsEnabled&&queue.IsEnabled,"preview completion enables export and queue");
        Assert((string)export.Content=="Export animated FBX","animated button retains explicit label");startExport.Invoke(view,null);Assert(exportCalls==1,"direct export request after preview is accepted");
        // A sampling delegate that completes synchronously otherwise monopolizes the dispatcher.
        var sampling=typeof(AudioWindow).GetMethod("RunCompatibleClipSamplingAsync",BindingFlags.Static|BindingFlags.NonPublic)!.MakeGenericMethod(typeof(int));
        var cancelButton=(Button)view.FindName("CancelExportButton");
        var uiThread=Environment.CurrentManagedThreadId;
        var dispatcher=Dispatcher.CurrentDispatcher;
        int active=0; bool clickedWhileSampling=false,cancelObserved=false,sampledOffDispatcher=false;
        var finished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        view.ExportProvider=async(_,_,_,ct)=>{
            try
            {
                Func<CancellationToken,Task<int>> cpuWork=token=>{
                    sampledOffDispatcher=Environment.CurrentManagedThreadId!=uiThread;
                    Volatile.Write(ref active,1);
                    dispatcher.BeginInvoke(DispatcherPriority.Input,(Action)(()=>{
                        clickedWhileSampling=Volatile.Read(ref active)!=0;
                        cancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }));
                    var deadline=System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        while(!token.IsCancellationRequested&&deadline.Elapsed<TimeSpan.FromSeconds(5))
                            Thread.Sleep(1);
                        cancelObserved=token.IsCancellationRequested;
                        token.ThrowIfCancellationRequested();
                        return Task.FromResult(1);
                    }
                    finally {Volatile.Write(ref active,0);}
                };
                await (Task<int>)sampling.Invoke(null,[cpuWork,ct])!;
            }
            catch(OperationCanceledException) {throw;}
            catch(TargetInvocationException ex) when(ex.InnerException is OperationCanceledException) {throw new OperationCanceledException(ct);}
            finally {finished.TrySetResult();}
        };
        startExport.Invoke(view,null);
        Drain(finished.Task);
        // Drain pending dispatcher input even for the broken synchronous implementation.
        Drain(dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle).Task);
        Assert(sampledOffDispatcher,"compatible FBX sampling starts off dispatcher");
        Assert(clickedWhileSampling&&cancelObserved,"real Cancel button signals the same token during sampling");
        Assert(export.IsEnabled&&queue.IsEnabled,"cancelled export drains and restores valid selection");
        Assert(((TextBlock)view.FindName("ExportStatus")).Text=="Export cancelled.","cancelled export reports cancellation");

        var cancelled=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        task=Begin(async(_,ct)=>{view.RefreshExportAvailability();await cancelled.Task;ct.ThrowIfCancellationRequested();});
        view.CancelPreview();Assert(!export.IsEnabled&&!queue.IsEnabled,"cancelled preview remains gated until drained");
        cancelled.SetResult();Drain(task);Assert(export.IsEnabled&&queue.IsEnabled,"drained cancellation restores valid selection");
        var stale=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        task=Begin(async(_,ct)=>{view.RefreshExportAvailability();await stale.Task;ct.ThrowIfCancellationRequested();});
        view.ResetModelBinding();stale.SetResult();Drain(task);Assert(!export.IsEnabled&&export.Visibility==Visibility.Collapsed,"stale preview cannot enable unsupported selection");
        Console.WriteLine("All UI-state checks passed");return 0;
    }
}
