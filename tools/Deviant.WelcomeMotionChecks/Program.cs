using System.IO;
using System.Text.Json;
using System.Windows;
using Deviant.Catalog;
using Deviant.Desktop;
void Check(bool result,string label){if(!result)throw new Exception(label);Console.WriteLine($"PASS {label}");}
Check(WelcomeMotionMath.Width(800)==152&&WelcomeMotionMath.Width(1600)==240&&WelcomeMotionMath.Width(4000)==276,"approved 200% cell sizing");
Check(Math.Abs(WelcomeMotionMath.Hash(1)-.19197247340343893)<1e-12&&Math.Abs(WelcomeMotionMath.DriftFor(1)-42.7994368923828)<1e-12,"reference seeded row hash");
Check(Enumerable.Range(0,100).All(i=>WelcomeMotionMath.DriftFor(i)>=30&&WelcomeMotionMath.DriftFor(i)<45)&&WelcomeMotionMath.DriftFor(1)!=WelcomeMotionMath.DriftFor(2),"independent 30–45% drift");
var clock=new WelcomeMotionClock(WelcomeMotionMath.DriftSeed);double cell=240;
Check(clock.DriftSeed==WelcomeMotionMath.DriftSeed&&clock.Time==0&&clock.Travel==0&&clock.LightTime==0,"single initialized clock starts at phase zero");
Check(Enumerable.Range(0,100).All(i=>WelcomeMotionMath.DriftFor(i,77)>=30&&WelcomeMotionMath.DriftFor(i,77)<45)&&Enumerable.Range(0,100).Any(i=>WelcomeMotionMath.DriftFor(i,77)!=WelcomeMotionMath.DriftFor(i,87842286)),"different startup seeds produce distinct bounded drift");
Check(new WelcomeMotionClock().DriftSeed>=0,"runtime clock receives startup seed");
for(int tick=0;tick<300;tick++)
{
    var before=Enumerable.Range(0,12).Select(j=>WelcomeMotionMath.Shift(j,cell,clock.Time,clock.Travel,clock.DriftSeed)).ToArray();
    clock.Advance(1d/30);
    CheckInternal(Enumerable.Range(0,12).All(j=>WelcomeMotionMath.Shift(j,cell,clock.Time,clock.Travel,clock.DriftSeed)>before[j]));
}
Check(Math.Abs(clock.Time-10)<1e-10&&Math.Abs(clock.Travel-.77)<1e-10&&Math.Abs(clock.LightTime-3.6)<1e-10,"shared monotonic rightward motion and independent flicker clock");
void CheckInternal(bool yes){if(!yes)throw new Exception("row moved left");}
Check(Math.Abs(clock.Advance(10)-.07)<1e-12,"stalled frame delta bounded");
Check(WelcomeMotionMath.Touches(0,50,0,100,100,new Rect(45,30,10,10)),"triangle intersection positive");
Check(!WelcomeMotionMath.Touches(0,50,0,100,100,new Rect(0,90,5,5)),"bounding-box-only false hit rejected");
Check(WelcomeMotionMath.Touches(0,50,100,0,100,new Rect(45,30,10,10)),"inverted triangle intersection");
Check(WelcomeMotionMath.Heat(0,true,.03)>0&&WelcomeMotionMath.Heat(0,true,.03)<1&&WelcomeMotionMath.Heat(.8,false,.03)<.8&&WelcomeMotionMath.Heat(.8,false,.03)>0,"interpolated illumination and decay");
for(int k=0;k<50;k++)foreach(bool dot in new[]{false,true})for(double t=0;t<20;t+=.02)
{
    double a=WelcomeMotionMath.Light(k,t,dot),b=WelcomeMotionMath.Light(k,t+.001,dot);
    if(a<0||a>1||Math.Abs(a-b)>.03)throw new Exception("flicker discontinuity");
}
Check(true,"soft fluorescent transition and relocation continuity across cohorts");
Check(Enumerable.Range(0,50).Any(k=>WelcomeMotionMath.Light(k,0,true)<.1&&WelcomeMotionMath.Light(k,7,true)>.7),"dots relocate across seeded cohorts");
Check(WelcomeMotionMath.Light(42,0,false,true)==1&&WelcomeMotionMath.Light(42,999,false,true)==1&&WelcomeMotionMath.Light(42,0,true,true)==WelcomeMotionMath.Light(42,999,true,true),"reduced motion is static");
Check(WelcomeMotionMath.RailFade(1000,400)==165&&Math.Abs(WelcomeMotionMath.RailFade(500,400)-68)<1e-10&&WelcomeMotionMath.RailFade(500,500)==1,"navigation extent bounded fade");
Check(WelcomeMotionMath.ShouldAnimate(true,true,true,false,false,false),"visible eligible motion");
Check(WelcomeMotionMath.ShouldDrawPattern(false,false)&&!WelcomeMotionMath.ShouldDrawPattern(true,false)&&!WelcomeMotionMath.ShouldDrawPattern(false,true),"disabled, saver, reduced-motion and high-contrast show solid background");
Check(WelcomeMotionMath.FrameInterval(true).TotalMilliseconds < WelcomeMotionMath.FrameInterval(false).TotalMilliseconds && WelcomeMotionMath.FrameInterval(false).TotalMilliseconds > 60,"sidebar rendering throttled to protect editing surface");
Check(!WelcomeMotionMath.ShouldAnimate(false,true,true,false,false,false)&&!WelcomeMotionMath.ShouldAnimate(true,false,true,false,false,false)&&!WelcomeMotionMath.ShouldAnimate(true,true,false,false,false,false)&&!WelcomeMotionMath.ShouldAnimate(true,true,true,true,false,false)&&!WelcomeMotionMath.ShouldAnimate(true,true,true,false,true,false)&&!WelcomeMotionMath.ShouldAnimate(true,true,true,false,false,true),"manual, unloaded, hidden, minimized, accessibility, saver stop");
var root=Directory.CreateTempSubdirectory("Deviant-welcome-motion-");var settings=root.CreateSubdirectory("settings").FullName;var cache=root.CreateSubdirectory("cache").FullName;
File.WriteAllText(Path.Combine(settings,"cache.json"),JsonSerializer.Serialize(new {Location=cache,AssetMemoryMiB=768,FuturePreference=42}));
using(var model=new CacheManager(settings)){Check(model.AnimatedBackground,"legacy default enabled");await model.SetAnimatedBackgroundAsync(false);Check(!model.AnimatedBackground&&model.AssetMemoryMiB==768,"manual toggle preserves budget");}
using(var model=new CacheManager(settings)){Check(!model.AnimatedBackground,"manual toggle persists");await model.SetAnimatedBackgroundAsync(true);}
using(var model=new CacheManager(settings))Check(model.AnimatedBackground,"manual re-enable persists");
using(var document=JsonDocument.Parse(File.ReadAllText(Path.Combine(settings,"cache.json"))))Check(document.RootElement.GetProperty("FuturePreference").GetInt32()==42,"unknown preferences preserved");

