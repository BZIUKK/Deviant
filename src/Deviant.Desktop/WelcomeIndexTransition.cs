using System.Windows.Media;
namespace Deviant.Desktop;

public enum WelcomeIndexPhase { Idle, Indexing, Ready }

public readonly record struct WelcomeIndexBlend(double Blue, double Yellow, double Red)
{
    public static WelcomeIndexBlend For(WelcomeIndexPhase phase) => phase switch
    {
        WelcomeIndexPhase.Indexing => new(0,1,0),
        WelcomeIndexPhase.Ready => new(0,0,1),
        _ => new(1,0,0)
    };
    public WelcomeIndexBlend Toward(WelcomeIndexBlend other, double amount) =>
        new(Blue + (other.Blue-Blue)*amount, Yellow + (other.Yellow-Yellow)*amount, Red + (other.Red-Red)*amount);
    public WelcomeIndexBlend Quantized() =>
        new(Math.Round(Blue*32)/32,Math.Round(Yellow*32)/32,Math.Round(Red*32)/32);
    public Color ColorFor(Color blue,Color yellow,Color red)
    {
        double bw=Blue,yw=Yellow,rw=Red,sum=Blue+Yellow+Red;
        byte Channel(byte b,byte y,byte r)=>(byte)Math.Clamp(Math.Round((b*bw+y*yw+r*rw)/sum),0,255);
        return Color.FromRgb(Channel(blue.R,yellow.R,red.R),Channel(blue.G,yellow.G,red.G),Channel(blue.B,yellow.B,red.B));
    }
}

/// <summary>Presentation only: never delays actual indexing or its completion.</summary>
public sealed class WelcomeIndexTransition
{
    // The same visual state represents every operation that can activate the workspace processing indicator.
    public static WelcomeIndexPhase ResolvePhase(bool validated, bool processing) =>
        processing ? WelcomeIndexPhase.Indexing : validated ? WelcomeIndexPhase.Ready : WelcomeIndexPhase.Idle;

    private WelcomeIndexPhase requested, target;
    private WelcomeIndexBlend from=WelcomeIndexBlend.For(WelcomeIndexPhase.Idle);
    private double elapsed;
    private double duration=.64;
    public WelcomeIndexBlend Blend { get; private set; }=WelcomeIndexBlend.For(WelcomeIndexPhase.Idle);
    public double Pulse => 1-Blend.Yellow*.24*(.5-.5*Math.Cos(elapsed*2*Math.PI/1.6));

    public void Request(WelcomeIndexPhase phase)
    {
        requested=phase;
        // Even a cached, instant open gets a brief, visible yellow acknowledgement.
        if(phase==WelcomeIndexPhase.Ready&&target==WelcomeIndexPhase.Indexing&&elapsed<.9)return;
        if(phase!=target)Begin(phase);
    }
    private void Begin(WelcomeIndexPhase phase)
    {
        from=Blend;target=phase;elapsed=0;duration=phase==WelcomeIndexPhase.Ready?1.2:.64;
    }
    public void Advance(double dt)
    {
        elapsed+=Math.Clamp(dt,0,.1);
        Blend=from.Toward(WelcomeIndexBlend.For(target),WelcomeMotionMath.Smooth(elapsed/duration));
        if(target==WelcomeIndexPhase.Indexing&&requested==WelcomeIndexPhase.Ready&&elapsed>=.9)Begin(requested);
    }
    public void Snap()
    {
        target=requested;Blend=from=WelcomeIndexBlend.For(target);elapsed=duration;
    }
}
