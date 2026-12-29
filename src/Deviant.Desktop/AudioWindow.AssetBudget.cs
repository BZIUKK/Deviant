using System.Windows;
using System.Windows.Threading;
using Deviant.Browser;
using Deviant.Catalog;

namespace Deviant.Desktop;

public partial class AudioWindow
{
    private readonly AssetBudgetPromptState budgetPrompts = new();

    private void OfferAssetBudgetChange(Exception error)
    {
        // Called only from terminal user-facing errors, never from Reserve or background recovery.
        if (error is not Deviant.Core.ArchiveException { Code: "AssetMemoryLimit" }) return;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
        {
            if (!IsLoaded || closingInProgress || renderMemoryBudget is not { } budget) return;
            if (parkedScene is { } parked && ReferenceEquals(parked.MemoryBudget, budget) &&
                error.Data["MemoryAdmission"] is AssetMemoryAdmission admission &&
                admission.MaximumBytes == budget.MaximumBytes && admission.RequestedBytes <= admission.MaximumBytes)
            {
                const string reason = "Scene released to free asset memory. Retry the requested operation.";
                EvictParkedScene(reason);
                await sceneNavigationDrain;
                StatusText.Text = reason;
                return;
            }
            int current = (int)(budget.MaximumBytes / 1048576L);
            var ram = SystemRamSnapshot.Capture();
            if (budgetPrompts.TryOffer(error, current, cache.AssetMemoryMiB, ram) is not int suggested)
            {
                if (budgetPrompts.TryExplain(error, current, cache.AssetMemoryMiB, ram) is { } explanation)
                    MessageBox.Show(this, explanation, "Asset memory budget", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var decision = MessageBox.Show(this,
                $"The requested asset operation exceeded its {current:N0} MiB memory budget. Based on currently available system RAM, {suggested:N0} MiB is a reasonable higher limit.\n\nSave this limit for the next Deviant restart? This operation will not retry automatically. No keeps the existing setting. You can also change the limit in Cache & memory.",
                "Asset memory budget", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (decision != MessageBoxResult.Yes) return;
            try
            {
                await cache.SetAssetMemoryAsync(suggested);
                HomeStatus.Text = StatusText.Text = $"Asset budget {suggested:N0} MiB saved. Restart Deviant before retrying.";
            }
            catch (Exception saveError) { MessageBox.Show(this, saveError.Message, "Asset memory settings"); }
        }));
    }
}

public partial class CharactersView
{
    internal Action<Exception>? AssetBudgetFailure { get; set; }
}
public partial class SceneView
{
    internal Action<Exception>? AssetBudgetFailure { get; set; }
}
