using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;

namespace Deviant.Desktop;

public partial class MovieCameraActionInspectionView : UserControl
{
    public sealed record PropertyRow(string Name,string Value);
    private ArchiveSnapshot? snapshot;
    private CancellationTokenSource? cancellation;
    private long generation;
    public MovieCameraActionInspectionView()=>InitializeComponent();
    public void Bind(ArchiveSnapshot? source)
    {
        if(ReferenceEquals(snapshot,source)) return;
        Cancel();snapshot=source;Fields.ItemsSource=null;
        OrdinalBox.Text=OffsetBox.Text="";
        InspectButton.IsEnabled=source is not null;
        CameraStatus.Text=source is null?"Open an archive first.":"Explicit offsets only. No movie graph enumeration.";
    }
    public void Cancel()
    {
        ++generation;
        if(cancellation is not null){cancellation.Cancel();CameraStatus.Text="Cancelled.";}
        cancellation=null;
        InspectButton.IsEnabled=snapshot is not null;
    }
    private void Cancel_Click(object sender,RoutedEventArgs e)=>Cancel();
    private async void Inspect_Click(object sender,RoutedEventArgs e)
    {
        Cancel();Fields.ItemsSource=null;
        var source=snapshot;if(source is null)return;
        if(!long.TryParse(OrdinalBox.Text,NumberStyles.None,CultureInfo.InvariantCulture,out var ordinal) ||
           !long.TryParse(OffsetBox.Text,NumberStyles.None,CultureInfo.InvariantCulture,out var offset))
        {CameraStatus.Text="Enter decimal, nonnegative ordinal and byte offset.";return;}
        var own=cancellation=new CancellationTokenSource();
        var current=generation;InspectButton.IsEnabled=false;
        CameraStatus.Text="Reading explicit camera action.";
        try
        {
            var result=await Task.Run(()=>new MovieCameraActionInspector().ReadAsync(source,
                new ResourceIdentity(source.IndexContentId,ordinal),offset,own.Token),own.Token);
            if(current!=generation||own.IsCancellationRequested||!ReferenceEquals(snapshot,source))return;
            var d=result.Document;
            string F(float v)=>v.ToString("G9",CultureInfo.InvariantCulture);
            Fields.ItemsSource=new PropertyRow[]{
                new("Stored interval remainder",F(d.StoredIntervalRemainder)),new("FadeInDuration",F(d.FadeInDuration)),
                new("FadeOutDuration",F(d.FadeOutDuration)),new("TagExpression (byte-safe display)",FormatBytes(d.TagExpression.Span)),
                new("CamSys Interpolation (raw flag)",d.CamSysInterpolationRaw.ToString(CultureInfo.InvariantCulture)),
                new("Use zoning (raw flag)",d.UseZoningRaw.ToString(CultureInfo.InvariantCulture)),
                new("Mode",d.Mode.ToString(CultureInfo.InvariantCulture)),new("Angle Yaw",F(d.AngleYaw)),
                new("Angle Pitch",F(d.AnglePitch)),new("Global Pos (four stored components)",string.Join(", ",d.GlobalPosComponents.Select(F))),
                new("Snap to quarter (raw byte)",d.SnapToQuarterRaw.ToString(CultureInfo.InvariantCulture)),
                new("Quarter Angle Offset",F(d.QuarterAngleOffset))
            };
            CameraStatus.Text=$"Resource {ordinal} at {offset}: {result.RecordExtent.Length:N0} bytes. Verified settings; units and camera trajectory unknown.";
        }
        catch(OperationCanceledException){if(current==generation)CameraStatus.Text="Cancelled.";}
        catch(Exception error){if(current==generation)CameraStatus.Text=error.Message;}
        finally
        {
            if(current==generation){cancellation=null;InspectButton.IsEnabled=snapshot is not null;}
            own.Dispose();
        }
    }
    private static string FormatBytes(ReadOnlySpan<byte> bytes)
    {
        // Encoding is unqualified; preserve and escape all nonprintable bytes, not replacement characters.
        var text=new StringBuilder();
        foreach(var b in bytes[..Math.Min(1024,bytes.Length)])
            if(b is >=32 and <=126 && b!=92)text.Append((char)b);else text.Append($"\\x{b:X2}");
        if(bytes.Length>1024)text.Append($" … ({bytes.Length:N0} bytes total)");
        return text.ToString();
    }
}
