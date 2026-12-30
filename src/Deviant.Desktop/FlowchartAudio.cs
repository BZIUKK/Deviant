using System.IO;
using Deviant.Assets;
using Deviant.Audio;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Formats.Audio;
using Deviant.Formats.Audio.Model;

namespace Deviant.Desktop;

// Five transient stereo buffers at most. All UI signals run on the dispatcher.
// The audio thread only consumes already decoded samples, never archive data.
internal sealed class FlowchartAudio : IDisposable
{
    internal enum Cue { Open, Load, Variation, Scroll, Release }
    internal interface IOutput : IDisposable { void Start(); }
    internal sealed class Mix(IReadOnlyList<FlowchartAudioSource.Clip>? clips=null) : IDisposable
    {
        internal IReadOnlyList<FlowchartAudioSource.Clip> Clips { get; }=clips??[];
        internal const int Rate = 32000;
        // The five observed NoPoints stops arrived 100–107 ms after FLOW.
        // Bound only the loading layer, leaving the direct opening cue alone.
        internal const int LoadingSamples = Rate * 2 / 10;
        private readonly Dictionary<Cue,float[]> samples = [];
        private readonly List<AssetMemoryBudget.Reservation> retained = [];
        private readonly int[] positions = [-1,-1,-1,-1,-1];
        private readonly object gate = new();
        private float volume;
        internal void Add(Cue cue, float[] pcm) => samples.Add(cue,pcm);
        internal float[] Allocate(Cue cue,int count,AssetMemoryBudget budget)
        {
            retained.Add(budget.Reserve(checked(count*sizeof(float)),"flowchart audio PCM"));
            var pcm=new float[count];
            Add(cue,pcm);
            return pcm;
        }
        public void Dispose()
        {
            lock(gate)
            {
                samples.Clear();
                foreach(var reservation in retained)reservation.Dispose();
                retained.Clear();
            }
        }
        internal void SetVolume(float value) { lock(gate) volume = Math.Clamp(value,0,1); }
        internal void Open()
        {
            lock(gate)
            {
                positions[(int)Cue.Open] = 0;
                positions[(int)Cue.Load] = 0;
                positions[(int)Cue.Variation] = 0;
            }
        }
        internal void Pan(Cue? cue)
        {
            lock(gate)
            {
                positions[(int)Cue.Scroll] = cue == Cue.Scroll ? 0 : -1;
                positions[(int)Cue.Release] = cue == Cue.Release ? 0 : -1;
            }
        }
        internal void Silence() { lock(gate) Array.Fill(positions,-1); }
        internal int Read(float[] buffer,int offset,int count)
        {
            // NAudio's WaveBuffer can expose a byte[] as float[]. Array.Clear
            // counts runtime array elements (bytes), leaving old samples to
            // accumulate on every callback. A typed span uses sample units.
            var output=buffer.AsSpan(offset,count);
            output.Clear();
            lock(gate)
            {
                foreach(var (cue,pcm) in samples)
                {
                    ref var cursor = ref positions[(int)cue];
                    if(cursor<0)continue;
                    int end = cue is Cue.Load or Cue.Variation ? Math.Min(LoadingSamples,pcm.Length) : pcm.Length;
                    int take = Math.Min(count,end-cursor);
                    for(int i=0;i<take;i++)
                    {
                        float sample=output[i]+pcm[cursor+i]*volume;
                        if(!float.IsFinite(sample) || MathF.Abs(sample)>1)
                        {
                            output.Clear();
                            Array.Fill(positions,-1);
                            return count;
                        }
                        output[i]=sample;
                    }
                    cursor = cursor+take>=end ? -1 : cursor+take;
                }
            }
            return count;
        }
    }

    private readonly CancellationTokenSource lifetime = new();
    private readonly Action<Exception> failed;
    private readonly string session;
    private Mix? mix;
    private IOutput? output;
    private bool retired, dragging, opening;
    private float volume;
    internal Task Preparation { get; }

    internal FlowchartAudio(string session, float volume, bool opening,
        Func<bool,CancellationToken,Task<Mix>> prepare, Func<Mix,IOutput> create, Action<Exception> failed)
    {
        this.session=session;
        this.volume=volume;
        this.opening=opening;
        this.failed=failed;
        Preparation=InitializeAsync(prepare,create);
    }

