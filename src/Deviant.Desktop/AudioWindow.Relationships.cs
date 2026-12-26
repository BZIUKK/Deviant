using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Formats.Audio.Model;

namespace Deviant.Desktop;

public partial class AudioWindow
{
    private CancellationTokenSource? relatedCancellation;
    private long relatedGeneration;
    private ResourceIdentity? relatedIdentity;
    private AudioRelationships? audioRelationships;
    private AudioExplorerSession? relationshipSession;

    private sealed record EventName(string Label, ResourceIdentity Clip);
    private CancellationTokenSource? sharedEventLookup;

    private async Task ShowSharedEventsAsync(AudioExplorerSession owner, AudioExplorerRow row, CancellationTokenSource lookup)
    {
        try
        {
            var matches = await owner.FindSharedEventsAsync(row, lookup.Token);
            if (lookup.IsCancellationRequested || !ReferenceEquals(sharedEventLookup, lookup) ||
                !ReferenceEquals(session, owner) || CurrentRow?.Identity != row.Identity || currentView != "audio") return;
            if (matches.Count == 0) return;
            var names = matches.SelectMany(match => match.Names).Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase).Select(name => new EventName(name, row.Identity)).ToArray();
            ClipEventStatus.Text = "Identical audio in other banks\n" + string.Join("\n", matches.Select(match =>
                $"{match.Bank} · {match.Category} · " + (match.EventCount == 1 ? "1 event" : $"{match.EventCount} events")));
            ClipEvents.ItemsSource = names;
            ClipEvents.Visibility = names.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ClipEvents.SelectedItem = names.FirstOrDefault();
        }
        catch (OperationCanceledException) when (lookup.IsCancellationRequested) { }
        catch (Exception error)
        {
            WorkflowDiagnostics.Failure("Audio.SharedEvents", error, row.Identity.Key, partial: true);
            if (!lookup.IsCancellationRequested && ReferenceEquals(sharedEventLookup, lookup))
                ClipEventStatus.Text = "No direct events. Could not verify copies in other banks.";
        }
        finally
        {
            if (ReferenceEquals(sharedEventLookup, lookup)) sharedEventLookup = null;
            lookup.Dispose();
        }
    }

    private void ShowClipEvents(AudioExplorerRow? row)
    {
        sharedEventLookup?.Cancel();
        // The page already carries event-derived labels. A name can be shared by
        // multiple events, so count references separately and search by name only.
        var media = row?.SourceMedia;
        var count = media?.EventKeys.Distinct(StringComparer.Ordinal).Count() ?? 0;
        var names = count == 0 ? [] : media!.Names
            .Where(item => AudioMediaNaming.IsEventLabel(item) && item.Source != row!.Identity.Key)
            .Select(item => item.Text).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).Select(name => new EventName(name, row!.Identity)).ToArray();
        var selected = ClipEvents.SelectedItem as EventName;
        ClipEvents.ItemsSource = names;
        ClipEvents.Visibility = names.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClipEvents.SelectedItem = names.FirstOrDefault(item => item == selected) ?? names.FirstOrDefault();
        ClipEventStatus.Text = count switch
        {
            _ when row is null => "Select a clip",
            _ when media is null => "Reading clip details…",
            0 when session?.IsEnrichmentComplete == true => "No indexed event links",
            0 => "Event links not yet available",
            _ => (count == 1 ? "1 event" : $"{count:N0} events") +
                (names.Length == 0 ? " · IDs in Advanced" : names.Length < count ? $" · {names.Length:N0} distinct names" : "")
        };
        if (count == 0 && currentView == "audio" && session is { IsEnrichmentComplete: true } owner &&
            row is { SelectedSourceVerified: true, SourceMedia.BankKey.Length: > 0 })
        {
            sharedEventLookup = CancellationTokenSource.CreateLinkedTokenSource(navigationCancellation.Token);
            _ = TrackLibraryTask(ShowSharedEventsAsync(owner, row, sharedEventLookup));
        }
    }

    private void ClipEvents_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        EventSearchButton.Visibility = ClipEvents.SelectedItem is EventName ? Visibility.Visible : Visibility.Collapsed;
    }

    private void EventSearch_Click(object sender, RoutedEventArgs e)
    {
        if (currentView == "audio" && ClipEvents.SelectedItem is EventName item && CurrentRow?.Identity == item.Clip)
            ResetAudioFilters(item.Label);
    }

    private async Task RefreshRelatedAsync()
    {
        RelatedLoadButton.Visibility = Visibility.Collapsed;
        var row=CurrentRow;var current=session;
        if(row is null||current is null){relatedCancellation?.Cancel();++relatedGeneration;relatedIdentity=null;RelatedList.ItemsSource=null;RelatedStatus.Text="Select a clip";if(!ReferenceEquals(relationshipSession,current)){audioRelationships?.ClearBankGraphCache();audioRelationships=null;relationshipSession=null;}return;}
        if(!current.IsEnrichmentComplete)
        {
            relatedCancellation?.Cancel(); ++relatedGeneration; relatedIdentity=null; RelatedList.ItemsSource=null;
            RelatedStatus.Text=current.CurrentProgress.Phase switch
            {
                "Cancelled" => "Relationships not indexed.",
                "Enrichment failed" => "Relationships unavailable.",
                _ => "Indexing relationships…"
            };
            return;
        }
        if (!current.IsCatalogLoaded)
        {
            relatedCancellation?.Cancel(); ++relatedGeneration; relatedIdentity = null;
            RelatedList.ItemsSource = null; RelatedStatus.Text = "";
            RelatedLoadButton.Visibility = Visibility.Visible;
            return;
        }
        if(relatedIdentity==row.Identity)return;
        relatedIdentity=row.Identity;relatedCancellation?.Cancel();relatedCancellation?.Dispose();relatedCancellation=new();var token=relatedCancellation.Token;var generation=++relatedGeneration;
        RelatedList.ItemsSource=null;RelatedStatus.Text="Loading relationships…";
        try
        {
            if(!ReferenceEquals(relationshipSession,current)){audioRelationships?.ClearBankGraphCache();audioRelationships=new(current.Snapshot,current.Catalog);relationshipSession=current;}
            var resolver=audioRelationships!;
            var rows = await Task.Run(async () =>
            {
                var links = await resolver.ResolveForMediaAsync(row.Identity, token).ConfigureAwait(false);
                return links.Select(link =>
                {
                    token.ThrowIfCancellationRequested();
                    return new RelatedRow(RelatedLabel(current, link), link.NavigationTarget is null ? link.Resolution.Status.ToString() : "", link);
                }).ToArray();
            }, token);
            token.ThrowIfCancellationRequested();
            if(generation!=relatedGeneration||!ReferenceEquals(current,session))return;
            RelatedList.ItemsSource=rows;RelatedStatus.Text=rows.Length==0?"No recorded relationships":$"{rows.Length} relationships";
        }
        catch(OperationCanceledException){}
        catch(Exception error){if(generation==relatedGeneration)RelatedStatus.Text=error.Message;}
    }
    private async void RelatedLoad_Click(object sender, RoutedEventArgs e) => await TrackJobAsync(async () =>
    {
        if (session is not { } current || CurrentRow is not { } row) return;
        var navigation = navigationGeneration;
        using var own = CancellationTokenSource.CreateLinkedTokenSource(navigationCancellation.Token);
        jobCancellation = own;
        SetBusy(true, "Loading relationships…");
        try
        {
            await current.LoadCatalogAsync(own.Token);
            if (ReferenceEquals(session, current) && CurrentRow?.Identity == row.Identity) await RefreshRelatedAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { WorkflowDiagnostics.Failure("Audio.Relationships", error); RelatedStatus.Text = error.Message; }
        finally
        {
            if (ReferenceEquals(jobCancellation, own)) jobCancellation = null;
            SetBusy(false, navigation == navigationGeneration && ReferenceEquals(session, current) && currentView == "audio"
                ? audioResultStatus : StatusText.Text);
        }
    });
    private static string RelatedLabel(AudioExplorerSession current,AssetRelationship link)
    {
        if (AudioRelationshipPresentation.EventLabel(link, current.Catalog.Events) is {} eventLabel) return eventLabel;
        var target=link.NavigationTarget;
        if(target is not null)
        {
            var media = current.ResolveSelection([target]);
            if (media.Count == 1) return media[0].Label;
            if (media.Count > 1) return string.Join(" / ", media.Select(row => row.Label).Distinct()) + " · Ambiguous";
        }
        if(target is not null&&current.Catalog.Banks.FirstOrDefault(bank=>bank.Identity==target) is{}bank)
            return current.Banks.FirstOrDefault(choice=>choice.Key==bank.Key)?.Label??"Bank";
        return link.Kind switch{AssetRelationshipKind.Container=>"Container",AssetRelationshipKind.Member=>"Bank",AssetRelationshipKind.Media=>"Audio",AssetRelationshipKind.Event=>"Event",AssetRelationshipKind.Dependency=>"Playback reference",_=>link.Kind.ToString()};
    }
    private async void Related_DoubleClick(object sender,MouseButtonEventArgs e)
    {
        if(RelatedList.SelectedItem is not RelatedRow row||row.Relationship.NavigationTarget is not{}target||session is not{}current)return;
        try
        {
            var navigation=BeginNavigation();
            if(current.ResolveSelection([target]).Count>0){await NavigateDiscoveryAsync("audio",target,navigation.Generation,navigation.Token);return;}
            var controller=new BrowserController(new WpfUiDispatcher(Dispatcher),cache.Location);
            var window=new MainWindow(controller){Owner=this};advancedWindows.Add((window,controller));window.Closed+=(_,_)=>advancedWindows.RemoveAll(item=>ReferenceEquals(item.Window,window));window.Show();
            AttachInspectors(window);
            await controller.OpenAsync(current.Snapshot.IndexPath,navigation.Token);
            if(target.Ordinal<0||target.Ordinal>=current.Snapshot.Records.Count)return;
            var record=current.Snapshot.Records[(int)target.Ordinal];await controller.QueryAsync(new(Type:record.Type,Id:record.Id,Package:record.Package),navigation.Token);controller.Focus(record);
        }
        catch(OperationCanceledException){}catch(Exception error){NavigationError(error);}
    }
    private sealed record RelatedRow(string Label,string Status,AssetRelationship Relationship);
}