var phaseType=typeof(WelcomeMotionMath).Assembly.GetType("Deviant.Desktop.WelcomeIndexTransition");
Check(phaseType is not null,"index-state color controller exists");
var colors=new WelcomeIndexTransition();
Check(colors.Blend.Blue==1&&colors.Blend.ColorFor(System.Windows.Media.Colors.Blue,System.Windows.Media.Colors.Yellow,System.Windows.Media.Colors.Red)==System.Windows.Media.Colors.Blue,"idle starts blue");
colors.Request(WelcomeIndexPhase.Indexing);
colors.Advance(.1);
Check(colors.Blend.Blue>0&&colors.Blend.Yellow>0&&colors.Blend.Red==0,"index start interpolates blue to yellow");
for(int i=0;i<7;i++)colors.Advance(.1);
Check(colors.Blend.Yellow==1&&colors.Pulse<1,"yellow pulses while indexing");
colors.Request(WelcomeIndexPhase.Ready);colors.Advance(.1);
Check(colors.Blend.Yellow==1,"quick cached index briefly reaches yellow");
for(int i=0;i<4;i++)colors.Advance(.1);
Check(colors.Blend.Red>0&&colors.Blend.Yellow>0,"completion fades yellow to red");
for(int i=0;i<15;i++)colors.Advance(.1);
Check(colors.Blend.Red==1&&colors.Pulse==1,"ready is red, without loading pulse");
colors.Request(WelcomeIndexPhase.Idle);for(int i=0;i<8;i++)colors.Advance(.1);
Check(colors.Blend.Blue==1,"cancelled or closed workspace returns blue");
colors.Request(WelcomeIndexPhase.Indexing);colors.Request(WelcomeIndexPhase.Ready);
for(int i=0;i<10;i++)colors.Advance(.1);
Check(colors.Blend.Yellow>.95,"instant success still visibly acknowledges indexing");
colors.Snap();
Check(colors.Blend.Red==1,"disabled rendering snaps to actual state when reenabled");
Check(typeof(WelcomeIndexTransition).GetMethod("ResolvePhase") is not null,"unified workspace activity color selector exists");
Check(WelcomeIndexTransition.ResolvePhase(false,false)==WelcomeIndexPhase.Idle,"no workspace and no processing is blue");
Check(WelcomeIndexTransition.ResolvePhase(false,true)==WelcomeIndexPhase.Indexing,"initial index processing is yellow");
Check(WelcomeIndexTransition.ResolvePhase(true,true)==WelcomeIndexPhase.Indexing,"validated workspace processing including scene loading and export is yellow");
Check(WelcomeIndexTransition.ResolvePhase(true,false)==WelcomeIndexPhase.Ready,"settled validated workspace is red");
colors.Request(WelcomeIndexTransition.ResolvePhase(true,true));for(int i=0;i<8;i++)colors.Advance(.1);
Check(colors.Blend.Yellow==1,"new processing from ready returns to yellow");
colors.Request(WelcomeIndexTransition.ResolvePhase(true,false));for(int i=0;i<24;i++)colors.Advance(.1);
Check(colors.Blend.Red==1,"finished processing returns to red");
