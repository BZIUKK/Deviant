using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Deviant.Assets;
using Deviant.Audio;
using Deviant.Browser;
using Deviant.Catalog;
using Deviant.Desktop;
using Deviant.Export.Audio;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml")});
        var dispatcher=Dispatcher.CurrentDispatcher;int exit=1,checks=0;
        var assembly=typeof(AudioWindow).Assembly;var theme=assembly.GetType("Deviant.Desktop.ThemePalette")!;
        void SetTheme(bool light){theme.GetMethod("Dispose")!.Invoke(null,null);theme.GetMethod("Initialize")!.Invoke(null,new object?[]{app,light});}
        void Check(bool pass,string label){if(!pass)throw new InvalidOperationException(label);checks++;Console.WriteLine("PASS "+label);}
        Color ColorOf(Brush? b)=>b is SolidColorBrush solid?solid.Color:throw new InvalidOperationException("Expected resolved solid theme brush.");
        Color Resource(string key)=>ColorOf((Brush)app.FindResource(key));
        double L(Color c){double f(byte x){double v=x/255d;return v<=.04045?v/12.92:Math.Pow((v+.055)/1.055,2.4);}return .2126*f(c.R)+.7152*f(c.G)+.0722*f(c.B);}
        double Contrast(Color a,Color b){double x=L(a),y=L(b);return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);}
        IEnumerable<T> Logical<T>(DependencyObject root) where T:DependencyObject
        {
            if(root is T value)yield return value;
            foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())foreach(var item in Logical<T>(child))yield return item;
        }
        T Part<T>(Control control,string name) where T:DependencyObject
        {
            control.ApplyTemplate();return control.Template.FindName(name,control) as T??throw new InvalidOperationException("Missing actual control template part "+name);
        }
        void Layout(FrameworkElement root,double width,double height)
        {root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();}
        async Task Raster(FrameworkElement root,string path,double width,double height)
        {
            Layout(root,width,height);await dispatcher.InvokeAsync(()=>{},DispatcherPriority.Render);
            var bitmap=new RenderTargetBitmap((int)width,(int)height,96,96,PixelFormats.Pbgra32);bitmap.Render(root);
            var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(path);enc.Save(stream);
        }
        async Task CaptureClient(Window window,string path)
        {
            // Real unshown dialog content rendered with its actual resolved Window client palette.
            // No HWND/show/focus/foreground operation; native title bar is not part of this raster.
            var client=(FrameworkElement)window.Content;window.Content=null;
            var root=new Border{Background=window.Background,Child=client,SnapsToDevicePixels=true};
            TextElement.SetForeground(root,window.Foreground);TextElement.SetFontFamily(root,window.FontFamily);TextElement.SetFontSize(root,window.FontSize);
            try{root.Measure(new Size(560,double.PositiveInfinity));await Raster(root,path,560,Math.Ceiling(root.DesiredSize.Height));}
            finally{root.Child=null;window.Content=client;}
        }
        dispatcher.BeginInvoke(async()=>{
            CacheManager? cache=null;Window? cacheWindow=null;Window? options=null;Window? results=null;
            try
            {
                var output=System.IO.Path.GetFullPath(args[0]);if(Directory.Exists(output))throw new InvalidOperationException("Choose a fresh scratch output.");
                Directory.CreateDirectory(output);
                var settings=System.IO.Path.Combine(output,"settings");var cachePath=System.IO.Path.Combine(output,"cache");
                cache=new CacheManager(settings,new CacheSettings(cachePath,1024L*1024*1024,0){AnimatedBackground=true,AssetMemoryMiB=2048});
                var budget=new AssetMemoryBudget(2048L*1024*1024);bool? changed=null;
                var noop=(CancellationToken _)=>Task.CompletedTask;
                SetTheme(true);
                cacheWindow=(Window)Activator.CreateInstance(assembly.GetType("Deviant.Desktop.AudioCacheWindow")!,cache,null,noop,noop,null,budget,(Action<bool>)(enabled=>changed=enabled))!;
                var review=new AudioExportReview(null!,[],0,0,0,0,0);
                options=(Window)Activator.CreateInstance(assembly.GetType("Deviant.Desktop.AudioExportOptionsDialog")!,review,true)!;
                var report=new AudioExportReport(new AudioExportManifest(1,"fixture","fixture","fixture","fixture","fixture",DateTimeOffset.Now,DateTimeOffset.Now,false,new(AudioExportFormat.Original,WavFormat.Pcm16,false,false,0),[]),"fixture.json");
                results=(Window)Activator.CreateInstance(assembly.GetType("Deviant.Desktop.AudioResultsWindow")!,report,null)!;
                var actual=Logical<CheckBox>(cacheWindow).Single(c=>Equals(c.Content,"Animated background"));
                Check(actual.IsChecked==true&&cache.AnimatedBackground&&cache.AssetMemoryMiB==2048,"actual cache setting starts enabled and budget retained");
                for(int n=0;n<100&&!Logical<TextBlock>(cacheWindow).Any(t=>t.Text.StartsWith("Previews ",StringComparison.Ordinal));n++)await Task.Delay(20);
                Check(Logical<TextBlock>(cacheWindow).Any(t=>t.Text.StartsWith("Previews ",StringComparison.Ordinal)),"actual cache usage settled before both client rasters");
                foreach(bool light in new[]{true,false})
                {
                    SetTheme(light);string label=light?"Light":"Dark";
                    foreach(var w in new[]{cacheWindow,options,results})
                    {
                        Check(ColorOf(w.Background)==Resource("WindowBackground")&&ColorOf(w.Foreground)==Resource("WindowForeground"),label+" actual "+w.Title+" adopts live client palette");
                    }
                    var normal=Logical<TextBlock>(cacheWindow).First(t=>t.Text=="Appearance");
                    Check(Contrast(ColorOf(normal.Foreground),ColorOf(cacheWindow.Background))>=4.5,label+" actual inherited label readable");
                    Check(Contrast(ColorOf(actual.Foreground),ColorOf(cacheWindow.Background))>=4.5,label+" actual Animated background label readable");
                    var checkBorder=Part<Border>(actual,"CheckBorder");var glyph=Part<System.Windows.Shapes.Path>(actual,"CheckMark");
                    Check(glyph.Visibility==Visibility.Visible&&Contrast(ColorOf(glyph.Stroke),ColorOf(checkBorder.Background))>=3,label+" actual checked glyph contrast");
                    await CaptureClient(cacheWindow,System.IO.Path.Combine(output,"Cache-and-memory-"+label+".png"));
                    // Actual theme templates in all states, independent of saving any real user preference.
                    var panel=new StackPanel{Margin=new Thickness(18)};
                    var root=new Border{Background=(Brush)app.FindResource("WindowBackground"),Child=panel};
                    TextElement.SetForeground(root,(Brush)app.FindResource("WindowForeground"));
                    panel.Children.Add(new TextBlock{Text=label+" — actual WPF control states",FontSize=18,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,12)});
                    var uncheckedBox=new CheckBox{Content="Unchecked",IsChecked=false,Margin=new Thickness(0,3,0,3)};
                    var checkedBox=new CheckBox{Content="Checked",IsChecked=true,Margin=new Thickness(0,3,0,3)};
                    var indeterminate=new CheckBox{Content="Indeterminate",IsThreeState=true,IsChecked=null,Margin=new Thickness(0,3,0,3)};
                    var disabled=new CheckBox{Content="Disabled checked",IsChecked=true,IsEnabled=false,Margin=new Thickness(0,3,0,10)};
                    panel.Children.Add(uncheckedBox);panel.Children.Add(checkedBox);panel.Children.Add(indeterminate);panel.Children.Add(disabled);
                    var combo=new ComboBox{ItemsSource=new[]{"Auto","2048","Custom"},SelectedIndex=0,Width=210,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,4,0,8)};
                    panel.Children.Add(combo);
                    var item=new ComboBoxItem{Content="Selected dropdown option",IsSelected=true,Width=240,HorizontalAlignment=HorizontalAlignment.Left};panel.Children.Add(item);
                    var menuItem=new MenuItem{Header="Context menu action",IsCheckable=true,IsChecked=true,Width=240,HorizontalAlignment=HorizontalAlignment.Left};panel.Children.Add(menuItem);
                    var menuDisabled=new MenuItem{Header="Disabled menu action",IsEnabled=false,Width=240,HorizontalAlignment=HorizontalAlignment.Left};panel.Children.Add(menuDisabled);
                    var nested=new MenuItem{Header="Nested menu",Width=240,HorizontalAlignment=HorizontalAlignment.Left};nested.Items.Add(new MenuItem{Header="Child"});panel.Children.Add(nested);
                    Layout(root,460,420);
                    var outline=Part<Border>(uncheckedBox,"CheckBorder");
                    Check(Contrast(ColorOf(outline.BorderBrush),ColorOf(outline.Background))>=3,label+" unchecked box boundary contrast");
                    Check(Part<Rectangle>(indeterminate,"IndeterminateMark").Visibility==Visibility.Visible,label+" indeterminate glyph visible");
                    Check(Contrast(ColorOf(Part<System.Windows.Shapes.Path>(disabled,"CheckMark").Stroke),ColorOf(Part<Border>(disabled,"CheckBorder").Background))>=3,label+" disabled checked glyph remains distinguishable");
                    Check(checkedBox.FocusVisualStyle is not null&&Contrast(Resource("FocusBorder"),Resource("WindowBackground"))>=3,label+" keyboard focus indicator palette");
                    var toggle=Part<ToggleButton>(combo,"ComboToggle");
                    Check(ColorOf(Part<Border>(toggle,"ComboBorder").Background)==Resource("ControlBackground"),label+" dropdown button actual surface");
                    Check(ColorOf(Part<Border>(item,"ItemBorder").Background)==Resource("SelectionBackground")&&Contrast(ColorOf(item.Foreground),Resource("SelectionBackground"))>=4.5,label+" selected dropdown row actual palette");
                    Check(ColorOf(Part<Border>(menuItem,"MenuBox").Background)==Resource("SurfaceBackground")&&Part<System.Windows.Shapes.Path>(menuItem,"MenuCheck").Visibility==Visibility.Visible&&Contrast(ColorOf(menuItem.Foreground),Resource("SurfaceBackground"))>=4.5,label+" context menu actual checked item palette");
                    Check(Part<System.Windows.Shapes.Path>(nested,"SubmenuArrow").Visibility==Visibility.Visible&&ColorOf(menuDisabled.Foreground)==Resource("ControlDisabledForeground"),label+" nested and disabled menu states");
                    var context=new ContextMenu();context.Items.Add(new MenuItem{Header="Exact menu"});
                    context.ApplyTemplate();Check(ColorOf(Part<Border>(context,"MenuSurface").Background)==Resource("SurfaceBackground"),label+" context popup actual surface template");
                    await Raster(root,System.IO.Path.Combine(output,"Control-states-"+label+".png"),460,420);
                }
                // Test actual cache dialog click handler using disposable settings only, not real user profile.
                actual.IsChecked=false;actual.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,actual));
                for(int n=0;n<100&&(!actual.IsEnabled||cache.AnimatedBackground);n++)await Task.Delay(20);
                Check(actual.IsEnabled&&!cache.AnimatedBackground&&changed==false&&cache.AssetMemoryMiB==2048,"actual toggle saves off and preserves asset budget");
                actual.IsChecked=true;actual.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,actual));
                for(int n=0;n<100&&(!actual.IsEnabled||!cache.AnimatedBackground);n++)await Task.Delay(20);
                Check(actual.IsEnabled&&cache.AnimatedBackground&&changed==true&&cache.AssetMemoryMiB==2048,"actual toggle saves on and preserves asset budget");
                Console.WriteLine($"{checks} actual hidden WPF theme checks passed.");exit=0;
            }
            catch(Exception error){Console.Error.WriteLine(error);}
            finally{cacheWindow?.Close();options?.Close();results?.Close();cache?.Dispose();theme.GetMethod("Dispose")!.Invoke(null,null);app.Shutdown(exit);}
        });
        app.Run();Environment.ExitCode=exit;
    }
}
