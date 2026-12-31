// 仅隔离演示实例。真实 XAML 离屏布局，不发送系统按键、不打开应用、不加载用户配置。
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Pane.Contracts;
using Pane.Hosting;
using Pane.Settings;
using Pane.Views;
using Windows.System;

namespace Pane
{
    public sealed partial class App
    {
        async Task ProbeAppLibraryZoom(string mode)
        {
            try
            {
                string data = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(output)!, "data"));
                if (!demo || shell != null || !controlsEnabled || !String.Equals(Path.GetFullPath(Store.DirectoryPath), data, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Zoom probe requires a separate demo directory.");
                if (mode == "preview")
                {
                    // 手动体验仅替换本次演示实例的样本。没有打开应用、执行底栏操作或修改真实布局的入口。
                    var preview = new AppLibraryView(ZoomLibrary(data), new(_ => Task.CompletedTask, null, null, _ => Task.CompletedTask));
                    Store.Update(s => s with { AppLibrary = s.AppLibrary with { Arrange = AppLibraryArrange.Custom } });
                    RemoveModulePanel(ModuleIds.AppLibrary);
                    AddModulePanel(ModuleIds.AppLibrary, "Pane Sakura", preview, preview, PanelPlacement.Center);
                    var host = panels[ModuleIds.AppLibrary];
                    host.Hidden += (_, _) => File.WriteAllText(output + ".zoom-closed", "");
                    Command("show-app-library");
                    File.WriteAllText(output + ".zoom-preview", $"{host.Shown} {Store.Current.AppLibrary.IconSize}");
                    return;
                }
                var original = Store.Current;
                var log = new List<string>();
                try
                {
                    var theme = Enum.TryParse<ThemeMode>(Environment.GetEnvironmentVariable("PANE_THEME"), true, out var t) ? t : original.General.Theme;
                    Store.Save(original with { AppLibrary = new(Arrange: AppLibraryArrange.Custom), General = original.General with { Theme = theme } });
                    var lib = ZoomLibrary(data);
                    var view = new AppLibraryView(lib, new(_ => Task.CompletedTask, null, null, _ => Task.CompletedTask));
                    using var panel = new GlassPanel("library-zoom", view, view, Glass) { Placement = PanelPlacement.Center };
                    if (mode == "input")
                    {
                        Diagnostics.SetupProbe.RequireHiddenDesktop();
                        await ProbeZoomMessages(panel, view, log);
                        File.WriteAllLines(output + ".zoom-result", log);
                        return;
                    }
                    view.OnShowing(new(0, null, false));
                    panel.Prepare();
                    await Task.Delay(400);
                    view.ProbeLoadAll();
                    await Task.Delay(350);
                    if (theme == ThemeMode.Dark && view.ActualTheme != ElementTheme.Dark || theme == ThemeMode.Light && view.ActualTheme != ElementTheme.Light)
                        throw new Exception("Unexpected library theme " + view.ActualTheme);
                    log.Add("PASS theme=" + view.ActualTheme);
                    await view.CheckLibraryZoom(Store, log, key => SmartSnapshot(view, key));
                    var settings = new SettingsView();
                    using var host = new GlassPanel("library-zoom-settings", settings, settings, Glass, true);
                    settings.ShowSection("applibrary");
                    host.Prepare();
                    await Task.Delay(450);
                    await SmartSnapshot(settings, "zoom-settings");
                    log.Add("PASS settings");
                }
                finally { Store.Save(original); }
                File.WriteAllLines(output + ".zoom-result", log);
            }
            catch (Exception error) { File.WriteAllText(output + ".zoom-error", error.ToString()); }
        }

