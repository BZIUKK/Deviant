using System.Windows;
using System.Windows.Controls;
using Deviant.Assets;
using Deviant.Browser;

namespace Deviant.Desktop;

/// <summary>Task-focused projection of the existing exact cinematic indexes. No new archive
/// reader, guessed names, model assignment, or geometry loading is done here.</summary>
public partial class CinematicAnimationLibraryView : UserControl
{
    public sealed record ClipChoice(string Name,CinematicActionReference Action,string Role,string? VersionLabel=null,CinematicStoredItemLink? Item=null)
    {public string DisplayName=>VersionLabel is null?Name:$"{Name} · {VersionLabel}";}
    public sealed record ModelChoice(string Label,string SearchNames,string RoleAliases,ResourceIdentity Catalog,ResourceIdentity Container,uint RigId,IReadOnlyList<ClipChoice> Clips,bool IsRigid=false)
    {
        public string DisplayLabel=>$"{Label}{(IsRigid?" · object":"")}  ({Clips.Count:N0})";
    }
    private MovieActorRoleView? research;
    private AssetMemoryBudget? budget;
    private AssetMemoryBudget.Reservation? retained;
    private MovieCinematicBulkIndex? projectedCinematic;
    private CinematicRegistryRoleIndex? projectedRegistry;
    private CinematicRigCompatibilityIndex? projectedCompatibility;
    private ModelChoice[] models=[];
    private CancellationTokenSource? operation;
    private long generation;
    private bool updating;
    public CinematicAnimationLibraryView()=>InitializeComponent();
    public IReadOnlyList<ModelChoice> ModelChoices=>models;
    public bool IsProcessing=>operation is not null;
    public string ActivityStatus=>LibraryStatus.Text;
    public void Bind(MovieActorRoleView? source,AssetMemoryBudget? memory)
    {
        Cancel();generation++;research=source;budget=source is null?null:memory??source.LibraryBudget;
        ClearProjection();FindAnimations.Content="Find animations";LibraryStatus.Text=source is null?"Open the game archive first.":"Find animations once for this open archive. This may take a few minutes; the game files remain unchanged.";
        UpdateButtons();
    }
    private void ClearProjection()
    {
        retained?.Dispose();retained=null;projectedCinematic=null;projectedRegistry=null;projectedCompatibility=null;models=[];
        updating=true;
        try{ModelSearch.Text="";IncludeAliases.IsChecked=false;AnimationSearch.Text="";Models.ItemsSource=null;Animations.ItemsSource=null;AnimationCount.Text="Select a model to see its animations.";SelectedAnimationStatus.Text="Choose a model and an animation.";}
        finally{updating=false;}
    }
    public void Cancel(){operation?.Cancel();}
    public void RefreshIfIndexed()
    {
        if(operation is not null||research is not {} r)return;
        if(r.CurrentCinematicIndex is not {} c||r.CurrentRegistryRoleIndex is not {} g||r.CurrentRigCompatibilityIndex is not {} k)
        {if(models.Length!=0){ClearProjection();FindAnimations.Content="Find animations";LibraryStatus.Text="Find animations for this open archive.";}UpdateButtons();return;}
        if(ReferenceEquals(c,projectedCinematic)&&ReferenceEquals(g,projectedRegistry)&&ReferenceEquals(k,projectedCompatibility))return;
        try{BuildProjection(c,g,k,CancellationToken.None);LibraryStatus.Text=ReadyStatus();}
        catch(Exception ex){ClearProjection();LibraryStatus.Text="Animation library unavailable: "+ex.Message;}
        UpdateButtons();
    }
    public async Task FindAsync(CancellationToken token=default)
    {
        if(operation is not null||research is not {} r||budget is null)return;
        var current=++generation;using var own=CancellationTokenSource.CreateLinkedTokenSource(token);operation=own;ClearProjection();UpdateButtons();
        try
        {
            LibraryStatus.Text="Finding cinematic animations (1 of 3)…";
            await r.LoadBulkAsync(own.Token);own.Token.ThrowIfCancellationRequested();
            if(current!=generation||!ReferenceEquals(research,r))return;
            if(r.CurrentCinematicIndex is not {} c)throw new InvalidOperationException("Could not read cinematic names. "+r.StatusText);
            LibraryStatus.Text="Finding character and model assignments (2 of 3)…";
            await r.LoadRegistryRolesAsync(own.Token);own.Token.ThrowIfCancellationRequested();
            if(current!=generation||!ReferenceEquals(research,r))return;
            if(r.CurrentRegistryRoleIndex is not {} g)throw new InvalidOperationException("Could not resolve the models. "+r.StatusText);
            LibraryStatus.Text="Checking animation and model compatibility (3 of 3)…";
            await r.LoadRigCompatibilityAsync(own.Token);own.Token.ThrowIfCancellationRequested();
            if(current!=generation||!ReferenceEquals(research,r))return;
            if(r.CurrentRigCompatibilityIndex is not {} k)throw new InvalidOperationException("Could not check compatibility. "+r.StatusText);
            BuildProjection(c,g,k,own.Token);LibraryStatus.Text=ReadyStatus();FindAnimations.Content="Refresh animations";
        }
        catch(OperationCanceledException){if(current==generation)LibraryStatus.Text="Finding animations cancelled. Try again when ready.";}
        catch(Exception ex){if(current==generation){ClearProjection();LibraryStatus.Text="Could not find animations. "+ex.Message;}}
        finally{if(ReferenceEquals(operation,own))operation=null;UpdateButtons();}
    }
    private string ReadyStatus()=>models.Length==0?"No suitable named cinematic animations were found. Other records remain available in Advanced / Research.":
        $"{models.Count(m=>!m.IsRigid):N0} rigged model variants, {models.Count(m=>m.IsRigid):N0} animated objects, {models.Sum(m=>m.Clips.Count):N0} named animation choices. Choose a model to begin. These are stored assignments; playback is checked when you select an animation."+(projectedCinematic?.CompleteCandidateScope==false||projectedCompatibility?.Complete==false?" Partial results; some sources remain unavailable.":"");
    private void BuildProjection(MovieCinematicBulkIndex cinematic,CinematicRegistryRoleIndex registry,CinematicRigCompatibilityIndex compatibility,CancellationToken token)
    {
        if(budget is not {} memory||cinematic.Revision!=registry.Revision||cinematic.Revision!=compatibility.Revision)throw new InvalidOperationException("Animation sources changed.");
        using var scratch=memory.Reserve(checked(4096L+cinematic.Rows.Count*128L),"animation library grouping");
        var grouped=new Dictionary<(ResourceIdentity Catalog,ResourceIdentity Container,uint Rig),List<(CinematicActionReference Action,CinematicRegistryRoleEvidence Role)>>();
        var objects=new Dictionary<(ResourceIdentity Catalog,ResourceIdentity Container),List<(CinematicActionReference Action,CinematicStoredItemLink Item)>>();
        foreach(var a in cinematic.Rows)
        {
            token.ThrowIfCancellationRequested();
            if(string.IsNullOrWhiteSpace(a.StoredActionName))continue;
            if(a.ClipFrame.Qualified&&a.Clip is not null)
                foreach(var item in a.StoredItems.Where(NativeRigidItemAnimationSession.CanAttempt))
                {
                    if(item.Model.Container is not {} container)continue;
                    var objectKey=(item.Model.Catalog,container);
                    if(!objects.TryGetValue(objectKey,out var itemRows))objects[objectKey]=itemRows=[];
                    itemRows.Add((a,item));
                }
            if(registry.ForAction(a) is not {} role||compatibility.ForAction(a,registry) is not {} pair||
               !AuthoredCinematicClipRequest.CanAttempt(role,pair))continue;
            var key=(pair.Pair.Catalog,pair.Pair.Container,pair.Pair.RigId);
            if(!grouped.TryGetValue(key,out var list))grouped[key]=list=[];
            list.Add((a,role));
        }
        var result=grouped.Select(g=>{
            var names=g.Value.Select(x=>x.Role.DeclarationLabel).Where(n=>!string.IsNullOrWhiteSpace(n)).Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n=>n,StringComparer.OrdinalIgnoreCase).ToArray();
            var label=g.Value.Where(x=>!string.IsNullOrWhiteSpace(x.Role.DeclarationLabel)).GroupBy(x=>x.Role.DeclarationLabel!,StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(x=>x.Count()).ThenBy(x=>x.Key,StringComparer.OrdinalIgnoreCase).Select(x=>x.Key).FirstOrDefault()??"Unnamed model";
            var clips=g.Value.GroupBy(x=>(x.Action.Clip,x.Action.StoredActionName)).Select(x=>x.OrderBy(v=>v.Action.Script.Ordinal).ThenBy(v=>v.Action.ActionStart).First())
                .Select(x=>new ClipChoice(x.Action.StoredActionName!,x.Action,x.Action.RoleName)).OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Action.Clip!.Ordinal)
                .GroupBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).SelectMany(x=>x.Count()==1?x:x.Select((clip,i)=>clip with{VersionLabel=$"version {i+1}"})).ToArray();
            return new ModelChoice(label,string.Join(" ",names),string.Join(" ",g.Value.Select(x=>x.Action.RoleName).Distinct(StringComparer.OrdinalIgnoreCase)),g.Key.Catalog,g.Key.Container,g.Key.Rig,clips);
        }).Concat(objects.Select(g=>{
            var names=g.Value.Select(x=>x.Item.Target.StoredObjectLabel).Where(n=>!string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n=>n,StringComparer.OrdinalIgnoreCase).ToArray();
            var label=g.Value.Where(x=>!string.IsNullOrWhiteSpace(x.Item.Target.StoredObjectLabel)).GroupBy(x=>x.Item.Target.StoredObjectLabel,StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(x=>x.Count()).ThenBy(x=>x.Key,StringComparer.OrdinalIgnoreCase).Select(x=>x.Key).FirstOrDefault()??"Unnamed object";
            var clips=g.Value.GroupBy(x=>(x.Action.Clip,x.Action.StoredActionName))
                .Select(x=>x.OrderBy(v=>v.Action.Script.Ordinal).ThenBy(v=>v.Action.ActionStart).ThenBy(v=>v.Item.Target.ObjectGuid).First())
                .Select(x=>new ClipChoice(x.Action.StoredActionName!,x.Action,x.Action.RoleName,Item:x.Item)).OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Action.Clip!.Ordinal)
                .GroupBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).SelectMany(x=>x.Count()==1?x:x.Select((clip,i)=>clip with{VersionLabel=$"version {i+1}"})).ToArray();
            return new ModelChoice(label,string.Join(" ",names),string.Join(" ",g.Value.Select(x=>x.Action.RoleName).Distinct(StringComparer.OrdinalIgnoreCase)),g.Key.Catalog,g.Key.Container,0,clips,true);
        })).OrderBy(x=>x.Label,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Catalog.Ordinal).ThenBy(x=>x.Container.Ordinal).ToArray();
        // Two distinct model variants may share a stored label. Give them distinct plain
        // display labels, without merging or guessing a character identity.
        result=result.GroupBy(x=>x.Label,StringComparer.OrdinalIgnoreCase).SelectMany(g=>g.Count()==1?g:g.Select((m,i)=>m with{Label=$"{m.Label} · variant {i+1}"})).ToArray();
        token.ThrowIfCancellationRequested();
        var reserve=memory.Reserve(checked(4096L+result.Sum(m=>256L+2L*(m.Label.Length+m.SearchNames.Length+m.RoleAliases.Length)+m.Clips.Count*96L)),"animation library choices");
        retained?.Dispose();retained=reserve;models=result;projectedCinematic=cinematic;projectedRegistry=registry;projectedCompatibility=compatibility;
        RefreshModels();
    }
    private void RefreshModels()
    {
        if(updating)return;
        var term=ModelSearch.Text.Trim();var prior=Models.SelectedItem as ModelChoice;
        // Ordinary model-name matches first. Other stored role aliases are opt-in;
        // they can be useful, but should not bury a directly matching character.
        int Rank(ModelChoice m)=>term.Length==0?0:
            m.Label.Equals(term,StringComparison.OrdinalIgnoreCase)?0:
            m.Label.StartsWith(term,StringComparison.OrdinalIgnoreCase)?1:
            m.Label.Contains(term,StringComparison.OrdinalIgnoreCase)?2:
            m.SearchNames.Contains(term,StringComparison.OrdinalIgnoreCase)?3:
            IncludeAliases?.IsChecked==true&&m.RoleAliases.Contains(term,StringComparison.OrdinalIgnoreCase)?4:5;
        var filtered=models.Select(m=>(Model:m,Rank:Rank(m))).Where(x=>x.Rank<5)
            .OrderBy(x=>x.Rank).ThenBy(x=>x.Model.Label,StringComparer.OrdinalIgnoreCase).Select(x=>x.Model).ToArray();
        updating=true;try{Models.ItemsSource=filtered;Models.SelectedItem=prior is not null&&filtered.Contains(prior)?prior:null;}
        finally{updating=false;}
        RefreshAnimations();
    }
    private void RefreshAnimations()
    {
        if(updating)return;
        var model=Models.SelectedItem as ModelChoice;var term=AnimationSearch.Text.Trim();var prior=Animations.SelectedItem as ClipChoice;
        var filtered=model?.Clips.Where(c=>term.Length==0||c.Name.Contains(term,StringComparison.OrdinalIgnoreCase)).ToArray()??[];
        updating=true;try{Animations.ItemsSource=filtered;Animations.SelectedItem=prior is not null&&filtered.Contains(prior)?prior:null;}
        finally{updating=false;}
        AnimationCount.Text=model is null?"Select a model to see its animations.":filtered.Length==0?"No animations match your search.":filtered.Length==1?"1 animation":$"{filtered.Length:N0} animations";
        UpdateButtons();
    }
    private void UpdateButtons()
    {
        if(FindAnimations is null)return;bool busy=operation is not null;
        FindAnimations.IsEnabled=!busy&&research is not null;CancelOperation.IsEnabled=busy;LibraryProgress.Visibility=busy?Visibility.Visible:Visibility.Collapsed;LibraryPickers.IsEnabled=!busy;
        bool ready=!busy&&research is not null&&Models.SelectedItem is ModelChoice model&&Animations.SelectedItem is ClipChoice clip&&model.Clips.Contains(clip)&&
            (model.IsRigid?clip.Item is not null&&NativeRigidItemAnimationSession.CanAttempt(clip.Item):clip.Item is null&&research.AuthoredClipProvider is not null);
        PreviewAnimation.IsEnabled=ExportAnimation.IsEnabled=ready;
        if(!busy)SelectedAnimationStatus.Text=Animations.SelectedItem is ClipChoice selected?"Selected: "+selected.Name+" — the model and motion are validated before preview or export.":"Choose a model and an animation.";
    }
    private async Task RunAsync(bool export)
    {
        if(operation is not null||research is not {} r||Models.SelectedItem is not ModelChoice model||Animations.SelectedItem is not ClipChoice clip||!model.Clips.Contains(clip))return;
        if(!ReferenceEquals(r.CurrentCinematicIndex,projectedCinematic)||!ReferenceEquals(r.CurrentRegistryRoleIndex,projectedRegistry)||!ReferenceEquals(r.CurrentRigCompatibilityIndex,projectedCompatibility)){RefreshIfIndexed();return;}
        var current=++generation;using var own=new CancellationTokenSource();operation=own;UpdateButtons();
        LibraryStatus.Text=export?"Preparing animated FBX…":"Preparing animation preview…";
        try{
            if(model.IsRigid&&clip.Item is {} item)await r.RunLibraryRigidItemAsync(clip.Action,item,export,own.Token,Window.GetWindow(this));
            else await r.RunLibraryAuthoredAsync(clip.Action,export,own.Token);
            own.Token.ThrowIfCancellationRequested();if(current==generation)LibraryStatus.Text=r.StatusText;
        }
        catch(OperationCanceledException){if(current==generation)LibraryStatus.Text="Animation operation cancelled.";}
        catch(Exception ex){if(current==generation)LibraryStatus.Text="Animation unavailable: "+ex.Message;}
        finally{if(ReferenceEquals(operation,own))operation=null;UpdateButtons();}
    }
    private async void FindAnimations_Click(object sender,RoutedEventArgs e)=>await FindAsync();
    private void CancelOperation_Click(object sender,RoutedEventArgs e)=>Cancel();
    private void ModelSearch_Changed(object sender,TextChangedEventArgs e){if(Models is not null)RefreshModels();}
    private void Aliases_Changed(object sender,RoutedEventArgs e){if(Models is not null)RefreshModels();}
    private void AnimationSearch_Changed(object sender,TextChangedEventArgs e){if(Animations is not null)RefreshAnimations();}
    private void ModelChanged(object sender,SelectionChangedEventArgs e){if(!updating)RefreshAnimations();}
    private void AnimationChanged(object sender,SelectionChangedEventArgs e){if(!updating)UpdateButtons();}
    private async void PreviewAnimation_Click(object sender,RoutedEventArgs e)=>await RunAsync(false);
    private async void ExportAnimation_Click(object sender,RoutedEventArgs e)=>await RunAsync(true);
}