    private async Task InitializeAsync(Func<bool,CancellationToken,Task<Mix>> prepare, Func<Mix,IOutput> create)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token=deadline.Token;
        Mix? pending=null;
        try
        {
            var prepared=pending=await prepare(opening,token);
            token.ThrowIfCancellationRequested();
            var next=await Task.Run(()=>create(prepared),token);
            if(retired || token.IsCancellationRequested)
            {
                next.Dispose();
                token.ThrowIfCancellationRequested();
                return;
            }
            mix=prepared;
            pending=null;
            output=next;
            mix.SetVolume(volume);
            if(opening)mix.Open();
            if(dragging)mix.Pan(Cue.Scroll);
            next.Start();
        }
        catch(Exception ex)
        {
            if(retired)return;
            Dispose();
            failed(ex);
        }
        finally { pending?.Dispose(); }
    }

    internal void SetVolume(float value) { volume=value; mix?.SetVolume(value); }

    internal void Signal(string id,string type)
    {
        if(retired || id!=session)return;
        switch(type)
        {
            case "panStart" when !dragging:
                // Never play a delayed opening over a user's first interaction.
                opening=false;
                dragging=true;
                mix?.Pan(Cue.Scroll);
                break;
            case "panEnd" when dragging:
                dragging=false;
                mix?.Pan(Cue.Release);
                break;
            case "panCancel" when dragging:
                dragging=false;
                mix?.Pan(null);
                break;
        }
    }

    public void Dispose()
    {
        if(retired)return;
        retired=true;
        mix?.Silence();
        lifetime.Cancel();
        lifetime.Dispose();
        try { output?.Dispose(); }
        catch(Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
        output=null;
        mix?.Dispose();
        mix=null;
    }
}

// Only the measured PC menu profile is supported. Exact HIRC and DIDX digests
// bind the action order, targets, source IDs and record indexes to this layout.
internal static class FlowchartAudioSource
{
    private const string Index = "e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4";
    private const string Hirc = "be22e47dfe0916753941b777235992755d5f69566642dd567dcbc96b7a40bcf8";
    private const string Didx = "8df5b79e1ab7e1038972862ba38a087ebefd40bfed56105e8817c99a2f0375a6";
    private static readonly SemaphoreSlim PreparationGate = new(1,1);
    internal readonly record struct Clip(FlowchartAudio.Cue Cue,uint Sound,uint Media,int Row,float GainDb);

    internal static IEnumerable<Clip> Select(bool opening,int variant)
    {
        // FLOW starts the direct sound and layer 941302657. Stop_FLOW_Load
        // stops only that layer. Controls 0x1303 / 0x1402 on 449071445 are
        // unresolved. Native RTPCs, weighting and bus effects are not simulated.
        if(opening)
        {
            yield return new(FlowchartAudio.Cue.Open,522840634,770749751,31,-14);
            yield return new(FlowchartAudio.Cue.Load,295486675,79636203,3,-16-11);
            yield return variant switch
            {
                0 => new(FlowchartAudio.Cue.Variation,315247803,531882782,18,-16),
                1 => new(FlowchartAudio.Cue.Variation,614332600,283176780,11,-16),
                2 => new(FlowchartAudio.Cue.Variation,178462808,672452171,27,-16),
                _ => throw new ArgumentOutOfRangeException(nameof(variant))
            };
        }
        yield return new(FlowchartAudio.Cue.Scroll,722939160,560968513,19,-20);
        yield return new(FlowchartAudio.Cue.Release,140942332,909416868,36,-20);
    }

    private static void ReadCue(string path,Clip clip,AssetMemoryBudget budget,FlowchartAudio.Mix mix)
    {
        using var reader=new NAudio.Wave.WaveFileReader(path);
        var format=reader.WaveFormat;
        if(format.BitsPerSample!=16 || format.SampleRate!=FlowchartAudio.Mix.Rate ||
            format.Channels is not (2 or 4) || format.BlockAlign!=format.Channels*2 || reader.Length is <=0 or >3*1024*1024 ||
            reader.Length%format.BlockAlign!=0)
            throw new InvalidDataException("Unsupported menu preview format.");
        int frames=checked((int)(reader.Length/format.BlockAlign));
        if(clip.Cue is FlowchartAudio.Cue.Variation or FlowchartAudio.Cue.Load)
            frames=Math.Min(frames,FlowchartAudio.Mix.LoadingSamples/2);
        int limit=clip.Cue switch
        {
            FlowchartAudio.Cue.Open => 7*FlowchartAudio.Mix.Rate,
            FlowchartAudio.Cue.Scroll => 11*FlowchartAudio.Mix.Rate,
            FlowchartAudio.Cue.Release => 2*FlowchartAudio.Mix.Rate,
            _ => FlowchartAudio.Mix.LoadingSamples/2
        };
        if(frames<=0 || frames>limit || format.Channels!=(clip.Cue is FlowchartAudio.Cue.Scroll or FlowchartAudio.Cue.Release ? 2 : 4))
            throw new InvalidDataException("Unexpected menu sound extent.");
        using var scratch=budget.Reserve(frames*format.BlockAlign,"flowchart audio scratch");
        var pcm=mix.Allocate(clip.Cue,frames*2,budget);
        var gain=MathF.Pow(10,clip.GainDb/20f)/32768f;
        var bytes=new byte[frames*format.BlockAlign];
        reader.ReadExactly(bytes);
        var samples=System.Runtime.InteropServices.MemoryMarshal.Cast<byte,short>(bytes);
        for(int i=0,j=0;i<pcm.Length;i+=2,j+=format.Channels)
        {
            float left=samples[j], right=samples[j+1];
            // Approximate the four-channel opening as two stereo pairs.
            if(format.Channels==4)
            {
                left=(left+samples[j+2])*.5f;
                right=(right+samples[j+3])*.5f;
            }
            pcm[i]=left*gain;
            pcm[i+1]=right*gain;
        }
    }

