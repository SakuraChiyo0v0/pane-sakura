namespace Pane.Settings;

public enum AppLibraryArrange { Alphabet, Custom }
public enum StartTarget { Launcher, AppLibrary }

public sealed record AppLibrarySettings(Hotkey? Hotkey = null, AppLibraryArrange Arrange = AppLibraryArrange.Alphabet, bool AutoFolders = true,
    int IconSize = AppLibraryIconSize.Default)
{
    public static Hotkey DefaultHotkey { get; } = new(KeyModifiers.Ctrl | KeyModifiers.Alt, 32);
    public AppLibraryLayout? Layout { get; init; }

    // 图标只占格子内部的空间。固定列宽，不随缩放重排文件夹。
    int iconSize = AppLibraryIconSize.Normalize(IconSize);
    public int IconSize { get => iconSize; init => iconSize = AppLibraryIconSize.Normalize(value); }
}

internal static class AppLibraryIconSize
{
    public const int Min = 40, Max = 84, Default = 52, Step = 4;

    public static int Normalize(int size) =>
        (Math.Clamp(size, Min, Max) + Step / 2) / Step * Step;

    // 高精度滚轮可能把一个刻度拆成多次事件；反向时舍弃上一方向的余量。
    public static int Wheel(int size, int delta, ref int remainder)
    {
        if (Math.Sign(remainder) != Math.Sign(delta)) remainder = 0;
        long total = (long)remainder + delta;
        int next = (int)Math.Clamp(size + total / 120 * Step, Min, Max);
        remainder = next == Max && total > 0 || next == Min && total < 0 ? 0 : (int)(total % 120);
        return next;
    }
}

public sealed record AppLibraryFolderSettings(string Id, string Name, string[] Items, bool Auto);
public sealed record AppLibraryLayout(AppLibraryFolderSettings[] Folders, string[] Order, string[] Hidden, string[] Dissolved)
{
    internal bool Valid()
    {
        if (Folders == null || Order == null || Hidden == null || Dissolved == null) return false;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var folder in Folders)
            if (folder == null || string.IsNullOrWhiteSpace(folder.Id) || !folder.Id.StartsWith("folder:",StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(folder.Name) || folder.Items == null || !ids.Add(folder.Id)) return false;
        var folderIds = ids.ToHashSet();
        foreach (var folder in Folders)
            foreach (var id in folder.Items)
                if (string.IsNullOrWhiteSpace(id) || !ids.Add(id)) return false;
        return Order.All(id => !string.IsNullOrWhiteSpace(id) && (folderIds.Remove(id) || ids.Add(id))) &&
            folderIds.Count == 0 && !Hidden.Any(string.IsNullOrWhiteSpace) && !Dissolved.Any(string.IsNullOrWhiteSpace);
    }
}

public static class PaneFeatureIds
{
    public const string Launcher = "launcher", AppLibrary = "app-library", Clipboard = "clipboard",
        Memo = "memo", Screenshot = "screenshot", DelayScreenshot = "delay-screenshot", Record = "record",
        Timer = "timer", Rename = "rename", Pause = "pause";
    public static IReadOnlyList<string> Default { get; } = Array.AsReadOnly(new[] { Launcher, AppLibrary, Clipboard, Memo,
        Screenshot, DelayScreenshot, Record, Timer, Rename, Pause });
    internal static string[]? Normalize(string[]? items) => items?.Where(Default.Contains).Distinct().ToArray();
}
