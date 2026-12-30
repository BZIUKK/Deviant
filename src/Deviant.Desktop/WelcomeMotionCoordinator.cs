using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Deviant.Desktop;

/// <summary>One shared window clock. No frame subscription or power registration when manually disabled.</summary>
internal sealed class WelcomeMotionCoordinator : IDisposable
{
    private readonly Window owner;
    private readonly FrameworkElement workspace, rail;
    private readonly WelcomeMotionSurface home, sidebar;private WelcomeMotionSurface? graph;private Func<Rect>? graphGlow;private Action<bool>? graphAppearance;
    private readonly TreeView tree;
    private readonly Panel launchers, setup;
    private readonly WelcomeMotionClock clock = new();
    private readonly WelcomeIndexTransition colors = new();
    private readonly Stopwatch stopwatch = new();
    private readonly WelcomeMonitorRate monitorRate=new();
    private int frameCap;
    private readonly WelcomeFrameCadence cadence=new();
    private bool? graphStatic;
    private bool enabled, disposed, watching, saver;
    private HwndSource? source;
    private IntPtr batteryNotification, energyNotification;
    private readonly Guid batteryGuid = new("E00958C0-C213-4ACE-AC77-FECCED2EEEA5");
    private readonly Guid energyGuid = new("550E8400-E29B-41D4-A716-446655440000");
    private bool energyKnown;
    internal bool IsRunning {get;private set;}
    internal bool Saver => saver;
    internal WelcomeMotionCoordinator(Window owner,FrameworkElement workspace,FrameworkElement rail,WelcomeMotionSurface home,
        WelcomeMotionSurface sidebar,TreeView tree,Panel launchers,Panel setup,bool enabled,int frameCap=0)
    {
        this.owner=owner;this.workspace=workspace;this.rail=rail;this.home=home;this.sidebar=sidebar;this.tree=tree;this.launchers=launchers;this.setup=setup;this.enabled=enabled;this.frameCap=frameCap;
        owner.Loaded+=Loaded;owner.ContentRendered+=ContentRendered;owner.Unloaded+=Unloaded;owner.Closed+=Closed;
        owner.IsVisibleChanged+=VisibilityChanged;owner.StateChanged+=StateChanged;owner.LocationChanged+=LocationChanged;
        home.IsVisibleChanged+=VisibilityChanged;sidebar.IsVisibleChanged+=VisibilityChanged;
        workspace.SizeChanged+=LayoutSizeChanged;home.SizeChanged+=LayoutSizeChanged;sidebar.SizeChanged+=LayoutSizeChanged;
        home.StaticInvalidated=sidebar.StaticInvalidated=StaticInvalidate;
        if(owner.IsLoaded)Refresh();
    }
    internal void RegisterGraphSurface(WelcomeMotionSurface surface,Func<Rect> glow,Action<bool> appearance)
    {
        if(graph is not null)throw new InvalidOperationException("Graph motion already registered.");
        graph=surface;graphGlow=glow;graphAppearance=appearance;
        graph.IsVisibleChanged+=VisibilityChanged;graph.SizeChanged+=LayoutSizeChanged;graph.StaticInvalidated=GraphThemeChanged;
        Refresh();
    }
    internal void SetIndexPhase(WelcomeIndexPhase phase)
    {
        colors.Request(phase);
        if(!IsRunning)colors.Snap();
    }
    internal void SetEnabled(bool value)
    { if(disposed||enabled==value)return;enabled=value;home.ClearHeat();sidebar.ClearHeat();graph?.ClearHeat();Refresh(); }
    private void Loaded(object sender,RoutedEventArgs e)=>Refresh();
    private void ContentRendered(object? sender,EventArgs e){if(watching&&source is null){Unwatch();}Refresh();if(!disposed)Render(0,!IsRunning);}
    private void Unloaded(object sender,RoutedEventArgs e){Stop();Unwatch();}
    private void Closed(object? sender,EventArgs e)=>Dispose();
    private void VisibilityChanged(object sender,DependencyPropertyChangedEventArgs e)
    {
        if(ReferenceEquals(sender,graph))graphStatic=null;
        Refresh();
    }
    private void StateChanged(object? sender,EventArgs e){UpdateMonitorRate();Refresh();}
    private void LocationChanged(object? sender,EventArgs e)=>UpdateMonitorRate();
    internal void SetFrameCap(int cap){if(!disposed)frameCap=cap;}
    private void UpdateMonitorRate(bool force=false)
    {
        if(disposed||!watching||source is null)return;
        monitorRate.Update(MonitorFromWindow(source.Handle,2),ReadMonitorRate,force);
    }
    private void LayoutSizeChanged(object sender,SizeChangedEventArgs e)=>StaticInvalidate();
    private void GraphThemeChanged(){graphStatic=null;StaticInvalidate();}
    private void StaticInvalidate(){if(!disposed&&owner.IsLoaded&&!IsRunning)Render(0,true);}
    private void Refresh()
    {
        if(disposed)return;
        bool visible=owner.IsVisible&&(home.IsVisible||sidebar.IsVisible||graph?.IsVisible==true);
        bool watch=enabled&&owner.IsLoaded&&visible;
        if(watch&&!watching)Watch(); else if(!watch&&watching)Unwatch();
        bool reduced=SystemParameters.HighContrast||!SystemParameters.ClientAreaAnimation;
        bool animate=WelcomeMotionMath.ShouldAnimate(enabled,owner.IsLoaded,visible,owner.WindowState==WindowState.Minimized,reduced,saver);
        if(animate)
        {
            if(!IsRunning)
            {
                Render(0,false);stopwatch.Restart();IsRunning=true;
                CompositionTarget.Rendering+=Tick;
            }
        }
        else
        {
            Stop();colors.Snap();home.ClearHeat();sidebar.ClearHeat();graph?.ClearHeat();
            if(owner.IsLoaded&&visible&&owner.WindowState!=WindowState.Minimized)Render(0,true);
        }
    }
    private void Stop()
    {
        if(IsRunning)CompositionTarget.Rendering-=Tick;
        IsRunning=false;cadence.Reset();stopwatch.Reset();
    }
    private void Tick(object? sender,EventArgs e)
    {
        if(!IsRunning||e is not RenderingEventArgs frame||
            !cadence.Admit(frame.RenderingTime,monitorRate.Effective(frameCap)))return;
        double dt=clock.Advance(stopwatch.Elapsed.TotalSeconds);stopwatch.Restart();
        colors.Advance(dt);Render(dt,false);
    }
    private void Render(double dt,bool staticFrame)
    {
        if(workspace.ActualWidth<=0||workspace.ActualHeight<=0||!owner.IsVisible||owner.WindowState==WindowState.Minimized)return;
        var viewport=workspace.RenderSize;
        double railWidth=rail.IsVisible?rail.ActualWidth:0;
        Rect hover=Rect.Empty;
        if(!staticFrame&&home.IsVisible)
        {
            var candidate=ActiveButton(launchers)??ActiveButton(setup);
            if(candidate is not null)hover=Bounds(candidate,workspace);
        }
        if(home.IsVisible) home.Render(clock,viewport,Origin(home,workspace),hover,dt,staticFrame,colors.Blend.Quantized(),colors.Pulse,railWidth:railWidth);
        if(graph?.IsVisible==true)
        {
            var origin=Origin(graph,workspace);Rect bounds=staticFrame?Rect.Empty:graphGlow?.Invoke()??Rect.Empty;
            if(!bounds.IsEmpty)bounds.Offset(origin.X,origin.Y);
            graph.Render(clock,viewport,origin,bounds,dt,staticFrame,colors.Blend.Quantized(),colors.Pulse,railWidth:railWidth);
            // Appearance serializes the theme palette. Reapply on theme, visibility or
            // motion-mode changes, independently of the moving glow bounds.
            if(graphStatic!=staticFrame){graphStatic=staticFrame;graphAppearance?.Invoke(staticFrame);}
        }
        if(sidebar.IsVisible)
        {
            double occupied=staticFrame?sidebar.ActualHeight:Occupied();
            sidebar.Render(clock,viewport,Origin(sidebar,workspace),Rect.Empty,dt,staticFrame,colors.Blend.Quantized(),colors.Pulse,occupied,railWidth);
        }
    }
    private static Button? ActiveButton(Panel panel)
    {
        for(int i=0;i<panel.Children.Count;i++)
            if(panel.Children[i] is Button button&&button.IsVisible&&button.IsEnabled&&
                (button.IsMouseOver||button.IsKeyboardFocusWithin))return button;
        return null;
    }
    private double Occupied()
    {
        // Rendered TreeView item bounds include expanded descendants. Clamp to the actual viewport.
        Rect treeBounds=Bounds(tree,sidebar);if(treeBounds.IsEmpty)return sidebar.ActualHeight;double bottom=Math.Max(0,treeBounds.Top);
        foreach(var item in tree.Items)
            if(tree.ItemContainerGenerator.ContainerFromItem(item) is TreeViewItem c && c.IsVisible)
            {var b=Bounds(c,sidebar);if(!b.IsEmpty&&b.Bottom>=treeBounds.Top&&b.Top<=treeBounds.Bottom)bottom=Math.Max(bottom,Math.Min(b.Bottom,treeBounds.Bottom));}
        return Math.Clamp(bottom+8,0,sidebar.ActualHeight);
    }
    private static Point Origin(FrameworkElement item,Visual parent)
    { try{return item.TransformToVisual(parent).Transform(new Point(0,0));}catch(InvalidOperationException){return new Point();} }
    private static Rect Bounds(FrameworkElement item,Visual parent)
    {try{return item.TransformToVisual(parent).TransformBounds(new Rect(item.RenderSize));}catch(InvalidOperationException){return Rect.Empty;} }
    private void Watch()
    {
        watching=true;energyKnown=false;saver=ReadSaver();
        SystemParameters.StaticPropertyChanged+=SystemChanged;
        source=PresentationSource.FromVisual(owner) as HwndSource;
        if(source is null)return;
        source.AddHook(PowerHook);UpdateMonitorRate(true);
        Guid old=batteryGuid,newGuid=energyGuid;
        batteryNotification=RegisterPowerSettingNotification(source.Handle,ref old,0);
        energyNotification=RegisterPowerSettingNotification(source.Handle,ref newGuid,0);
    }
    private void Unwatch()
    {
        if(!watching)return;watching=false;
        SystemParameters.StaticPropertyChanged-=SystemChanged;
        source?.RemoveHook(PowerHook);source=null;
        if(batteryNotification!=IntPtr.Zero)UnregisterPowerSettingNotification(batteryNotification);
        if(energyNotification!=IntPtr.Zero)UnregisterPowerSettingNotification(energyNotification);
        batteryNotification=energyNotification=IntPtr.Zero;energyKnown=false;
    }
    private void SystemChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs e)
    { if(e.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.ClientAreaAnimation)) { if(owner.Dispatcher.CheckAccess())Refresh();else if(!owner.Dispatcher.HasShutdownStarted)_=owner.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(Refresh)); } }
    private IntPtr PowerHook(IntPtr hwnd,int msg,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        const int PowerBroadcast=0x218,SettingChange=0x8013,DisplayChange=0x007E;
        if(msg==DisplayChange)UpdateMonitorRate(true);
        if(msg==PowerBroadcast&&wParam.ToInt64()==SettingChange&&lParam!=IntPtr.Zero)
        {
            var guid=Marshal.PtrToStructure<Guid>(lParam);int length=Marshal.ReadInt32(lParam,16);
            if(length>=4&&(guid==energyGuid||guid==batteryGuid&&!energyKnown))
            { if(guid==energyGuid)energyKnown=true;saver=Marshal.ReadInt32(lParam,20)!=0;Refresh(); }
        }
        else if(msg==PowerBroadcast&&!energyKnown){saver=ReadSaver();Refresh();}
        return IntPtr.Zero;
    }
    // Native current display mode, queried solely on window monitor/display changes. Frequency is the OS-reported nominal Hz.
    private static int? ReadMonitorRate(nint monitor)
    {
        var info=new MonitorInfoEx { Size=(uint)Marshal.SizeOf<MonitorInfoEx>(),DeviceName=string.Empty };
        if(!GetMonitorInfo(monitor,ref info)||string.IsNullOrWhiteSpace(info.DeviceName))return null;
        var mode=new DisplayMode { Size=(ushort)Marshal.SizeOf<DisplayMode>() };
        if(!EnumDisplaySettings(info.DeviceName,-1,ref mode)||(mode.Fields&0x00400000)==0||mode.Frequency is <10 or >1000)return null;
        return (int)mode.Frequency;
    }
    [StructLayout(LayoutKind.Sequential)]private struct NativeRect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct MonitorInfoEx
    {
        public uint Size;public NativeRect Monitor,Work;public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string DeviceName;
    }
    // DEVMODEW has a fixed 220-byte display mode ABI; only size, field mask and display frequency are consumed.
    [StructLayout(LayoutKind.Explicit,Size=220)]private struct DisplayMode
    {
        [FieldOffset(68)]public ushort Size;[FieldOffset(72)]public uint Fields;[FieldOffset(184)]public uint Frequency;
    }
    [DllImport("user32.dll")]private static extern nint MonitorFromWindow(nint hwnd,uint flags);
    [DllImport("user32.dll",EntryPoint="GetMonitorInfoW",CharSet=CharSet.Unicode,ExactSpelling=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetMonitorInfo(nint monitor,ref MonitorInfoEx info);
    [DllImport("user32.dll",EntryPoint="EnumDisplaySettingsW",CharSet=CharSet.Unicode,ExactSpelling=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool EnumDisplaySettings(string device,int mode,ref DisplayMode data);
    private static bool ReadSaver()=>GetSystemPowerStatus(out var status)&&status.SystemStatusFlag!=0;
    [StructLayout(LayoutKind.Sequential)]private struct PowerStatus
    { public byte AcLineStatus,BatteryFlag,BatteryLifePercent,SystemStatusFlag;public uint BatteryLifeTime,BatteryFullLifeTime; }
    [DllImport("kernel32.dll")] [return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("user32.dll",SetLastError=true)] private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient,ref Guid setting,uint flags);
    [DllImport("user32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]private static extern bool UnregisterPowerSettingNotification(IntPtr handle);
    public void Dispose()
    {
        if(disposed)return;disposed=true;Stop();Unwatch();
        owner.Loaded-=Loaded;owner.ContentRendered-=ContentRendered;owner.Unloaded-=Unloaded;owner.Closed-=Closed;owner.IsVisibleChanged-=VisibilityChanged;owner.StateChanged-=StateChanged;owner.LocationChanged-=LocationChanged;
        home.IsVisibleChanged-=VisibilityChanged;sidebar.IsVisibleChanged-=VisibilityChanged;
        workspace.SizeChanged-=LayoutSizeChanged;home.SizeChanged-=LayoutSizeChanged;sidebar.SizeChanged-=LayoutSizeChanged;
        home.StaticInvalidated=sidebar.StaticInvalidated=null;if(graph is not null){graph.IsVisibleChanged-=VisibilityChanged;graph.SizeChanged-=LayoutSizeChanged;graph.StaticInvalidated=null;}graph=null;graphGlow=null;graphAppearance=null;
    }
}