    internal static async Task<FlowchartAudio.Mix> PrepareAsync(ArchiveSnapshot source,AssetMemoryBudget budget,
        AudioToolPaths tools,bool opening,CancellationToken token)
    {
        await PreparationGate.WaitAsync(token).ConfigureAwait(false);
        var mix=new FlowchartAudio.Mix(Select(opening,Random.Shared.Next(3)).ToArray());
        try
        {
            return await Task.Run(async () =>
            {
                if(source.IndexContentId!=Index || source.Records.Count<=1321 ||
                    source.Records[1320] is not {Ordinal:1320,Type:1022,Id:13,Package:0,Offset:91363328,StoredSize:87,Validity:ResourceValidity.Valid} ||
                    source.Records[1321] is not {Ordinal:1321,Type:29,Id:807,Package:0,Offset:91365376,StoredSize:3180097,Validity:ResourceValidity.Valid})
                    throw new InvalidDataException("Unsupported menu sound bank revision.");

                await using var lease=ArchiveSourceSession.Acquire(source,(bytes,reason)=>budget.Reserve(bytes,reason));
                var reader=new DetroitAudioSnapshotReader();
                var catalog=new AudioCatalog
                {
                    SourcePath=source.IndexPath, IndexContentId=Index, IndexStamp=source.IndexStamp,
                    PhysicalSourceStamp=source.PhysicalSourceStamp, SourceVolumes=source.Volumes.ToList(),
                    Fingerprint=SourceIdentity.DerivedCacheKey(Index,source.PhysicalSourceStamp)
                };
                var service=new PreviewService(new AudioService(tools,processingLimits:new AudioProcessingLimits(
                    MaximumMaterializedInputBytes: 384*1024, MaximumWavFileBytes: 3*1024*1024,
                    MaximumChannels:4, MaximumSampleRate:FlowchartAudio.Mix.Rate)));
                var owner=new ResourceIdentity(Index,1320);
                foreach(var clip in mix.Clips)
                {
                    token.ThrowIfCancellationRequested();
                    var identity=new ResourceIdentity(Index,1321,$"media/{clip.Media:X8}/{clip.Row}");
                    var selected=await reader.ReadSelectedMediaAsync(source,identity,owner,token).ConfigureAwait(false);
                    Validate(selected,clip);
                    await using var preview=await service.CreateAsync(catalog,selected.Media,cancellationToken:token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    ReadCue(preview.WavPath,clip,budget,mix);
                }
                return mix;
            },token).ConfigureAwait(false);
        }
        catch { mix.Dispose();throw; }
        finally { PreparationGate.Release(); }
    }

    internal static void Validate(SelectedAudioMediaResult selected,Clip clip)
    {
        var m=selected.Media;
        if(selected.Scope!=SelectedAudioClassificationScope.EmbeddedBank ||
            selected.Bank is not { Id:1071384758, Name:"BNK_MENU", Version:120, MetadataReadCoverageComplete:true,
                Slice: { Offset:91365490, Length:3179983 } } bank ||
            bank.AmbiguousObjectIds.Count!=0 ||
            !bank.MetadataReadDigests.Any(x=>x is {Role:"HIRC",Sha256:Hirc,Slice:{Offset:94539716,Length:5757}}) ||
            !bank.MetadataReadDigests.Any(x=>x is {Role:"DIDX",Sha256:Didx,Slice:{Offset:91365538,Length:504}}) ||
            !bank.Objects.TryGetValue(clip.Sound,out var sound) || sound.Type!=2 ||
            sound.Sources is not [{ StreamType:0,PluginId:0x40001 } s] || s.Id!=clip.Media ||
            m.Id!=clip.Media || m.Category=="Music" || m.State!=MediaState.CompleteEmbedded || m.Slice.Length!=s.InMemorySize ||
            m.Channels is not (2 or 4) || m.SampleRate!=FlowchartAudio.Mix.Rate || !MediaPolicy.IsComplete(m))
            throw new InvalidDataException("The menu sound mapping could not be verified.");
    }
}