        async Task ProbeZoomMessages(GlassPanel panel, AppLibraryView view, List<string> log)
        {
            panel.TickRequested += WakeFrames;
            panel.Show(true);
            await Task.Delay(550);
            panel.Tick();
            await Task.Delay(300);
            var target = panel.ZoomInputWindow;
            if (!panel.Shown || target == 0 || !Native.IsChild(panel.Input, target)) throw new InvalidOperationException("No test window");
            Native.GetWindowRect(target, out var bounds);
            double scale = (bounds.Right - bounds.Left) / view.ActualWidth;
            async Task Wheel(int x, int y, bool ctrl, int delta, int expected)
            {
                var old = new byte[256];
                if (!GetKeyboardState(old)) throw new InvalidOperationException("Test thread keyboard state");
                var state = new byte[256];
                if (ctrl) state[0x11] = state[0xA2] = 0x80;
                int clientX = (int)(x * scale), clientY = (int)(y * scale);
                int point = ((bounds.Top + clientY) << 16) | ((bounds.Left + clientX) & 0xffff);
                // 仅测试线程、该实例自己的 XAML 子窗，不向系统发送按键。
                try
                {
                    if (!SetKeyboardState(state)) throw new InvalidOperationException("Cannot set test thread modifiers");
                    if (delta == 0)
                    {
                        var focus = Native.GetFocus();
                        if (focus == 0 || !Native.IsChild(panel.Input, focus)) throw new InvalidOperationException("No keyboard focus in test library");
                        SendMessageW(focus, 0x100, 0x30, 1);
                        SendMessageW(focus, 0x101, 0x30, unchecked((nint)0xC0000001));
                    }
                    else
                    {
                        SendMessageW(target, 0x200, 0, (clientY << 16) | (clientX & 0xffff));
                        SendMessageW(y == 30 ? panel.Input : target, 0x20A, (delta << 16) | (ctrl ? 8 : 0), point);
                    }
                }
                finally { SetKeyboardState(old); }
                await Task.Delay(480);
                int saved = Store.Current.AppLibrary.IconSize;
                if (saved != expected) throw new Exception($"Ctrl={ctrl}, delta={delta}, expected {expected}, got {saved}");
                log.Add($"PASS native x={x} y={y} ctrl={ctrl} delta={delta} saved={saved}");
            }
            await Wheel(80, 110, false, 120, 52);
            await Wheel(80, 110, true, 120, 56);
            await Wheel(420, 460, true, 480, 72);
            await Wheel(480, 260, true, -120, 68);
            await Wheel(480, 30, true, 120, 72);
            await Wheel(0, 0, true, 0, 52);
            panel.Hide();
            await Task.Delay(350);
            panel.Tick();
            log.Add("PASS native input");
        }

        // 可选的本地样本：每行是一个分类及其显示名（制表符分隔），图标按行列编号。没有样本时使用合成数据。
        static IconLibrary ZoomLibrary(string data)
        {
            string file = Path.Combine(data, "folders.tsv");
            var rows = File.Exists(file) ? File.ReadAllLines(file) :
                Enumerable.Range(1, 18).Select(i => $"Group {i}\tA\tB\tC\tD").ToArray();
            var folders = new List<AppLibraryFolder>();
            var apps = new List<AppLibraryApp>();
            var hidden = new HashSet<string>();
            int i = 0;
            foreach (string row in rows)
            {
                var labels = row.Split('\t');
                var ids = new List<string>();
                for (int j = 1; j < labels.Length; j++)
                {
                    string id = $"app:zoom-{i}-{j}";
                    var path = Path.Combine(data, $"{i}-{j}.png");
                    var glyph = (j % 4) switch { 1 => "note", 2 => "refresh", 3 => "history", _ => "clipboard" };
                    var kind = labels[j] == "*" ? LauncherItemKind.Action : LauncherItemKind.App;
                    var item = new LauncherItem(id, kind, LauncherGroups.Applications, labels[j], null, new(glyph, File.Exists(path) ? path : null));
                    apps.Add(new(item, labels[j], 'A', null));
                    ids.Add(id);
                }
                folders.Add(new($"folder:zoom-{i++}", labels[0], ids, false));
            }
            string hiddenPath = Path.Combine(data, "hidden-count.txt");
            int hiddenCount = File.Exists(hiddenPath) ? Math.Clamp(int.Parse(File.ReadAllText(hiddenPath)), 0, 2000) : 80;
            for (int j = 0; j < hiddenCount; j++)
            {
                string id = "app:hidden-" + j;
                hidden.Add(id);
                apps.Add(new(new(id, LauncherItemKind.App, LauncherGroups.Applications, $"Hidden {j}", null, new("app")), "hidden", 'H', null));
            }
            return new IconLibrary(apps) { Current = new(apps, folders, [.. folders.Select(f => f.Id)], hidden, true) };
        }
    }
}

namespace Pane.Hosting
{
    public sealed partial class GlassPanel
    {
        internal nint ZoomInputWindow => childWindow;
    }
}

