using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Pane.Contracts;
using Pane.DesignData;
using Pane.Hosting;
using Pane.Localization;
using Pane.Services;
using Pane.Services.Cloud;
using Pane.Settings;
using Pane.Views;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.System;

// 只在独立演示实例的诊断通道运行。用真实 XAML 岛离屏渲染，不显示窗口或读取桌面。
namespace Pane
{
    public sealed partial class App
    {
        sealed class SmartRecorder : ISelectionActions
        {
            public string? Copy, Open;
            public Task CopyAsync(string text, CancellationToken token) { Copy = text; return Task.CompletedTask; }
            public Task OpenCustomAsync(SuperCustomAction action, SuperActionContext context, CancellationToken token)
            {
                Open = SuperOpenTarget.Prepare(action, context).FileName;
                return Task.CompletedTask;
            }
            public Task SearchWebAsync(string text, CancellationToken token) => throw new NotSupportedException();
            public Task ReplaceSelectionAsync(string text, nint window, CancellationToken token) => throw new NotSupportedException();
        }

        async Task ProbeSmart()
        {
            try
            {
                if (!string.Equals(Path.GetFullPath(Store.DirectoryPath), Path.GetFullPath(Path.Combine(Path.GetDirectoryName(output)!, "data")), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("smart probe requires its own data directory");
                var original = Store.Current;
                var log = new List<string>();
                try
                {
                    var theme = Enum.TryParse<ThemeMode>(Environment.GetEnvironmentVariable("PANE_THEME"),true,out var requested)
                        ? requested : original.General.Theme;
                    await SmartCases(original with { General=original.General with { Theme=theme } }, log);
                }
                finally { Store.Save(original); }
                File.WriteAllLines(output+".smart-result",log);
            }
            catch (Exception e) { File.WriteAllText(output+".smart-error",e.ToString()); }
        }

        async Task SmartCases(PaneSettings original, List<string> log)
        {
            var record = new SmartRecorder();
            var view = new SuperView(new AiSample(), record);
            using var panel = new GlassPanel("smart-cases",view,view,Glass,true);
            panel.Height = 260;
            var enabled = original.SuperPanel with { SmartEnabled = true };
            void Use(SuperPanelSettings p) => Store.Save(original with { SuperPanel = p });
            Use(enabled);
            foreach (var (key, text, dynamicCount) in new[] {
                ("plain", "今天天气真不错", 0), ("json", """{"name":"Sakura","age":18}""", 4),
                ("timestamp", "1798619677492", 3), ("lines","a\nb\na",1), ("encoded","hello%20world",1) })
            {
                view.SetSelection(new(text,0,SelectionFailure.None));
                var mode = view.KeyMode;
                view.OnShowing(new(0,null,false));
                panel.Prepare();
                await Task.Delay(220);
                if (key=="plain")
                {
                    var theme = view.ActualTheme;
                    if ((original.General.Theme==ThemeMode.Dark && theme!=ElementTheme.Dark) ||
                        (original.General.Theme==ThemeMode.Light && theme!=ElementTheme.Light))
                        throw new Exception("unexpected panel theme "+theme);
                    log.Add("actual theme="+theme);
                }
                log.Add(view.SmartCheck(key, mode, dynamicCount));
                await Task.Delay(300);
                await SmartSnapshot(view.SmartRoot, key);
                if (key == "json")
                {
                    if (record.Copy != null || record.Open != null) throw new Exception("match triggered action");
                    await view.SmartRun(6);
                    if (record.Copy != SuperRuleEngine.Transform("format", text)) throw new Exception("wrong copy");
                }
                view.OnHidden();
            }
            string[] names = [Strings.Smart_TimeAction, "JSON " + Strings.Smart_Format, Strings.Smart_Encoded, Strings.Smart_Unique];
            var scripts = names.Select((name, i) => new SuperCustomAction("sample"+i, name,"code",SuperCustomAction.Open)
                { Target="https://example.org/"+i+"?q={url_text}" }).ToArray();
            string[] ids = ["ai:translate","ai:summary","ai:polish","ai:explain","search","copy",
                .. scripts.Select(c => SuperActionIds.CustomPrefix + c.Id)];
            var migrated = enabled with { Actions = ids, CustomActions = scripts };
            Use(migrated);
            view.SmartMigration(ids);
            await Task.Delay(300);
            await SmartSnapshot(view.SmartRoot,"scripts");
            view.OnHidden();
            Use(migrated with { SmartEnabled=false });
            view.SmartLegacy(ids);
            log.Add("script reuse=4 legacy=10");
            var repo = new SuperCustomAction("releases", "Releases", "globe", SuperCustomAction.Open)
                { Target="https://github.com/{match:owner}/{match:repo}/releases" };
            var link = new SuperSmartRule("repo","GitHub","regex")
                { Pattern=@"^https://github\.com/(?<owner>[\w.-]+)/(?<repo>[\w.-]+)/?$", Actions=["custom:releases"] };
            Use(enabled with { CustomActions=[repo], SmartRules=[link] });
            var patch = SyncData.Leaves(Store.Current);
            if (patch.ContainsKey("SuperPanel.SmartRules") || patch.ContainsKey("SuperPanel.SmartEnabled"))
                throw new Exception("smart rules would sync");
            patch["SuperPanel.SmartRules"] = new System.Text.Json.Nodes.JsonArray();
            patch["SuperPanel.SmartEnabled"] = false;
            if (SyncData.Apply(Store.Current,patch).SuperPanel is not { SmartEnabled:true, SmartRules.Length:1 })
                throw new Exception("remote settings overrode local rules");
            log.Add("sync: smart fields excluded in both directions");
            view.SetSelection(new("https://github.com/demo/example",0,SelectionFailure.None));
            view.OnShowing(new(0,null,false));
            await view.SmartRun(6);
            if (record.Open!="https://github.com/demo/example/releases") throw new Exception("capture not delivered");
            view.OnHidden();
            Use(enabled with { SmartRules = [new("many","tools","contains") { Pattern="a",
                Actions=[.. SuperRuleEngine.Tools.Select(t=>SuperRuleEngine.Prefix + t)] }] });
            await view.SmartOverflow();
            await Task.Delay(250);
            await SmartSnapshot(view.SmartRoot,"more");
            view.OnHidden();
            log.Add("copy/captures=mocked overflow=9 files/home=ok");
            Use(enabled with { CustomActions=[repo] });
            var editor = new SettingsView();
            using (var host = new GlassPanel("smart",editor,editor,Glass,true))
            {
                editor.SmartPreview();
                host.Prepare();
                await Task.Delay(400);
                if (editor.ActualTheme!=view.ActualTheme) throw new Exception("editor theme mismatch");
                editor.SmartPosition();
                await Task.Delay(250);
                await SmartSnapshot(editor,"settings");
                host.Width = 900;
                host.Height = 730;
                editor.SmartPreview(link);
                host.Prepare();
                await Task.Delay(400);
                editor.SmartPosition(true);
                await Task.Delay(350);
                await SmartSnapshot(editor,"editor");
                await editor.SmartSaveCheck(link);
                log.Add("editor save/cancel/navigation=ok");
                if (Environment.GetEnvironmentVariable("PANE_DESIGN_SYNC_BACKEND") == "webdav")
                {
                    var sync = SyncSample.Shared;
                    var path = Path.Combine(Path.GetPathRoot(Store.DirectoryPath)!, "Examples", "Scripts", "format-text.py");
                    var options = sync.Options with { SmartActions=true, SmartScripts=new() { ["example"]=path } };
                    await sync.ApplyAsync(options, CancellationToken.None);
                    var action = new SuperCustomAction("example","Format","code","open") { Arguments=$"-I \"{path}\" {{text}}", Target="pythonw.exe" };
                    var rules = SuperSmartActions.Rules(enabled);
                    rules[0] = rules[0] with { Actions=["custom:example","smart:compact"] };
                    Store.Save(original with { SuperPanel=enabled with { SmartRules=rules, CustomActions=[action] }, SyncOptions=options });
                    editor.SmartSyncPreview();
                    await Task.Delay(450);
                    editor.SmartPosition(true);
                    await Task.Delay(300);
                    await SmartSnapshot(editor,"smart-sync");
                    await editor.CheckSmartSync(sync, path);
                    log.Add("smart sync interaction=ok");
                    if (sync.Library != null)
                    {
                        editor.SmartSyncPreview(data:true);
                        await Task.Delay(450);
                    }
                    await editor.CheckLocalDav();
                    await SmartSnapshot(editor,"dav-setup");
                    log.Add("smart sync settings=demo");
                }
            }
        }

        async Task SmartSnapshot(FrameworkElement element, string key)
        {
            var shot = new RenderTargetBitmap();
            await shot.RenderAsync(element);
            var pixels = (await shot.GetPixelsAsync()).ToArray();
            int background = element.ActualTheme == ElementTheme.Dark ? 30 : 245;
            for (int i=0;i<pixels.Length;i+=4)
            {
                int fill = (255-pixels[i+3])*background/255;
                for(int j=0;j<3;j++) pixels[i+j]=(byte)Math.Min(255,pixels[i+j]+fill);
                pixels[i+3]=255;
            }
            using var stream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,(uint)shot.PixelWidth,(uint)shot.PixelHeight,96,96,pixels);
            await encoder.FlushAsync();
            stream.Seek(0);
            using var file = File.Create(output+"."+key+".png");
            await stream.AsStreamForRead().CopyToAsync(file);
        }
    }
}

namespace Pane.Views
{
    public sealed partial class SettingsView
    {
        internal void SmartPreview(SuperSmartRule? link=null)
        {
            ShowSection("superpanel");
            smartPageOpen = true;
            smartDraft = link ?? SuperSmartActions.Rules(app.Store.Current.SuperPanel)[0];
            smartSample = link!=null ? "https://github.com/demo/example" : """{"name":"Sakura"}""";
            smartEdit = link!=null;
            Render(true);
        }

