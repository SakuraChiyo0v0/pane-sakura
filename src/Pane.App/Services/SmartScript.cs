using Pane.Settings;

namespace Pane.Services;

// 参数解析与执行共用 Windows 规则。
internal sealed record SmartScript(string Id, string FilePath)
{
    const int Limit = 256 * 1024;
    static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".py", ".pyw", ".ps1", ".js", ".mjs", ".cjs", ".ts", ".ahk", ".lua", ".rb", ".sh", ".bat", ".cmd" };

    internal static IEnumerable<SuperCustomAction> Referenced(SuperPanelSettings panel)
    {
        var ids = (panel.SmartRules ?? []).Where(r => string.IsNullOrEmpty(r.Program))
            .SelectMany(r => r.Actions).ToHashSet(StringComparer.Ordinal);
        return panel.CustomActions.Where(a => ids.Contains(SuperActionIds.CustomPrefix + a.Id));
    }

    internal static string? PathOf(SuperCustomAction action)
    {
        if (action.Kind != SuperCustomAction.Open) return null;
        var paths = WindowsCommandLine.Split("app.exe " + action.Arguments).Skip(1).Prepend(action.Target)
            .OfType<string>().Where(x => x.Length is > 3 and <= SuperCustomAction.MaxTarget &&
                char.IsAsciiLetter(x[0]) && x[1] == ':' && x[2] is '\\' or '/' &&
                !x.AsSpan(2).ContainsAny(':','{','}') && x.IndexOf('\0') < 0 && Extensions.Contains(Path.GetExtension(x)))
            .Select(x => x.Replace('/', '\\')).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        // 一条动作引用多份文件时不能猜测要传哪一份。
        return paths.Length == 1 ? paths[0] : null;
    }

    internal static IEnumerable<SmartScript> Candidates(PaneSettings settings, string dataDirectory)
    {
        // 密钥库和同步日志目录永远不能成为脚本来源或写入位置，即使本机的旧授权仍然存在。
        string agent = Path.GetFullPath(Path.Combine(dataDirectory,"agent")) + Path.DirectorySeparatorChar;
        string sync = Path.GetFullPath(Path.Combine(dataDirectory,"sync")) + Path.DirectorySeparatorChar;
        var legacy = settings.SyncOptions.SmartScripts;
        foreach (var group in Referenced(settings.SuperPanel).GroupBy(PathOf, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Key == null || group.Key.StartsWith(agent,StringComparison.OrdinalIgnoreCase) ||
                group.Key.StartsWith(sync,StringComparison.OrdinalIgnoreCase)) continue;
            var ids = group.Select(a => a.Id).Order(StringComparer.Ordinal).ToArray();
            // 同一文件只同步一次。沿用旧版的文件标识，旧设置不再控制是否同步。
            var id = ids.FirstOrDefault(i => string.Equals(legacy?.GetValueOrDefault(i), group.Key, StringComparison.OrdinalIgnoreCase));
            yield return new(id ?? ids[0], group.Key);
        }
    }

    internal static bool ValidExtension(string extension) => Extensions.Contains(extension);

    internal static string ManagedPath(string root, string id, string extension)
    {
        if (!ValidExtension(extension)) throw new InvalidDataException("script extension");
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(id));
        return Path.Combine(root,"smart-scripts",Convert.ToHexString(hash) + extension.ToLowerInvariant());
    }

    static void CheckDirectories(DirectoryInfo? dir)
    {
        for (; dir != null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("script link");
    }

    internal bool CreateManaged(string root, byte[] bytes)
    {
        if (!string.Equals(FilePath,ManagedPath(root,Id,Path.GetExtension(FilePath)),StringComparison.OrdinalIgnoreCase))
            return false;
        Validate(bytes);
        var directory = Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        CheckDirectories(directory);
        var tmp = Path.Combine(directory.FullName,Path.GetRandomFileName());
        using (var stream = File.Open(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            stream.Write(bytes);
        try { File.Move(tmp,FilePath); }
        finally { File.Delete(tmp); }
        return true;
    }

    internal static void Validate(byte[] bytes)
    {
        if (bytes.Length is 0 or > Limit || bytes.Contains((byte)0)) throw new InvalidDataException("script");
    }

    internal static bool Unavailable(Exception e) =>
        e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or ArgumentException;

    internal byte[] Read(bool allowEmpty = false)
    {
        var file = new FileInfo(FilePath);
        if (!file.FullName.Equals(FilePath, StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(file.FullName[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidDataException("script path");
        CheckDirectories(file.Directory);
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length > Limit)
            throw new InvalidDataException("script unavailable");
        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        var bytes = new byte[checked((int)Math.Min(stream.Length, Limit + 1))];
        stream.ReadExactly(bytes);
        if (!allowEmpty || bytes.Length != 0) Validate(bytes);
        return bytes;
    }

    internal bool Replace(byte[] expected, byte[] incoming, string backup)
    {
        Validate(incoming);
        if (!Read(allowEmpty: expected.Length == 0).AsSpan().SequenceEqual(expected)) return false;
        // 备份不可写时保留原文件，不做置换。
        using (var copy = new FileStream(backup, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            copy.Write(expected);
            copy.Flush(true);
        }
        string tmp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(incoming);
                output.Flush(true);
            }
            // 置换时同时保留被替换的实际版本，编辑器在最后一刻保存的内容也不会丢。
            string prior = tmp + ".previous";
            if (!Read(allowEmpty: expected.Length == 0).AsSpan().SequenceEqual(expected)) return false;
            File.Replace(tmp, FilePath, prior);
            try
            {
                var previous = File.ReadAllBytes(prior);
                if (!previous.AsSpan().SequenceEqual(expected) || !Read().AsSpan().SequenceEqual(incoming))
                    throw new IOException("script changed");
            }
            catch
            {
                if (File.ReadAllBytes(FilePath).AsSpan().SequenceEqual(incoming)) File.Move(prior, FilePath, true);
                throw;
            }
            File.Delete(prior);
            return true;
        }
        finally { File.Delete(tmp); }
    }
}