namespace Pane.Views
{
    public sealed partial class AppLibraryView
    {
        internal async Task CheckLibraryZoom(SettingsStore store, List<string> log, Func<string, Task> capture)
        {
            void Check(bool ok, string name)
            {
                if (!ok) throw new Exception("Zoom probe: " + name);
                log.Add("PASS " + name);
            }
            bool GridMatches(int size) => tiles.Count == 18 && tiles.Select(t => t.At.Y).Distinct().Count() == 2 &&
                tiles.Take(9).Select(t => t.At.X).Distinct().Count() == 9 &&
                tiles.All(t => t.Icon.Width == size && t.At.Height == CellHeight && t.At.Width >= size &&
                    t.Icon.Children is [Border, Grid g] && g.ColumnDefinitions[0].Width.Value == MiniSize);
            const VirtualKeyModifiers ctrl = VirtualKeyModifiers.Control;
            Check(GridMatches(52), $"default 9x2 size={iconSize} visible={tiles.Count} width={Scroller.ActualWidth}");
            var ids = tiles.Select(t => t.Id).ToArray();
            Select(15, scroll: false, animate: false);
            await Task.Delay(160);
            await capture("zoom-default");
            Check(!ZoomWheel(VirtualKeyModifiers.None, false, 120) && !ZoomWheel(ctrl, true, 120) &&
                  !ZoomWheel(ctrl | VirtualKeyModifiers.Shift, false, 120) && ZoomPanel.Visibility == Visibility.Collapsed, "unmodified/horizontal pass through");
            Check(ZoomWheel(ctrl, false, 60) && iconSize == 52 && ZoomWheel(ctrl, false, 60) && iconSize == 56, "precision wheel");
            for (int i = 0; i < 4; i++) ZoomWheel(ctrl, false, 120);
            Check(GridMatches(72) && selected == 15 && !showHidden && ids.SequenceEqual(tiles.Select(t => t.Id)) &&
                  ZoomPanel.Visibility == Visibility.Visible && zoomSlider?.Value == 72, "9x2 72 order hidden selection slider");
            Check(store.Current.AppLibrary.IconSize == 52, "debounce");
            await Task.Delay(520);
            await capture("zoom-72");
            Check(store.Current.AppLibrary.IconSize == 72, "saved");
            await Task.Delay(1550);
            Check(ZoomPanel.Visibility == Visibility.Collapsed && GridMatches(72), "auto dismiss");
            await capture("zoom-clean");
            using (File.Open(Path.Combine(store.DirectoryPath, "settings.json.tmp"), FileMode.Create, FileAccess.Write, FileShare.None))
            {
                SetZoom(80);
                SaveZoom();
                Check(GridMatches(72) && zoomSlider?.Value == 72 && store.Current.AppLibrary.IconSize == 72, "write failure rollback");
            }
            ZoomWheel(ctrl, false, 2000);
            Check(GridMatches(84) && !ZoomIn.IsEnabled, "9x2 maximum");
            await Task.Delay(160);
            await capture("zoom-maximum");
            ZoomWheel(ctrl, false, -4000);
            Check(GridMatches(40) && !ZoomOut.IsEnabled, "9x2 minimum");
            SetZoom(AppLibraryIconSize.Default);
            Check(GridMatches(52) && !ZoomReset.IsEnabled, "reset");
            OpenFolder(ids[0]);
            await Task.Delay(480);
            ZoomWheel(ctrl, false, 600);
            await Task.Delay(400);
            Check(openFolder == ids[0] && cardTiles.Count > 0 && cardTiles.All(t => t.Icon.Width == 72 && t.At.Height == CellHeight), "folder zoom");
            await capture("zoom-folder");
            HideZoom();
            CloseFolder(reselect: true, render: true);
            await Task.Delay(350);
            Input.Text = snap.Apps[0].Item.Title;
            await Task.Delay(150);
            ZoomWheel(ctrl, false, 120);
            Check(Searching && tiles.Count > 0 && tiles.All(t => t.Icon.Width == 76), "search");
            Input.Text = "";
            await Task.Delay(150);
            SetMode(false, false);
            ZoomWheel(ctrl, false, -120);
            Check(letterCells.Count > 0 && letterCells.Values.All(c => c.Height == CellHeight), "alphabet");
            SetMode(true, false);
            showHidden = true;
            Render(false);
            Scroller.ChangeView(null, 250, null, true);
            await Task.Delay(200);
            ZoomWheel(ctrl, false, 120);
            await Task.Delay(120);
            Check(Scroller.VerticalOffset > 200 && tiles.Any(t => t.Hidden && t.Icon.Width == 76), "scroll/hidden");
            ZoomWheel(ctrl, false, -120);
            OnHidden();
            Check(store.Current.AppLibrary.IconSize == 72 && !zoomDirty && !zoomDismiss.IsRunning && !zoomSave.IsRunning, "flush on hide");
            OnShowing(new(0, null, false));
            await Task.Delay(200);
            Check(GridMatches(72) && ZoomPanel.Visibility == Visibility.Collapsed, "reopen");
            Width = 480;
            await Task.Delay(250);
            ZoomWheel(ctrl, false, 360);
            Check(tiles.Count == 18 && tiles.All(t => t.At.Right <= Scroller.ActualWidth && t.Icon.Width == 84), "narrow no clipping");
            OnHidden();
            store.TrySaveLibraryIconSize(72);
        }
    }
}