        internal void SmartSyncPreview(bool data=false)
        {
            if (data)
            {
                syncEditing=syncOnlySmart=true;
                syncPick=SyncBackendKind.WebDav;
                ShowSection("data");
                return;
            }
            ShowSection("superpanel");
            smartPageOpen=true;
            smartDraft=null;
            Render(true);
        }

        internal void SmartPosition(bool bottom=false)
        {
            navItems.Find(i=>ReferenceEquals(i.Tag,current))?.StartBringIntoView(new BringIntoViewOptions { AnimationDesired=false, VerticalAlignmentRatio=0.65 });
            if (bottom) Scroller.ChangeView(null,Scroller.ScrollableHeight,null,true);
        }

        static T? FindSmart<T>(DependencyObject node, string id) where T : FrameworkElement
        {
            if (node is T element && AutomationProperties.GetAutomationId(element)==id) return element;
            for (int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                if (FindSmart<T>(VisualTreeHelper.GetChild(node,i), id) is { } found) return found;
            return null;
        }

        async Task InvokeSmart(string id)
        {
            var button=FindSmart<Button>(Body,id) ?? throw new Exception("button missing: "+id);
            var peer = new ButtonAutomationPeer(button);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            await Task.Delay(480);
        }

        internal async Task CheckLocalDav()
        {
            var toggle = FindSmart<Controls.PaneSwitch>(Body,"sync-local-dav") ?? throw new Exception("local mode missing");
            toggle.Click();
            await Task.Delay(500);
            if (!syncLocalDav || syncDavUser!="" || syncDavPw!="" || syncDavUrl!="") throw new Exception("local mode retained remote fields");
        }

        internal async Task CheckSmartSync(ISyncService sync, string path)
        {
            if (sync.Library == null)
            {
                await InvokeSmart("smart-sync-setup");
                if (current.Id!="data" || syncPick!=SyncBackendKind.WebDav || !syncOnlySmart) throw new Exception("setup routing");
                return;
            }
            async Task Flip(string id,bool before)
            {
                var toggle = FindSmart<Controls.PaneSwitch>(Body,id);
                if (toggle == null || !toggle.IsEnabled || toggle.IsOn!=before) throw new Exception("switch state: "+id);
                toggle.Click();
                await Task.Delay(550);
            }
            await Flip("smart-script-example",true);
            if (sync.Options.SmartScripts!=null) throw new Exception("script revoke");
            await Flip("smart-script-example",false);
            if (sync.Options.SmartScripts?.GetValueOrDefault("example")!=path) throw new Exception("script authorize");
            await Flip("smart-sync",true);
            if (sync.Options.SyncSmart || FindSmart<Controls.PaneSwitch>(Body,"smart-script-example")!=null) throw new Exception("sync off");
            await Flip("smart-sync",false);
            if (!sync.Options.SyncSmart || FindSmart<Controls.PaneSwitch>(Body,"smart-script-example")?.IsOn!=true) throw new Exception("sync resume");
        }

        internal async Task SmartSaveCheck(SuperSmartRule link)
        {
            await InvokeSmart("SmartRuleSave");
            var saved = app.Store.Current.SuperPanel.SmartRules;
            if (saved is not {Length:5} || saved[^1].Pattern!=link.Pattern || smartDraft!=null) throw new Exception("editor save");
            var disk = new SettingsStore(app.Store.DirectoryPath,app.Store.Defaults);
            disk.Load();
            if (disk.Current.SuperPanel.SmartRules?.LastOrDefault()?.Pattern!=link.Pattern ||
                File.ReadAllText(Path.Combine(disk.DirectoryPath,"settings.json")).Contains("github.com/demo/example",StringComparison.Ordinal))
                throw new Exception("editor persistence or test text leaked");
            EditSmart(link with { Name="cancel" },true);
            await Task.Delay(550);
            await InvokeSmart("SmartRuleCancel");
            if (app.Store.Current.SuperPanel.SmartRules![^1].Name!=link.Name || smartDraft!=null || smartSample!="") throw new Exception("editor cancel");
            Navigate(current);
            await Task.Delay(350);
            if (smartPageOpen || SectionTitle.Visibility!=Visibility.Visible) throw new Exception("editor navigation");
        }
    }
    public sealed partial class SuperView
    {
        internal FrameworkElement SmartRoot => Root;
        internal Task SmartRun(int index) => Execute(index);

