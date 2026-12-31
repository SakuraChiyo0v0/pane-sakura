using System.Text.Json;
using System.Text.Json.Nodes;
using Pane.Settings;

static class AppLibraryZoomTests
{
    internal static int Run(PaneSettings defaults)
    {
        int count = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception("AppLibrary zoom: " + label);
            count++;
        }

        var layout = new AppLibraryLayout([new("folder:test", "Apps", ["a", "b"], false)], ["folder:test", "c"], ["c"], []);
        var initial = defaults with { AppLibrary = new(Arrange: AppLibraryArrange.Custom) { Layout = layout } };
        var old = JsonSerializer.SerializeToNode(initial, SettingsJson.Default.PaneSettings)!.AsObject();
        old["AppLibrary"]!.AsObject().Remove("IconSize");
        var loaded = old.Deserialize(SettingsJson.Default.PaneSettings)!;
        Check(loaded.AppLibrary.IconSize == 52, "legacy settings");
        foreach (var (input, expected) in new[] { (int.MinValue, 40), (41, 40), (51, 52), (72, 72), (83, 84), (int.MaxValue, 84) })
        {
            var s = loaded.AppLibrary with { IconSize = input };
            Check(s.IconSize == expected, "normalize " + input);
        }
        int remainder = 0;
        int Wheel(int size, int delta) => AppLibraryIconSize.Wheel(size, delta, ref remainder);
        Check(Wheel(52, 60) == 52 && remainder == 60 && Wheel(52, 60) == 56 && remainder == 0, "precision wheel");
        Check(Wheel(56, 65) == 56 && Wheel(56, -60) == 56 && Wheel(56, -60) == 52, "reverse direction");
        Check(Wheel(52, 600) == 72 && Wheel(72, -240) == 64, "fast wheel");
        Check(Wheel(64, int.MaxValue) == 84 && remainder == 0 && Wheel(84, -120) == 80, "upper bound");
        Check(Wheel(80, int.MinValue) == 40 && remainder == 0 && Wheel(40, 120) == 44, "lower bound");

        string dir = Path.Combine(Path.GetTempPath(), "pane-zoom-" + Guid.NewGuid().ToString("N"));
        var store = new SettingsStore(dir, initial);
        store.Load();
        int changes = 0;
        store.Changed += (_, _) => changes++;
        Check(store.TrySaveLibraryIconSize(52) && changes == 0, "unchanged skips writes");
        Check(store.TrySaveLibraryIconSize(72) && changes == 1, "one save");
        Check(store.Current.AppLibrary.Arrange == AppLibraryArrange.Custom &&
              ReferenceEquals(store.Current.AppLibrary.Layout, layout), "layout unchanged");
        var fresh = new SettingsStore(dir, defaults);
        fresh.Load();
        Check(fresh.Current.AppLibrary.IconSize == 72 && fresh.Current.AppLibrary.Layout?.Hidden is ["c"] &&
              fresh.Current.AppLibrary.Layout.Order is ["folder:test", "c"], "reload and preserve order/hidden");
        var local = JsonSerializer.SerializeToNode(fresh.Current, SettingsJson.Default.PaneSettings)!.AsObject();
        var exported = local.DeepClone().AsObject();
        LocalSettingsFields.Apply(exported, null);
        Check(!exported["AppLibrary"]!.AsObject().ContainsKey("IconSize"), "local only");
        exported["AppLibrary"]!["IconSize"] = 84;
        LocalSettingsFields.Apply(exported, local);
        Check(exported["AppLibrary"]!["IconSize"]!.GetValue<int>() == 72, "local wins import");
        using (var block = File.Open(Path.Combine(dir, "settings.json.tmp"), FileMode.Create, FileAccess.Write, FileShare.None))
            Check(!store.TrySaveLibraryIconSize(84) && store.Current.AppLibrary.IconSize == 72 && changes == 1, "failed save rolls back");
        Check(store.TrySaveLibraryIconSize(52) && store.Current.AppLibrary.IconSize == 52 && changes == 2, "reset");
        return count;
    }
}
