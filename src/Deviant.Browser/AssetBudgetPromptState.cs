using Deviant.Catalog;
using Deviant.Core;

namespace Deviant.Browser;

/// <summary>Only a terminal, measured admission failure can consume the one session offer.</summary>
public sealed class AssetBudgetPromptState
{
    private int offered;
    public int? TryOffer(Exception error, int currentMiB, int configuredMiB, SystemRamSnapshot ram)
    {
        if (configuredMiB != currentMiB || error is not ArchiveException { Code: "AssetMemoryLimit" } archive ||
            archive.Data["MemoryAdmission"] is not AssetMemoryAdmission admission ||
            admission.MaximumBytes != currentMiB * 1048576L ||
            AssetMemorySettings.SuggestIncrease(currentMiB, admission.UsedBytes, admission.RequestedBytes, ram) is not int suggested)
            return null;
        return Interlocked.Exchange(ref offered, 1) == 0 ? suggested : null;
    }
    public string? TryExplain(Exception error, int currentMiB, int configuredMiB, SystemRamSnapshot ram)
    {
        if (error is not ArchiveException { Code: "AssetMemoryLimit" } archive ||
            archive.Data["MemoryAdmission"] is not AssetMemoryAdmission admission ||
            admission.MaximumBytes != currentMiB * 1048576L || admission.UsedBytes < 0 || admission.RequestedBytes <= 0 ||
            (configuredMiB == currentMiB && AssetMemorySettings.SuggestIncrease(currentMiB, admission.UsedBytes, admission.RequestedBytes, ram) is not null))
            return null;
        if (Interlocked.Exchange(ref offered, 1) != 0) return null;
        if (configuredMiB != currentMiB)
            return $"The current asset budget is {currentMiB:N0} MiB. You already saved {configuredMiB:N0} MiB; restart Deviant before retrying.";
        if (currentMiB >= AssetMemorySettings.MaximumMiB)
            return $"The asset budget is already at the supported maximum of {currentMiB:N0} MiB. Close other asset previews or choose a smaller model, detail level, or scene region before retrying.";
        return $"The operation exceeded the current {currentMiB:N0} MiB asset budget. No safe higher budget can be suggested from the available system RAM and supported limits. Close other asset previews or apps, or choose a smaller asset or scene region. You can review the limit under Cache & memory.";
    }
}
