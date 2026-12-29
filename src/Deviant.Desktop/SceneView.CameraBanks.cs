using System.Windows;
using System.Windows.Controls;
using Deviant.Browser;
using Deviant.Formats.Narrative;

namespace Deviant.Desktop;
public partial class SceneView
{
    private CameraSystemBankCensus? cameraBanks;
    private bool cameraBankActive;
    private sealed record CameraBankRow(CameraSystemBankHeader Bank)
    {
        public string Label=>$"#{Bank.Identity.Ordinal} - v{Bank.Version} - {Bank.DeclaredZoneEntries} declared zones - first: {Bank.FirstZone?.Name??"(unqualified)"}";
    }
    public CameraSystemBankCensus? CurrentCameraBanks=>cameraBanks;
    public async Task ReadCameraBanksAsync(CancellationToken token=default)
    {
        if(token.IsCancellationRequested||session is not {} current)return;
        if(!schemaTask.IsCompleted){await schemaTask;return;}
        if(cameraBanks is not null){try{cameraBanks.EnsureCurrent(current.Snapshot);return;}catch{ReleaseCameraBanks();}}
        using var own=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);schemaCancellation=own;
        schemaTask=ReadCameraBanksCoreAsync(current,own);
        try{await schemaTask;}finally{if(ReferenceEquals(schemaCancellation,own))schemaCancellation=null;schemaTask=Task.CompletedTask;}
    }
    private async Task ReadCameraBanksCoreAsync(ISceneCatalogSession current,CancellationTokenSource own)
    {
        CameraSystemBankCensus? candidate=null;schemaActive=true;cameraBankActive=true;schemaProgress=null;activityTerminalStage=null;
        UpdateSchemaButtons();UpdateLoadingProgress();CameraBankStatus.Text="Reading camera-system bank metadata only.";
        try
        {
            using var foreground=ForegroundWorkProvider?.Invoke();if(BackgroundDrainProvider is {} drain)await drain(own.Token);
            var budget=LinkedScriptBudgetProvider?.Invoke()??new AssetMemoryBudget();
            candidate=await Task.Run(()=>CameraSystemBankIndex.ReadAsync(current.Snapshot,budget,own.Token),own.Token);
            own.Token.ThrowIfCancellationRequested();if(!ReferenceEquals(current,session))return;
            cameraBanks=candidate;candidate=null;
            int named=cameraBanks.Banks.Count(b=>b.FirstZone!=null);
            CameraBankStatus.Text=$"{cameraBanks.Banks.Count}/{cameraBanks.Candidates} exact bank headers; {cameraBanks.Banks.Sum(b=>b.DeclaredZoneEntries):N0} declared first-collection entries, {named} first-zone names qualified. Remaining nested records unknown. Header metadata only; no inferred action or scene-camera links.";
            if(cameraBanks.Diagnostics.Count>0)CameraBankStatus.Text+="\n"+string.Join("\n",cameraBanks.Diagnostics.Take(3));
            FilterCameraBanks();
        }
        catch(OperationCanceledException){CameraBankStatus.Text="Camera bank census cancelled; no partial result retained.";}
        catch(Exception error){CameraBankStatus.Text=$"Camera bank census unavailable: {error.Message}";}
        finally{candidate?.Dispose();cameraBankActive=false;schemaActive=false;schemaProgress=null;UpdateSchemaButtons();UpdateLoadingProgress();}
    }
    private void ReleaseCameraBanks()
    {
        cameraBanks?.Dispose();cameraBanks=null;
        if(CameraBankRows is null)return;
        CameraBankRows.ItemsSource=null;CameraBankDetails.Text="";
        CameraBankStatus.Text="Inspect archived camera-system bank headers and first-zone names on demand.";UpdateCameraBankButtons();
    }
    private void UpdateCameraBankButtons()
    {
        if(IndexCameraBanksButton is null||CancelCameraBanksButton is null)return;
        IndexCameraBanksButton.IsEnabled=session is not null&&!schemaActive&&cameraBanks is null;CancelCameraBanksButton.IsEnabled=cameraBankActive;
    }
    private void FilterCameraBanks()
    {
        if(CameraBankSearch is null||CameraBankRows is null)return;var term=CameraBankSearch.Text.Trim();
        CameraBankRows.ItemsSource=cameraBanks?.Banks.Select(b=>new CameraBankRow(b)).Where(r=>term.Length==0||r.Label.Contains(term,StringComparison.OrdinalIgnoreCase)).ToArray();
    }
    private async void IndexCameraBanks_Click(object sender,RoutedEventArgs e)=>await ReadCameraBanksAsync();
    private void CancelCameraBanks_Click(object sender,RoutedEventArgs e){if(cameraBankActive)schemaCancellation?.Cancel();}
    private void CameraBankSearch_Changed(object sender,TextChangedEventArgs e)=>FilterCameraBanks();
    private void CameraBankSelection_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(CameraBankDetails is null)return;CameraBankDetails.Text="";
        if(CameraBankRows.SelectedItem is not CameraBankRow row||cameraBanks is null||session is not {} current)return;
        try{cameraBanks.EnsureCurrent(current.Snapshot);}catch(Exception error){ReleaseCameraBanks();CameraBankStatus.Text=error.Message;return;}
        var b=row.Bank;var text=new System.Text.StringBuilder();
        text.AppendLine($"Archive ordinal {b.Identity.Ordinal}; native type 4254 CAMERA_SYSTEM_BANK; CSB_CHK_ v{b.Version}");
        text.AppendLine($"Declared first zone collection count: {b.DeclaredZoneEntries}; not individually decoded.");
        text.AppendLine($"First object class: {b.FirstObjectType?.ToString()??"(none)"}; declared layers {b.FirstObjectClassCount?.ToString()??"(none)"}");
        if(b.FirstZone is {} z)
        {
            text.AppendLine($"First zone ONLY: {z.Name} @ {z.NameExtent.Offset}+{z.NameExtent.Length}");
            text.AppendLine($"Stored MPA_CHK pair {z.StoredMPAReference.Type}/{z.StoredMPAReference.Id} @ {z.StoredMPAReference.Extent.Offset}+8 (raw reference, no inferred target)");
            text.AppendLine($"Raw SFE_LOAD flag {z.SafeLoadRaw}; SCPT_DAT word 0x{z.ScriptRawWord:X8}; qualified prefix {z.PrefixExtent.Offset}+{z.PrefixExtent.Length}");
            text.AppendLine($"Remaining nested data unknown: {z.RemainingUnknown.Offset}+{z.RemainingUnknown.Length}");
        }
        else text.AppendLine($"First zone name unqualified: {b.FirstZoneDiagnostic??"No qualified first-zone prefix."}\nNested data unknown: {b.UnqualifiedNestedPayload.Offset}+{b.UnqualifiedNestedPayload.Length}");
        text.AppendLine("Exact stored common references (not resolved targets):");
        foreach(var r in b.CommonReferences.Take(128))text.AppendLine($"{r.Type}/{r.Id}; trailer 0x{r.Trailer:X2}; @ {r.Extent.Offset}+{r.Extent.Length}");
        if(b.CommonReferences.Count>128)text.AppendLine($"{b.CommonReferences.Count-128} further stored pairs retained.");
        text.AppendLine("No action-to-zone or zone-to-scene-camera linkage established.");CameraBankDetails.Text=text.ToString();
    }
}
