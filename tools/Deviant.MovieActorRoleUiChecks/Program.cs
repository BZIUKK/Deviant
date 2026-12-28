using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using System.ComponentModel;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Desktop;
class Program
{
 [STAThread] static void Main(string[] args){
  var app=new Application();int exit=1;var dispatcher=Dispatcher.CurrentDispatcher;
  app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml",UriKind.Absolute)});
  dispatcher.BeginInvoke(async()=>{try{
   var snapshot=await new ArchiveReader().OpenAsync(args[0]);var budget=new AssetMemoryBudget();var view=new AnimationRecordView();await view.LoadAsync(snapshot,default,budget);
   var roles=view.ScriptRoles;
   await roles.LoadScriptsAsync([9187,234473,238087,320161]);
   if(roles.VisibleRows.Count!=25||roles.VisibleRows.Any(r=>r.Character!="Unresolved"))throw new Exception("Actual scoped role data or ownership distinction failed.");
   roles.Filter="16272";var shared=roles.VisibleRows.ToArray();
   if(shared.Length!=2||!shared.Select(r=>r.RoleName).ToHashSet().SetEquals(new[]{"FinalNPCShared_ManAnd05 - Alias","FinalNPCShared_WomAnd05 - Alias"})||shared.Any(r=>r.ClipOrdinal!=44785))throw new Exception("Exact shared clip role filter failed.");
   var grid=(DataGrid)roles.FindName("RoleRows");var collection=CollectionViewSource.GetDefaultView(grid.ItemsSource);collection.SortDescriptions.Add(new SortDescription(nameof(MovieActorRoleView.Row.RoleName),ListSortDirection.Descending));
   var chosen=roles.VisibleRows.Single(r=>r.RoleName.Contains("WomAnd05"));grid.SelectedItem=chosen;
   if(args.Length>1){
    ((TabControl)view.FindName("InspectorTabs")).SelectedItem=view.FindName("ScriptRoleTab");
    ((Expander)roles.FindName("RoleProvenanceExpander")).IsExpanded=true;
    view.SetResourceReference(Control.BackgroundProperty,"WindowBackground");view.Measure(new Size(1600,900));view.Arrange(new Rect(0,0,1600,900));view.UpdateLayout();await dispatcher.InvokeAsync(()=>{},DispatcherPriority.Render);
    var bmp=new RenderTargetBitmap(1600,900,96,96,PixelFormats.Pbgra32);bmp.Render(view);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));using var file=File.Create(args[1]);encoder.Save(file);
   }
   roles.Filter="";
   if(!ReferenceEquals(grid.SelectedItem,chosen)||CollectionViewSource.GetDefaultView(grid.ItemsSource).SortDescriptions.Count!=1||roles.SelectedClipIdentity!=new ResourceIdentity(snapshot.IndexContentId,44785))throw new Exception("Exact row selection/sort did not survive filter clear.");
   await roles.OpenSelectedClipAsync();if(view.SelectedIdentity!=new ResourceIdentity(snapshot.IndexContentId,44785)||view.CurrentDocument?.Value is null)throw new Exception("Open exact clip record did not select actual archive identity.");
   roles.Filter="Kara - Alias";if(roles.VisibleRows.Select(r=>r.ClipOrdinal).Distinct().Count()<3||roles.VisibleRows.Select(r=>r.ScriptOrdinal).Distinct().Count()!=2)throw new Exception("Same stored role label across distinct clip/script identities was collapsed.");
   roles.Filter="no-such-script-role-qa";if(roles.VisibleRows.Count!=0||roles.SelectedClipIdentity is not null||!(roles.StatusText.Contains("no matching",StringComparison.OrdinalIgnoreCase)))throw new Exception("No-match state fabricated role or stale selection.");
   await roles.LoadScriptsAsync([-1]);if(roles.VisibleRows.Count!=0||!roles.StatusText.Contains("unknown",StringComparison.OrdinalIgnoreCase))throw new Exception("Unqualified scope concealed unknown state.");
   await view.SelectResourceAsync(new(snapshot.IndexContentId,9161));
   ((TextBox)view.FindName("Search")).Text="no-such-loose-archive-row-qa";
   if(((Button)roles.FindName("FindSelected")).IsEnabled)throw new Exception("Raw list clear retained stale selected clip lookup.");
   await view.SelectResourceAsync(new(snapshot.IndexContentId,9161));await roles.LoadSelectedClipAsync();
   if(roles.VisibleRows.Count!=24||roles.VisibleRows.Any(r=>r.ClipOrdinal!=9161)||!roles.StatusText.Contains("bounded",StringComparison.OrdinalIgnoreCase))throw new Exception("Actual selected clip reverse search failed.");
   await view.ClearAsync();if(roles.VisibleRows.Count!=0||budget.UsedBytes!=0)throw new Exception("Workspace clear retained role data or budget.");await view.DisposeAsync();
   Console.WriteLine("10 actual hidden WPF script-role checks passed.");exit=0;
  }catch(Exception ex){Console.Error.WriteLine(ex);}finally{app.Shutdown(exit);}});app.Run();Environment.ExitCode=exit;
 }
}
