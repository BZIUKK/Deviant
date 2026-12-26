using HelixToolkit.SharpDX;
using HelixToolkit.SharpDX.Model.Scene;
using HelixToolkit.SharpDX.Render;
using HelixToolkit.SharpDX.Shaders;
using HelixToolkit.SharpDX.Utilities;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Texture2D = SharpDX.Direct3D11.Texture2D;

namespace Deviant.Desktop;

/// <summary>Per-viewport resolved scene and linear displacement coverage.</summary>
internal sealed class ViewportRefraction(AssetViewportService service) : IDisposable
{
    private ShaderResourceViewProxy? scene, mask;
    private SamplerStateProxy? clamp, mirror;
    private IDisposable? admission;
    private int width, height, generation;
    private Format format;
    private TimeSpan? frame;
    private IRenderHost? owner;
    private int users;
    public string? Limitation { get; private set; }
    public event Action? AvailabilityChanged;
    internal int Captures { get; private set; }
    internal int MaskDraws { get; private set; }

    internal void Attach() => users++;
    internal void Detach()
    {
        if (--users == 0)
        {
            Dispose();
            SetLimitation(null);
        }
    }

    private void SetLimitation(string? reason)
    {
        if (Limitation == reason) return;
        Limitation = reason;
        AvailabilityChanged?.Invoke();
    }

    public bool Prepare(RenderContext context, DeviceContextProxy dc, Func<SceneNode, bool> writesRatio)
    {
        var host = context.RenderHost;
        if (host.RenderBuffer?.ColorBuffer?.Resource is not Texture2D color)
        {
            SetLimitation("Scene color is unavailable.");
            return false;
        }
        var desc = color.Description;
        if (scene is null || owner != host || width != desc.Width || height != desc.Height ||
            format != desc.Format || generation != service.DeviceGeneration)
        {
            Dispose();
            try { Allocate(host, desc); }
            catch (Exception error) when (error is ViewportGpuBudgetException or InvalidOperationException)
            {
                if (Limitation != error.Message)
                    Deviant.Assets.WorkflowDiagnostics.Failure("Viewport.Refraction", error, partial: true);
                SetLimitation(error.Message);
                return false;
            }
            SetLimitation(null);
        }
        if (frame == context.TimeStamp) return true;
        var previous = context.CustomPassName;
        try
        {
            // Clear once, then rasterize all matching writers before any
            // displaced read. The depth shader reads the single-sample prepass.
            dc.SetRenderTarget(mask!.RenderTargetView);
            dc.ClearRenderTargetView(mask.RenderTargetView, new HelixToolkit.Maths.Color4(0, 0, 0, 0));
            context.CustomPassName = SurfacePhongMaterial.MaskPass;
            foreach (var node in host.PerFrameParticleNodes)
            {
                if (!node.IsRenderable || !writesRatio(node)) continue;
                node.Render(context, dc);
                MaskDraws++;
            }
            var destination = scene?.Resource ?? throw new InvalidOperationException("The refraction snapshot was lost.");
            if (desc.SampleDescription.Count > 1)
                dc.ResolveSubresource(color, 0, destination, 0, desc.Format);
            else dc.CopyResource(color, destination);
            frame = context.TimeStamp;
            Captures++;
        }
        finally
        {
            context.CustomPassName = previous;
            dc.SetRenderTarget(host.DepthStencilBufferView, host.RenderTargetBufferView);
        }
        return true;
    }

    private void Allocate(IRenderHost host, Texture2DDescription desc)
    {
        int bytes = desc.Format switch
        {
            Format.R8G8B8A8_UNorm or Format.B8G8R8A8_UNorm => 4,
            Format.R16G16B16A16_Float => 8,
            _ => throw new InvalidOperationException($"Unsupported viewport snapshot format {desc.Format}.")
        };
        try
        {
            admission = service.ReserveGpu(checked((long)desc.Width * desc.Height * (bytes + 1)), "refraction buffers");
            owner = host; width = desc.Width; height = desc.Height;
            generation = service.DeviceGeneration; format = desc.Format;
            var image = new Texture2DDescription
            {
                Width = width, Height = height, ArraySize = 1, MipLevels = 1,
                Format = format, SampleDescription = new(1, 0), Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource
            };
            var device = host.Device ?? throw new InvalidOperationException("The viewport device is unavailable.");
            scene = new(device, image);
            scene.CreateTextureView();
            image.Format = Format.R8_UNorm;
            image.BindFlags |= BindFlags.RenderTarget;
            mask = new(device, image);
            mask.CreateTextureView();
            mask.CreateRenderTargetView();
            clamp = Sampler(TextureAddressMode.Clamp);
            mirror = Sampler(TextureAddressMode.Mirror);
        }
        catch { Dispose(); throw; }

        SamplerStateProxy Sampler(TextureAddressMode address) =>
            service.EffectsManager.StateManager?.Register(new SamplerStateDescription
            {
                Filter = Filter.MinMagLinearMipPoint, AddressU = address, AddressV = address, AddressW = address,
                MaximumAnisotropy = 1, ComparisonFunction = Comparison.Never, MaximumLod = 0
            }) ?? throw new InvalidOperationException("The refraction sampler is unavailable.");
    }

    public void Bind(ShaderPass pass, DeviceContextProxy dc)
    {
        pass.PixelShader.BindTexture(dc, 61, scene);
        pass.PixelShader.BindTexture(dc, 62, mask);
        pass.PixelShader.BindSampler(dc, 14, clamp);
        pass.PixelShader.BindSampler(dc, 15, mirror);
    }

    public void Unbind(ShaderPass pass, DeviceContextProxy dc)
    {
        pass.PixelShader.BindTexture(dc, 61, null);
        pass.PixelShader.BindTexture(dc, 62, null);
    }

    public void Dispose()
    {
        frame = null; owner = null;
        scene?.Dispose(); scene = null;
        mask?.Dispose(); mask = null;
        clamp?.Dispose(); clamp = null;
        mirror?.Dispose(); mirror = null;
        admission?.Dispose(); admission = null;
    }
}