        internal void SmartMigration(string[] ids)
        {
            foreach (var (text, index) in new[] { ("ordinary", -1), ("1798619677492",6), ("a%20b",8), ("a\nb",9), ("{}",7) })
            {
                SetSelection(new(text,0,SelectionFailure.None));
                OnShowing(new(0,null,false));
                if (!items.Take(6).Select(a=>a.Info?.Id).SequenceEqual(ids.Take(6)) ||
                    (index == -1 ? items.Count != 6 : smartSplit!=6 || items[6].Info?.Id!=ids[index]))
                    throw new Exception("script binding "+index);
                if (index!=7) OnHidden();
            }
        }

        internal void SmartLegacy(string[] ids)
        {
            SetSelection(new("{}",0,SelectionFailure.None));
            OnShowing(new(0,null,false));
            if (smartLayout!=null || smartSplit!=0 || !items.Select(a=>a.Info?.Id).SequenceEqual(ids))
                throw new Exception("legacy actions");
            OnHidden();
        }

        internal async Task SmartOverflow()
        {
            SetSelection(new(null,0,SelectionFailure.Empty));
            if (pendingLayout!=null || KeyMode!=PanelKeyMode.SuperGrid) throw new Exception("home scene");
            SetSelection(new("a",0,SelectionFailure.None){Files=RenameSample.Photos});
            if (pendingLayout!=null || KeyMode==PanelKeyMode.SuperGrid) throw new Exception("file scene");
            SetSelection(new("a",0,SelectionFailure.None));
            OnShowing(new(0,null,false));
            if (smartSplit!=6 || items.Count!=12 || items[^1].Id!=MoreId) throw new Exception("overflow start");
            var ids=items.Skip(6).Take(5).Select(i=>i.Id).ToList();
            await Execute(items.Count-1);
            if (items.Count!=11 || selected!=6 || items[^1].Id!=MoreId) throw new Exception("overflow next");
            ids.AddRange(items.Skip(6).Take(4).Select(i=>i.Id));
            await Execute(items.Count-1);
            if (smartPage!=0 || !ids.SequenceEqual(SuperRuleEngine.Tools.Select(t=>SuperRuleEngine.Prefix+t))) throw new Exception("overflow wrap");
        }
        internal string SmartCheck(string key, PanelKeyMode mode, int expected)
        {
            var detail = $"{key} {mode} {smartSplit} {Root.ActualWidth}x{Root.ActualHeight} {string.Join(",",items.Select(x=>x.Id))}";
            if (mode != (expected == 0 ? PanelKeyMode.Super : PanelKeyMode.SuperRows) || smartSplit != (expected == 0 ? 0 : 6)
                || items.Count != 6+expected || items.Any(x=>x.ItemWidth!=56))
                throw new InvalidOperationException(detail);
            if (expected > 0)
            {
                Select(5);
                HandleKey(VirtualKey.Down,false);
                if (selected != items.Count-1) throw new InvalidOperationException("down: " + detail);
                HandleKey(VirtualKey.Up,false);
                if (selected != expected-1) throw new InvalidOperationException("up: " + detail);
                Select(6);
            }
            return detail;
        }
    }
}
