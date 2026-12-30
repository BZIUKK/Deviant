using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Deviant.Desktop;

public partial class AudioWindow
{
    private readonly FlowchartView flowchartView=new();
    private bool soundControlsBound;
    public async Task ShowFlowchartsAsync(CancellationToken token=default)
    {
        if(!RequireWorkspaceNavigation()||session is not { } current)return;
        if(!soundControlsBound)
        {
            soundControlsBound=true;
            flowchartView.ConfigureSounds(cache,(float)VolumeSlider.Value,(source,id,opening,failed) =>
            {
                var device=(DeviceBox.SelectedItem as AudioOutputDevice)?.Id ?? player.OutputDeviceId;
                var audio=new FlowchartAudio(id,(float)VolumeSlider.Value,opening,
                    (playOpen,ct)=>FlowchartAudioSource.PrepareAsync(source,
                        renderMemoryBudget ?? throw new InvalidOperationException("Workspace is closing."),tools,playOpen,ct),
                    mix=>new ChartOutput(mix,device),failed);
                _=TrackLibraryTask(audio.Preparation);
                return audio;
            });
            VolumeSlider.ValueChanged+=(_,e)=>flowchartView.ChangeVolume((float)e.NewValue);
            DeviceBox.SelectionChanged+=(_,_)=>flowchartView.ChangeOutput();
        }
        flowchartView.PrepareSource(current.Snapshot);ShowBrowse("flowcharts");
        await flowchartView.LoadAsync(current.Snapshot,renderMemoryBudget,token);
        RefreshActivity();
    }

    // One shared-mode output per visible chart. Never take over the audio browser's player.
    private sealed class ChartOutput : FlowchartAudio.IOutput, ISampleProvider
    {
        private readonly FlowchartAudio.Mix mix;
        private readonly MMDevice endpoint;
        private readonly WasapiOut output;
        public WaveFormat WaveFormat { get; }=WaveFormat.CreateIeeeFloatWaveFormat(FlowchartAudio.Mix.Rate,2);
        public ChartOutput(FlowchartAudio.Mix mix,string? device)
        {
            this.mix=mix;
            using var enumerator=new MMDeviceEnumerator();
            endpoint=string.IsNullOrEmpty(device) ? enumerator.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia)
                : enumerator.GetDevice(device);
            try
            {
                output=new WasapiOut(endpoint,AudioClientShareMode.Shared,true,40);
                try { output.Init(this.ToWaveProvider()); }
                catch { output.Dispose(); throw; }
            }
            catch { endpoint.Dispose(); throw; }
        }
        public void Start()=>output.Play();
        public int Read(float[] buffer,int offset,int count)=>mix.Read(buffer,offset,count);
        public void Dispose()
        {
            try { output.Dispose(); }
            finally { endpoint.Dispose(); }
        }
    }
}
