namespace Deviant.Browser;

/// <summary>One approval and one temporary budget lease for an in-flight scene.</summary>
internal sealed class SceneLoadContinuation
{
    private readonly object gate = new();
    private readonly AssetMemoryBudget budget;
    private readonly RenderResourceGroup resources;
    private readonly Func<string, CancellationToken, Task<bool>>? confirm;
    private readonly CancellationToken token;
    private Task<bool>? pending;
    private int approved;

    public SceneLoadContinuation(SceneRenderRequest request, AssetMemoryBudget budget,
        RenderResourceGroup resources, CancellationToken token)
    {
        this.budget = budget; this.resources = resources; this.token = token;
        confirm = request.ContinueLargeLoadAsync;
        if (request.AllowLargeData)
        {
            resources.Add(budget.AllowLargeSceneLoad());
            approved = 1;
        }
    }

    public bool IsApproved => Volatile.Read(ref approved) != 0;
    public bool CanAsk => confirm is not null;

    public bool TryApproveMemory(AssetMemoryAdmission denied)
    {
        // A request impossible even under an approved limit must fail without prompting.
        if (denied.MaximumBytes >= 2L * 1024 * 1024 * 1024 ||
            denied.RequestedBytes > 2L * 1024 * 1024 * 1024 - denied.UsedBytes) return false;
        return TryApprove($"The {denied.Category} exceeds the current asset limit. Temporarily allow up to 2 GiB for this scene?");
    }

    public bool TryApprove(string reason) => AskAsync(reason).GetAwaiter().GetResult();

    public Task<bool> AskAsync(string reason)
    {
        token.ThrowIfCancellationRequested();
        if (IsApproved) return Task.FromResult(true);
        if (confirm is null) return Task.FromResult(false);
        lock (gate) return pending ??= ConfirmAsync(reason);
    }

    private async Task<bool> ConfirmAsync(string reason)
    {
        // The UI callback must not inherit a synchronous admission handler.
        using var suspended = budget.UseAdmission(null);
        if (!await confirm!(reason, token).ConfigureAwait(false))
            throw new OperationCanceledException("The scene continuation was declined.", token);
        token.ThrowIfCancellationRequested();
        resources.Add(budget.AllowLargeSceneLoad());
        Volatile.Write(ref approved, 1);
        return true;
    }
}
