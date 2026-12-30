using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Formats.Narrative;
using Deviant.Formats.Textures;

namespace Deviant.Desktop;

internal enum SelectedPreviewState { Empty, Loading, Ready, Unsupported, Failed, MemoryUnavailable }

/// <summary>Identity of one selected thumbnail. Never compare mutable archive content structurally.</summary>
internal sealed record SelectedPreviewKey(object Source,FlowchartMenuDocument Chart,byte[] MenuBytes,string NodeId,ushort CharacterId,string ClassName)
{
    internal static SelectedPreviewKey? Create(object source,FlowchartMenuDocument chart,byte[] bytes,FlowchartMenuNode node)=>
        node.ThumbnailStatus==FlowchartThumbnailStatus.Exact&&node.ThumbnailBinding is { CharacterId:>0 } binding&&
        !string.IsNullOrWhiteSpace(binding.ClassName)&&chart.Nodes.Any(n=>ReferenceEquals(n,node))
            ?new(source,chart,bytes,node.Id,binding.CharacterId,binding.ClassName):null;
    internal bool Matches(SelectedPreviewKey other)=>ReferenceEquals(Source,other.Source)&&ReferenceEquals(Chart,other.Chart)&&
        ReferenceEquals(MenuBytes,other.MenuBytes)&&NodeId==other.NodeId&&CharacterId==other.CharacterId&&ClassName==other.ClassName;
}

internal sealed record SelectedPreviewResult(SelectedPreviewState State,BitmapSource? Image=null);

/// <summary>One retained inspector-only image and at most one in-flight decode; latest request wins.</summary>
internal sealed class FlowchartSelectedPreviewSlot : IDisposable
{
    internal const long DecodeScratchBytes=32L*1024*1024;
    internal const long PrefetchedScratchBytes=1024L*1024;
    internal const long RetainedBytes=512L*1024;
    private readonly object gate=new();
    private readonly SemaphoreSlim serial=new(1,1);
    private readonly AssetMemoryBudget fallbackBudget=new(DecodeScratchBytes);
    private SelectedPreviewKey? current;
    private SelectedPreviewResult result=new(SelectedPreviewState.Empty);
    private CancellationTokenSource? pending;
    private AssetMemoryBudget.Reservation? retained;
    private bool disposed;

    internal SelectedPreviewResult Get(SelectedPreviewKey key)
    {
        lock(gate)return current?.Matches(key)==true?result:new(SelectedPreviewState.Empty);
    }

    // Null means the exact request already owns the slot (loading, ready or a
    // terminal failure). Inspector refreshes must not repeatedly decode it.
    internal Task? Request(SelectedPreviewKey key,AssetMemoryBudget? budget,bool prefetched,
        Func<CancellationToken,BitmapSource> decode)
    {
        CancellationTokenSource request;
        lock(gate)
        {
            if(disposed||current?.Matches(key)==true)return null;
            RetireLocked();current=key;result=new(SelectedPreviewState.Loading);
            pending=request=new CancellationTokenSource();
        }
        return RunAsync(key,request,budget??fallbackBudget,prefetched,decode);
    }

    private async Task RunAsync(SelectedPreviewKey key,CancellationTokenSource request,AssetMemoryBudget budget,
        bool prefetched,Func<CancellationToken,BitmapSource> decode)
    {
        bool entered=false;
        AssetMemoryBudget.Reservation? reservation=null;
        var token=request.Token;
        try
        {
            await serial.WaitAsync(token).ConfigureAwait(false);entered=true;
            token.ThrowIfCancellationRequested();
            reservation=budget.Reserve(prefetched?PrefetchedScratchBytes:DecodeScratchBytes,"Flowchart selected preview");
            var bitmap=await Task.Run(()=>decode(token),token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if(!bitmap.IsFrozen||bitmap.PixelWidth is <1 or >375||bitmap.PixelHeight is <1 or >128)
                throw new InvalidDataException("Selected preview bitmap exceeds the bounded result.");
            // OnLoad/frozen BGRA preview is at most 192,000 pixel bytes. Charge a
            // conservative 512 KiB including the rendering copy and WPF overhead.
            reservation.ReduceTo(RetainedBytes);
            lock(gate)
            {
                if(disposed||!ReferenceEquals(pending,request)||current?.Matches(key)!=true||token.IsCancellationRequested)return;
                retained=reservation;reservation=null;result=new(SelectedPreviewState.Ready,bitmap);
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){ }
        catch(ArchiveException error)when(error.Code=="AssetMemoryLimit")
        { SetFailure(SelectedPreviewState.MemoryUnavailable); }
        catch(Exception error)when(error is InvalidDataException or TextureFormatException or ArgumentException or IOException or NotSupportedException or InvalidOperationException or OverflowException or FormatException)
        {
            System.Diagnostics.Trace.TraceWarning("Selected checkpoint preview: "+error.Message);
            SetFailure(SelectedPreviewState.Unsupported);
        }
        catch(Exception error)
        {System.Diagnostics.Trace.TraceWarning("Selected checkpoint preview failed: "+error.Message);SetFailure(SelectedPreviewState.Failed);}
        finally
        {
            reservation?.Dispose();
            if(entered)serial.Release();
            lock(gate){if(ReferenceEquals(pending,request))pending=null;request.Dispose();}
        }

        void SetFailure(SelectedPreviewState state)
        {
            lock(gate)if(!disposed&&ReferenceEquals(pending,request)&&current?.Matches(key)==true&&!token.IsCancellationRequested)
                result=new(state);
        }
    }

    internal void Retire(){lock(gate)RetireLocked();}
    private void RetireLocked()
    {
        pending?.Cancel();pending=null;current=null;result=new(SelectedPreviewState.Empty);
        retained?.Dispose();retained=null;
    }
    public void Dispose(){lock(gate){if(disposed)return;disposed=true;RetireLocked();}}

    internal static BitmapSource FromDecoded(FlowchartThumbnailPreview preview)
    {
        if(preview.Width is <1 or >375||preview.Height is <1 or >128||
            preview.Rgba8.Length!=checked(preview.Width*preview.Height*4))
            throw new InvalidDataException("Selected preview pixel extent.");
        var bgra=preview.Rgba8.ToArray();
        for(int i=0;i<bgra.Length;i+=4)(bgra[i],bgra[i+2])=(bgra[i+2],bgra[i]);
        var bitmap=BitmapSource.Create(preview.Width,preview.Height,96,96,PixelFormats.Bgra32,null,bgra,preview.Width*4);
        bitmap.Freeze();return bitmap;
    }

    internal static BitmapSource FromPrefetchedPng(byte[] png)
    {
        // Only the already verified, internally encoded PNG payload is supplied.
        // Bound IHDR dimensions before giving it to the system image decoder.
        if(png.Length is <33 or >512*1024||
            !png.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})||
            !png.AsSpan(12,4).SequenceEqual("IHDR"u8))
            throw new InvalidDataException("Selected preview PNG header.");
        var w=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16));
        var h=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20));
        if(w is <1 or >375||h is <1 or >128)throw new InvalidDataException("Selected preview PNG dimensions.");
        using var stream=new MemoryStream(png,writable:false);
        var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;
        bitmap.StreamSource=stream;bitmap.EndInit();bitmap.Freeze();return bitmap;
    }
}
