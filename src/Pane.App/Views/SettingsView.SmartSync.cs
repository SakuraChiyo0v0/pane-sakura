using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Pane.Contracts;
using Pane.Localization;
using Pane.Services;

namespace Pane.Views;

public sealed partial class SettingsView
{
    void RenderSmartSync()
    {
        var sync = FreeSync ?? (Environment.GetEnvironmentVariable("PANE_DEMO") == "1" ? DesignData.SyncSample.Shared : null);
        if (sync == null) return;
        ObserveSync(sync);
        var rows = new List<FrameworkElement>();
        bool connected = sync.Options.Backend != SyncBackendKind.Cloud && sync.Library != null;
        void Setup()
        {
            SyncFormReset();
            syncPick = connected ? sync.Options.Backend : SyncBackendKind.WebDav;
            syncOnlySmart = !connected;
            ShowSection("data");
        }
        if (!connected || !sync.Options.Enabled)
        {
            var setup = Button(Strings.Smart_Setup,null,Setup);
            AutomationProperties.SetAutomationId(setup,"smart-sync-setup");
            rows.Add(Row(Strings.Smart_Sync, connected ? Strings.Smart_Paused : Strings.Smart_SetupHint,setup));
        }
        else
        {
            rows.Add(SmartSyncSwitch(sync));
            if (sync.Options.SyncSmart)
            {
                var settings = app.Store.Current with { SyncOptions=sync.Options };
                foreach (var file in SmartScript.Candidates(settings,app.Store.DirectoryPath))
                {
                    var toggle = Switch(file.Approved(settings), allow => ChangeSmartSync(sync, options =>
                    {
                        var scripts = new Dictionary<string,string>(options.SmartScripts ?? []);
                        if (allow) scripts[file.Id] = file.FilePath;
                        else scripts.Remove(file.Id);
                        return options with { SmartScripts=scripts.Count == 0 ? null : scripts };
                    }));
                    Enable(toggle,!syncBusy);
                    string name = Path.GetFileName(file.FilePath);
                    AutomationProperties.SetName(toggle, string.Format(Strings.Smart_ShareFile,name));
                    AutomationProperties.SetAutomationId(toggle,"smart-script-" + file.Id);
                    string detail = sync.UnavailableSmartScripts.Contains(file.Id)
                        ? file.FilePath + "\n" + Strings.Smart_Unavailable : file.FilePath;
                    rows.Add(Row(name,detail,toggle));
                }
                foreach (var conflict in sync.SmartConflicts)
                {
                    var title = conflict.Name.Length == 0 ? Strings.Smart_Order : conflict.Name;
                    void Choose(bool local) => _ = SyncRun(t => sync.ResolveSmartAsync(conflict,local,t));
                    var keep = Button(Strings.Smart_Keep,null,() => Choose(true));
                    var take = Button(Strings.Smart_Take,null,() => Choose(false));
                    Enable(keep,!syncBusy);
                    Enable(take,!syncBusy);
                    rows.Add(Row(title,Strings.Smart_Conflict,keep,take));
                }
                if (sync.State is SyncState.Paused or SyncState.Error)
                    rows.Add(Row(Strings.Smart_Paused,sync.ErrorCode == null ? null : SyncErrorText(sync.ErrorCode),
                        Button(Strings.Smart_Setup,null,Setup)));
            }
        }
        if (SyncErrorRow() is {} error) rows.Add(error);
        Group(null,rows.ToArray(),connected && sync.Options.Enabled && sync.Options.SyncSmart ? Strings.Smart_Trust : null);
    }

    FrameworkElement SmartSyncSwitch(ISyncService sync, bool inData = false)
    {
        var toggle = Switch(sync.Options.SyncSmart, on => ChangeSmartSync(sync, options => options with { SmartActions=on }));
        string title = inData ? Strings.Smart_Title : Strings.Smart_Sync;
        AutomationProperties.SetAutomationId(toggle,"smart-sync");
        AutomationProperties.SetName(toggle,title);
        Enable(toggle,!syncBusy);
        return Row(title, inData ? Strings.Smart_DataHint : Strings.Smart_SyncHint,toggle);
    }

    void ChangeSmartSync(ISyncService sync, Func<SyncOptions,SyncOptions> change) =>
        _ = SyncRun(async ct =>
        {
            await sync.ApplyAsync(change(sync.Options),ct);
            return new CloudResult();
        });
}
