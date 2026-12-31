using System.Diagnostics;
using System.Text.RegularExpressions;
using Pane.Contracts;
using Pane.Localization;
using Pane.Settings;

namespace Pane.Services;

internal static partial class SuperOpenTarget
{
    [GeneratedRegex(@"\{(?:text|url_text|path|paths|match:\w+)\}")]
    private static partial Regex Variables();

    // 命名组只能用在固定 http(s) 主机之后或程序参数里。
    internal static bool ValidCaptures(string? target, string? arguments, Func<string, bool>? available = null)
    {
        bool Check(string? template, bool web)
        {
            if (template == null) return true;
            int at = template.IndexOf("{match:", StringComparison.Ordinal);
            if (at < 0) return true;
            if (web)
            {
                if (!template.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                    !template.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return false;
                int start = template.IndexOf("://", StringComparison.Ordinal) + 3;
                int path = template.IndexOfAny(['/', '?', '#'], start);
                if (path <= start || at < path) return false;
            }
            while (at >= 0)
            {
                var token = Variables().Match(template, at);
                if (!token.Success || token.Index != at || char.IsAsciiDigit(template[at + 7])) return false;
                if (available != null && !available(token.Value[7..^1])) return false;
                at = template.IndexOf("{match:", at + token.Length, StringComparison.Ordinal);
            }
            return true;
        }
        return Check(target, true) && Check(arguments, false);
    }

    internal static bool CapturesAvailable(SuperCustomAction action, IReadOnlyDictionary<string,string>? captures) =>
        ValidCaptures(action.Target, action.Arguments, key => captures?.ContainsKey(key) == true);

    internal static ProcessStartInfo Prepare(SuperCustomAction action, SuperActionContext context)
    {
        static Exception Invalid() => new ArgumentException(Strings.SuperPanel_OpenTargetInvalid);
        static Exception NeedSelection() => new ArgumentException(Strings.SuperPanel_SelectionRequired);
        string target = action.Target?.Trim() ?? "";
        string text = context.Text ?? "";
        IReadOnlyList<string> Paths() => context.Paths.Count > 0 ? context.Paths : Path.Exists(text) ? [text] : [];

        if (!CapturesAvailable(action, context.Captures)) throw Invalid();
        // 只展开一次，替换值中的引号、空格和花括号都是数据。
        string Capture(string key, bool url)
        {
            if (context.Captures == null || !context.Captures.TryGetValue(key, out var value) || value.Contains('\0')) throw Invalid();
            if (url && value is "." or "..") throw Invalid();
            return url ? Uri.EscapeDataString(value) : value;
        }
        string Expand(string template, bool url = false) => Variables().Replace(template, m => m.Value switch
        {
            "{text}" or "{url_text}" when string.IsNullOrWhiteSpace(text) => throw NeedSelection(),
            "{text}" => text,
            "{url_text}" when !text.Contains('\0') => Uri.EscapeDataString(text),
            "{path}" when Paths() is [var first, ..] => first,
            "{path}" => throw NeedSelection(),
            var key when key.StartsWith("{match:", StringComparison.Ordinal) => Capture(key[7..^1], url),
            _ => throw Invalid()
        });

        bool web = target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        if (web)
        {
            target = Expand(target, url: true);
            if (target.Contains('\0') || !Uri.TryCreate(target, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0) throw Invalid();
        }
        else
        {
            if (target.Contains('\0') || Variables().IsMatch(target) || !Path.IsPathFullyQualified(target)) throw Invalid();
            if (!Path.Exists(target)) throw new FileNotFoundException(Strings.SuperPanel_OpenTargetMissing);
        }

        List<string> arguments = [];
        if (!string.IsNullOrWhiteSpace(action.Arguments))
        {
            if (action.Arguments.Contains('\0')) throw Invalid();
            // 第一个参数按程序名的特殊规则解析，给它一个占位，再取后面的实际参数。
            foreach (string arg in WindowsCommandLine.Split("app.exe " + action.Arguments).Skip(1))
            {
                if (arg == "{paths}")
                {
                    var paths = Paths();
                    if (paths.Count == 0) throw NeedSelection();
                    arguments.AddRange(paths);
                }
                else arguments.Add(Expand(arg));
            }
            if (arguments.Any(a => a.Contains('\0'))) throw Invalid();
        }
        bool file = !web && File.Exists(target);
        string extension = file ? Path.GetExtension(target).ToLowerInvariant() : "";
        var start = new ProcessStartInfo(target) { WorkingDirectory = file ? Path.GetDirectoryName(target)! : "" };
        switch (extension)
        {
            case ".ps1":
                start.FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                foreach (var option in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", target })
                    start.ArgumentList.Add(option);
                break;
            case ".bat":
            case ".cmd":
                start.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                foreach (var option in new[] { "/d", "/v:off", "/c" }) start.ArgumentList.Add(option);
                // /c 会再解析命令行。只给它固定的变量引用，路径和每个实参分别作为带引号的环境值传入。
                // cmd 对引号没有可靠的通用转义，拒绝会提前结束引号或命令行的输入。
                long expandedLength = 0, referenceLength = 0;
                foreach (var value in arguments.Prepend(target))
                {
                    if (value.IndexOfAny(['"', '\r', '\n']) >= 0)
                        throw new ArgumentException(Strings.SuperPanel_BatchQuotes);
                    string key = "PANE_BATCH_" + start.ArgumentList.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    expandedLength += value.Length + 3L;
                    referenceLength += key.Length + 3L;
                    if (expandedLength > 8191 || referenceLength > 8191)
                        throw new ArgumentException(Strings.SuperPanel_BatchTooLong);
                    start.Environment[key] = "\"" + value + "\"";
                    start.ArgumentList.Add("%" + key + "%");
                }
                return start;
            default:
                // EXE 直接交给系统启动，保留程序清单要求提升权限时的系统提示。
                start.UseShellExecute = true;
                start.Verb = "open";
                break;
        }
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        return start;
    }
}
