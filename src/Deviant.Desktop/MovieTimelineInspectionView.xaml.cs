using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Formats.Narrative;

namespace Deviant.Desktop;

public partial class MovieTimelineInspectionView : UserControl
{
    public sealed record ActionRow(int Index,string ActionClass,string Start,string End,string Duration,string LocalOffset,string Reference,string ScriptName,string PrimaryAlias,string SecondaryAlias,string PrimaryNestedKey,string SecondaryNestedKey,string SourceExtent,string Parameters);
    public sealed record TimelineRow(string Label,double Left,double Width,string Range);
    private ArchiveSnapshot? snapshot;
    private CancellationTokenSource? cancellation;
    private long generation;
    private MovieTimelineInspection? currentInspection;
    private MovieShotAction? selectedShot;
    private MovieShotCurveSampler? sampler;
    private string sampleUnit="";
    public MovieTimelineInspectionView(){InitializeComponent();Unloaded+=(_,_)=>{Cancel();Clear();};}
    public void Bind(ArchiveSnapshot? source)
    {
        if(ReferenceEquals(snapshot,source))return;
        Cancel();snapshot=source;Clear();
        OrdinalBox.Text=StartBox.Text=EndBox.Text="";
        InspectButton.IsEnabled=source is not null;
        MovieStatus.Text=source is null?"Open an archive first.":"Explicit range only. No automatic archive scanning.";
    }
    private void Clear(){currentInspection=null;ClearShot();ActionRows.ItemsSource=TimelineRows.ItemsSource=null;TimelineStatus.Text="";}
    public void Cancel()
    {
        ++generation;
        currentInspection=null;ClearShot();
        if(cancellation is not null){cancellation.Cancel();MovieStatus.Text="Cancelled.";}
        cancellation=null;InspectButton.IsEnabled=snapshot is not null;
    }
    private void Cancel_Click(object sender,RoutedEventArgs e)=>Cancel();
    private async void Inspect_Click(object sender,RoutedEventArgs e)
    {
        Cancel();Clear();var source=snapshot;if(source is null)return;
        if(!Try(OrdinalBox.Text,out var ordinal)||!Try(StartBox.Text,out var from)||!Try(EndBox.Text,out var to)||to<=from)
        {MovieStatus.Text="Enter nonnegative decimal ordinal and start/end offsets; end must follow start.";return;}
        var own=cancellation=new CancellationTokenSource();var current=generation;var allowPrefix=AllowPrefix.IsChecked==true;
        InspectButton.IsEnabled=false;MovieStatus.Text="Reading explicit movie range.";
        try
        {
            var result=await Task.Run(()=>new MovieTimelineInspector().ReadAsync(source,
                new ResourceIdentity(source.IndexContentId,ordinal),from,to,own.Token,allowPrefix),own.Token);
            if(current!=generation||own.IsCancellationRequested||!ReferenceEquals(snapshot,source))return;
            Render(result);
        }
        catch(OperationCanceledException){if(current==generation)MovieStatus.Text="Cancelled.";}
        catch(Exception error){if(current==generation)MovieStatus.Text=error.Message;}
        finally
        {
            if(current==generation){cancellation=null;InspectButton.IsEnabled=snapshot is not null;}
            own.Dispose();
        }
    }
    private void ClearShot()
    {
        selectedShot=null;sampler=null;sampleUnit="";
        if(ViewShotCurvesButton is null)return;
        ViewShotCurvesButton.IsEnabled=false;ShotCurvePanel.Visibility=Visibility.Collapsed;
        ShotEntries.ItemsSource=null;ShotChannels.ItemsSource=null;ClearSample();ShotCurveStatus.Text="";
    }
    private MovieTimelineAction? CurrentAction()
    {
        if(snapshot is null||currentInspection is not {} result||result.Source.IndexContentId!=snapshot.IndexContentId||
           result.Revision!=new SourceRevision(snapshot.IndexContentId,snapshot.PhysicalSourceStamp)||
           ActionRows.SelectedItem is not ActionRow row||!ActionRows.Items.Cast<object>().Any(item=>ReferenceEquals(item,row)))return null;
        return result.Actions.SingleOrDefault(item=>item.Action.Index==row.Index)?.Action;
    }
    private MovieShotAction? CurrentShot()=>CurrentAction()?.Shot;
    private void ActionRows_Changed(object sender,SelectionChangedEventArgs e)
    {
        ClearShot();if(ViewShotCurvesButton is not null)ViewShotCurvesButton.IsEnabled=CurrentShot() is {Shots.Count:>0};
    }
    private static string DisplayCurveName(string? name,string fallback)=>string.IsNullOrWhiteSpace(name)||name.Any(char.IsControl)?fallback:name.Length>120?name[..120]+"…":name;
    private void ViewShotCurves_Click(object sender,RoutedEventArgs e)
    {
        var shot=CurrentShot();if(shot is not {Shots.Count:>0})return;
        selectedShot=shot;ShotCurvePanel.Visibility=Visibility.Visible;
        ShotEntries.ItemsSource=shot.Shots.Select((entry,i)=>$"{i+1}: {DisplayCurveName(entry.Primary.Name,"Unnamed shot")}").ToArray();
        ShotEntries.SelectedIndex=0;
    }
    private void ShotEntry_Changed(object sender,SelectionChangedEventArgs e)
    {
        ClearSample();if(ShotChannels is null)return;ShotChannels.ItemsSource=null;
        if(selectedShot is not {} shot||!ReferenceEquals(shot,CurrentShot())||ShotEntries.SelectedIndex<0||ShotEntries.SelectedIndex>=shot.Shots.Count)return;
        var entry=shot.Shots[ShotEntries.SelectedIndex];
        ShotCurveStatus.Text="Primary curve time in seconds. Mathematical monotone interpolation; nominal forward timeline reference only, not runtime shot selection, reverse/loop, viewport movement or proven scene placement. "+
            (entry.RawKey!=0?"Stored target-relative transform; target unresolved.":"No stored relative target; scene basis unqualified.");
        ShotChannels.ItemsSource=entry.Primary.Curves.Select((curve,i)=>$"{i+1}: {DisplayCurveName(curve.Name,"Unnamed channel")}").ToArray();
        ShotChannels.SelectedIndex=entry.Primary.Curves.Count>0?0:-1;
    }
    private void ClearSample()
    {
        sampler=null;if(ShotCurveLine is null)return;ShotCurveLine.Points.Clear();ShotScrub.IsEnabled=false;ShotSample.Text="";
    }
    private void ShotChannel_Changed(object sender,SelectionChangedEventArgs e)
    {
        ClearSample();if(selectedShot is not {} shot||!ReferenceEquals(shot,CurrentShot())||ShotEntries.SelectedIndex<0||ShotEntries.SelectedIndex>=shot.Shots.Count)return;
        var curves=shot.Shots[ShotEntries.SelectedIndex].Primary.Curves;int index=ShotChannels.SelectedIndex;if(index<0||index>=curves.Count)return;
        var curve=curves[index];sampler=MovieShotCurveSampler.Create(curve);
        if(sampler is null){ShotSample.Text="Curve unavailable: empty, malformed or unsupported time controls.";return;}
        sampleUnit=curve.Name is "Rot X" or "Rot Y" or "Rot Z" or "Fov"?"°":" (stored value; units unqualified)";
        var values=Enumerable.Range(0,161).Select(i=>sampler.Sample(sampler.Start+(sampler.End-sampler.Start)*i/160)).ToArray();
        double min=values.Min(),max=values.Max(),span=max-min;
        ShotCurveLine.Points=new PointCollection(values.Select((v,i)=>new Point(2+316.0*i/160,span>0?76-72*(v-min)/span:40)));
        ShotScrub.IsEnabled=true;ShotScrub.Value=.5;UpdateSample();
    }
    private void ShotScrub_Changed(object sender,RoutedPropertyChangedEventArgs<double> e)=>UpdateSample();
    private void UpdateSample()
    {
        if(sampler is not {} s||ShotSample is null||!ReferenceEquals(selectedShot,CurrentShot()))return;
        double time=s.Start+(s.End-s.Start)*ShotScrub.Value;
        ShotSample.Text=$"Curve time {Seconds(time)} / [{Seconds(s.Start)}, {Seconds(s.End)}] · {s.Sample(time):G9}{sampleUnit}";
        var reference=CurrentAction()?.PhysicalTiming.NominalForwardReference(time);
        if(reference is {} r)
        {
            string range=r.Relation switch
            {
                MovieCurveIntervalRelation.Before=>"pre-roll, before stored action",
                MovieCurveIntervalRelation.After=>"post-roll, after stored action",
                _=>"within stored action"
            };
            ShotSample.Text+=$"\nNominal forward timeline: {Seconds(r.TimelineSeconds)} ({range}).";
        }
        else ShotSample.Text+="\nNominal timeline unavailable: unspecified or invalid stored interval.";
    }
    private static bool Try(string text,out long value)=>long.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out value);
    private static string F(float value)=>value.ToString("G9",CultureInfo.InvariantCulture);
    private static string Link(MovieTimelineLinkedAction linked)
    {
        var reference=linked.Action.AnimationReference??linked.Action.SoundControl?.SourceReference??linked.Action.ParameterControl?.SoundRtpc;
        if(reference is not {} typed)return "-";
        var resolved=linked.Action.ParameterControl is not null?linked.ParameterRtpcResolution:linked.Action.SoundControl is not null?linked.SoundResolution:linked.AnimationResolution;
        var prefix=$"{typed.Type}:{typed.Id}";
        return resolved is {Status:ReferenceStatus.Unique,Candidates.Count:1} resolution ?
            $"{prefix} → archive ordinal {resolution.Candidates[0].Ordinal}" :
            $"{prefix} → {resolved?.Status.ToString()??"Unresolved"}";
    }
    private static string Alias(MovieAliasResolution? resolution,ulong? key)
    {
        if(key is null||key==0)return "-";
        return resolution is {Status:MovieAliasResolutionStatus.Unique,Candidates.Count:1}
            ? resolution.Candidates[0].StoredName : $"0x{key:X16} ({resolution?.Status.ToString()??"unavailable"})";
    }
    private static string AliasTarget(MovieAliasResolution? resolution)
    {
        if(resolution is not {Status:MovieAliasResolutionStatus.Unique,Candidates.Count:1})return "-";
        var nested=resolution.Candidates[0].NestedKey;
        if(nested.Status==MovieAliasNestedKeyStatus.Ambiguous)return "Ambiguous";
        if(nested.Status!=MovieAliasNestedKeyStatus.Unique)return "-";
        var context=nested.Context;
        var contextLabel=context.Status switch
        {
            MovieAliasTargetContextStatus.Text when context.StoredText==""=>"empty (0)",
            MovieAliasTargetContextStatus.Text=>$"{context.StoredText} (0x{context.Identifier:X16})",
            MovieAliasTargetContextStatus.Numeric=>$"0x{context.Identifier:X16}",
            MovieAliasTargetContextStatus.Ambiguous=>"ambiguous",
            _=>"unavailable"
        };
        return $"0x{nested.Key:X16} / Context: {contextLabel}";
    }
    private static string Seconds(double? value)=>value is {} s?s.ToString("0.###",CultureInfo.InvariantCulture)+" s":"Unspecified";
    private static string Parameters(MovieTimelineLinkedAction linked)
    {
        var a=linked.Action;
        var trim=a.AnimationTiming is {} p?$"; ANIM_CHK v15: loops {p.Loops}, speed {F(p.Speed)}, trim frames {F(p.StartFrame)}–{F(p.EndFrame)} ({(p.Qualified?"stored parameters only":"unqualified values")})":"";
        return $"Raw MOVIEABC ms start {F(a.StoredStart)}, local offset {F(a.StoredMiddleUnknown)}, end {F(a.StoredEnd)}"+trim+"; "+ParametersCore(a,linked);
    }
    private static string ParametersCore(MovieTimelineAction a,MovieTimelineLinkedAction linked)=>a.TimeControl is {} t?
        $"Duration {F(t.StoredDuration)}; FadeInTime {F(t.FadeInTime)}; FadeOutTime {F(t.FadeOutTime)}; RatioTarget {F(t.RatioTarget)}; UseSystemTime raw {t.UseSystemTimeRaw}; RatioVariable keys 0x{t.RatioVariableKey1:X16} / 0x{t.RatioVariableKey2:X16} (not archive identities)":
        a.SoundControl is {} sound?$"Raw fixed fields {sound.RawFixedFields.Length} bytes; parameters {sound.Parameters.Count}: "+string.Join("; ",sound.Parameters.Select(p=>$"{p.StoredParameterName??"unknown"}/{p.StoredLabel??"unknown"}, flag {p.StoredFlag}, raw 0x{p.RawValue:X8}, nested {p.NestedCurveCount?.ToString()??"absent"}")):
        a.ScriptTop is {} top?$"StringID: {top.StringId??"unknown text"} (stored marker, no execution)":
        a.ScriptCondition is {} condition?$"Condition keys 0x{condition.RawConditionKey1:X16} / 0x{condition.RawConditionKey2:X16} (raw stored identifiers; not evaluated)":
        a.ParameterControl is {} parameter?ParameterSummary(parameter,linked):
        a.CameraSystemEvent is {} camera?CameraEventSummary(camera):
        a.InvokeFxEvent is {} fx?InvokeFxEventSummary(fx):
        a.ClothState is {} cloth?ClothStateSummary(cloth):
        a.Shot is {} shot?ShotSummary(shot):
        a.CameraQuake is {} quake?CameraQuakeSummary(quake):
        a.CameraSmoothing is {} smoothing?CameraSmoothingSummary(smoothing):
        a.MotionGraphSource is {} g?$"MotionGraphSource {g.Type}:{g.Id}":"-";
    private static string CameraSmoothingSummary(MovieCameraSmoothing s)
    {
        return $"Stored smoothing modifier {DisplayCurveName(s.ModifierName,"unavailable")}; script words {s.RawScriptWord1}/{s.RawScriptWord2}, presence {s.ModifierPresent}; "+
            $"base word {s.RawBaseWord}, flag {s.RawBaseFlag}, helper {s.BaseHelper}, keys 0x{s.BaseKey1:X16}/0x{s.BaseKey2:X16}; raw smooth value {F(s.RawSmoothValue)}, flags {Convert.ToHexString(s.RawSmoothFlags.Span)}; "+
            $"modifier ({string.Join(", ",s.RawModifierFloats.Select(F))}), outer ({string.Join(", ",s.RawOuterFloats.Select(F))}), identifier {DisplayCurveName(s.Identifier,"(empty/unavailable)")}. Stored camera smoothing settings only; units, scene target and runtime effect unqualified.";
    }
    private static string CameraQuakeSummary(MovieCameraQuake q)
    {
        string V(IEnumerable<float> values)=>string.Join(", ",values.Select(F));
        return $"Stored multi-noise modifier {DisplayCurveName(q.ModifierName,"unavailable")}; base raw word {q.RawBaseWord}, flag {q.RawBaseFlag}, helper {q.BaseHelper}, keys 0x{q.BaseKey1:X16}/0x{q.BaseKey2:X16}; "+
            "Six raw noise rows: "+string.Join("; ",q.NoiseRows.Select(r=>$"({F(r.RawFirst)}, {F(r.RawSecond)}, {r.RawMode}, {F(r.RawThird)})"))+
            $"; noise word {q.RawNoiseWord}, text {DisplayCurveName(q.NoiseText,"(empty/unavailable)")}, helper {q.NoiseHelper}, key 0x{q.NoiseKey:X16}, reference {DisplayCurveName(q.NoiseReference,"(empty/unavailable)")}; "+
            $"raw vectors ({V(q.RawNoiseVectors)}), noise tail ({V(q.RawNoiseTail)}), flag {q.RawNoiseFlag}; outer ({V(q.RawOuterFloats)}), flag {q.RawOuterFlag}, identifier {DisplayCurveName(q.Identifier,"unavailable")}. Stored camera shake settings only; units, scene target and runtime effect unqualified.";
    }
    private static string ShotSummary(MovieShotAction shot)
    {
        static string Label(string? text,ReadOnlyMemory<byte> raw)=>string.IsNullOrWhiteSpace(text)||text.Any(char.IsControl)?
            $"Unavailable ({raw.Length} raw bytes)":text.Length<=128?text:text[..128]+"…";
        static string Block(MovieShotCurveBlock block,bool sample)
        {
            string label=Label(block.Name,block.NameBytes),id=Label(block.Identifier,block.IdentifierBytes);
            if(block.PresentRaw!=1)return $"Absent curve block, raw flag {block.PresentRaw}";
            string details=string.Join("; ",block.Curves.Take(16).Select(curve=>{
                if(curve.PresentRaw!=1)return $"absent channel (flag {curve.PresentRaw})";
                string points=sample?string.Join(" ",curve.Keys.Take(2).Select(k=>
                    $"Pos({F(k.PositionTime)}, {F(k.PositionValue)}) TanIn({F(k.TanInTime)}, {F(k.TanInValue)}) TanOut({F(k.TanOutTime)}, {F(k.TanOutValue)})")):"";
                return $"{Label(curve.Name,curve.NameBytes)}: {curve.Keys.Count} keys {points}"+(sample&&curve.Keys.Count>2?" (more stored)":"");
            }));
            if(block.Curves.Count>16)details+=$"; {block.Curves.Count-16} further channels";
            return $"{label} [{id}] {block.Curves.Count} channels: {details}";
        }
        var summaries=shot.Shots.Take(2).Select(entry=>
            $"Raw keys 0x{entry.RawKey1:X16}/0x{entry.RawKey2:X16}; helper {entry.HelperVersion}; flags {entry.RawFlag1}/{entry.RawFlag2}; "+
            $"Primary {Block(entry.Primary,true)}; {entry.Secondary.Count} secondary groups: "+
            string.Join("; ",entry.Secondary.Take(4).Select(s=>$"{Block(s.CurveBlock,false)} (helper {s.HelperVersion}, raw key list {s.RawKeys.Count})"))+
            (entry.Secondary.Count>4?$"; {entry.Secondary.Count-4} further groups":"")+
            $"; four raw words ({string.Join(", ",entry.RawFourWords.Select(w=>$"0x{w:X8}"))}), raw key 0x{entry.RawKey:X16}, word {entry.RawWord}, raw key list {entry.RawKeys.Count}");
        return $"Stored shot entries {shot.Shots.Count}, optional flag {shot.OptionalShotRaw}. "+string.Join(" | ",summaries)+
            (shot.Shots.Count>2?$" | {shot.Shots.Count-2} further entries":"")+
            ". Primary key time and tangent time in seconds; raw values retained. Secondary time/other units, basis, scene camera target and playback remain unqualified.";
    }
    private static string ClothStateSummary(MovieClothState cloth)
    {
        static string Display(string? value,ReadOnlyMemory<byte> raw)
        {
            if(raw.IsEmpty)return "(empty)";
            if(string.IsNullOrWhiteSpace(value)||value.Any(char.IsControl))return $"unavailable ({raw.Length} raw bytes)";
            return value.Length<=512?value:value[..512]+"… (stored bytes preserved)";
        }
        return $"Entity raw 0x{cloth.EntityKey:X16}; Setup {Display(cloth.Setup,cloth.SetupBytes)}; State {Display(cloth.State,cloth.StateBytes)}; "+
            $"stored duration raw {cloth.StoredDurationRaw}; FadeInDuration raw {cloth.FadeInDurationRaw}; Execution raw {cloth.ExecutionRaw}; "+
            $"FadeInDistance {F(cloth.FadeInDistance)} (units unqualified). Stored cloth state only; no simulation or resolved model/actor target.";
    }
    private static string InvokeFxEventSummary(MovieInvokeFxEvent fx)
    {
        static string Display(string? value,ReadOnlyMemory<byte> raw)
        {
            if(raw.IsEmpty)return "(empty)";
            if(string.IsNullOrWhiteSpace(value)||value.Any(char.IsControl))return $"unavailable ({raw.Length} raw bytes)";
            return value.Length<=512?value:value[..512]+"… (stored bytes preserved)";
        }
        string pair=fx.StoredPair is {Type:0,Id:0}?"absent (0:0)":$"{fx.StoredPair.Type}:{fx.StoredPair.Id} (unresolved)";
        return $"Target raw 0x{fx.TargetKey:X16}; FXEventName {Display(fx.FXEventName,fx.FXEventNameBytes)}; typed pair {pair}; "+
            $"unknown string {Display(fx.UnknownText,fx.UnknownTextBytes)}; FXFullPath {Display(fx.FXFullPath,fx.FXFullPathBytes)}. "+
            "Stored event invocation; no resolved NODE, scene-event target or runtime execution.";
    }
    private static string CameraEventSummary(MovieCameraSystemEvent camera)
    {
        var name=camera.TagExpressionText;
        if(string.IsNullOrWhiteSpace(name)||name.Any(char.IsControl))name=$"unavailable ({camera.TagExpression.Length} raw bytes)";
        else if(name.Length>256)name=name[..256]+"… (stored expression preserved)";
        return $"TagExpression {name}; CamSys Interpolation raw {camera.CamSysInterpolationRaw}; Use zoning raw {camera.UseZoningRaw}; "+
            $"helper {camera.HelperVersion}; Mode {camera.Mode}; AngleYaw {F(camera.AngleYaw)}; AnglePitch {F(camera.AnglePitch)}; "+
            $"GlobalPos ({string.Join(", ",camera.GlobalPosComponents.Select(F))}); SnapToQuarter raw {camera.SnapToQuarterRaw}; "+
            $"QuarterAngleOffset {F(camera.QuarterAngleOffset)}. Stored settings, not camera keyframes or a resolved scene target.";
    }
    private static string ParameterSummary(MovieParameterControl p,MovieTimelineLinkedAction linked)
    {
        var component=p.EntityAsSoundComponent;
        string componentLabel=component.Type==0&&component.Id==0?"absent (0:0)":$"{component.Type}:{component.Id} / "+(linked.ParameterEntityComponentResolution is {Status:ReferenceStatus.Unique,Candidates.Count:1} r?$"archive ordinal {r.Candidates[0].Ordinal}":linked.ParameterEntityComponentResolution?.Status.ToString()??"unresolved");
        string points=string.Join("; ",p.CurveKeys.Take(8).Select(k=>$"Pos({F(k.PositionTime)}, {F(k.PositionValue)}) TanIn({F(k.TanInTime)}, {F(k.TanInValue)}) TanOut({F(k.TanOutTime)}, {F(k.TanOutValue)})"));
        if(p.CurveKeys.Count>8)points+=$"; {p.CurveKeys.Count-8} further stored keys";
        return $"Stored duration raw {p.StoredDurationRaw}; unknown word 0x{p.UnknownWord:X8}; Entity 0x{p.EntityKey:X16} (stored key); EntityAsSoundComponent {componentLabel}; UseCurrentValue raw {p.UseCurrentValueRaw}; unknown byte {p.UnknownByte}; curve flag {p.CurveFlagRaw}; CURVE_RTPC {p.CurveName??"unavailable"}, {p.CurveKeys.Count} keys (raw units): {points}";
    }
    private void Render(MovieTimelineInspection result)
    {
        if(snapshot is null||result.Source.IndexContentId!=snapshot.IndexContentId||
           result.Revision!=new SourceRevision(snapshot.IndexContentId,snapshot.PhysicalSourceStamp))return;
        currentInspection=result;
        var d=result.Document;
        MovieStatus.Text=$"Resource {result.Source.Ordinal}, {d.StoredMovieName??"unnamed movie"}: {result.Actions.Count:N0}/{d.DeclaredActionCount:N0} qualified contiguous actions, bytes [{result.RangeStart}, {result.RangeStart+d.ListEnd}).";
        if(d.BlockedAction is {} stop)MovieStatus.Text+=$" Stopped before action {stop.Index} at byte {result.RangeStart+stop.Offset}: {stop.Diagnostic}. Remaining declared actions are unknown; no resynchronization or full timeline claim.";
        ActionRows.ItemsSource=result.Actions.Select(item=> new ActionRow(item.Action.Index,item.Action.NativeClass,
            Seconds(item.Action.PhysicalTiming.StartSeconds),Seconds(item.Action.PhysicalTiming.EndSeconds),
            Seconds(item.Action.PhysicalTiming.DurationSeconds),Seconds(item.Action.PhysicalTiming.LocalOffsetSeconds),Link(item),item.Action.StoredScriptName??"",
            Alias(item.PrimaryAlias,item.Action.StoredAliasKeys?.Primary),Alias(item.SecondaryAlias,item.Action.StoredAliasKeys?.Secondary),
            AliasTarget(item.PrimaryAlias),AliasTarget(item.SecondaryAlias),
            $"[{result.RangeStart+item.Action.StartOffset}, {result.RangeStart+item.Action.EndOffset})",Parameters(item))).ToArray();
        if(result.AliasEvidence is {} aliases)MovieStatus.Text+=" "+aliases.Diagnostic;
        var finite=result.Actions.Where(a=>a.Action.PhysicalTiming.DurationSeconds.HasValue).ToArray();
        if(finite.Length==0){TimelineStatus.Text="No qualified finite intervals to plot.";return;}
        var min=finite.Min(a=>a.Action.PhysicalTiming.StartSeconds!.Value);
        var max=finite.Max(a=>a.Action.PhysicalTiming.EndSeconds!.Value);
        var span=(double)max-min;
        TimelineStatus.Text=$"Stored timeline {Seconds(min)} – {Seconds(max)} (native 30 Hz grid); {result.Actions.Count-finite.Length:N0} unspecified/invalid intervals omitted.";
        TimelineRows.ItemsSource=finite.Select(item=>
        {
            var a=item.Action;
            var left=span>0?320*(a.PhysicalTiming.StartSeconds!.Value-min)/span:0;
            var width=span>0?320*a.PhysicalTiming.DurationSeconds!.Value/span:0;
            width=Math.Clamp(width,1,320);
            left=Math.Clamp(left,0,320-width);
            var label=item.PrimaryAlias is { Status:MovieAliasResolutionStatus.Unique,Candidates.Count:1 } ? item.PrimaryAlias.Candidates[0].StoredName : a.NativeClass;
            return new TimelineRow($"{a.Index}: {label}",left,width,$"{Seconds(a.PhysicalTiming.StartSeconds)} – {Seconds(a.PhysicalTiming.EndSeconds)}");
        }).ToArray();
    }
}
