using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Pane.Services.Json;
using Pane.Settings;

namespace Pane.Services;

// 匹配阶段只读文本。组合器只接收动作引用，不启动程序，不保存上一次选区。
internal enum SuperMatchStatus { No, Yes, Invalid, Timeout, TooLong }
internal enum SuperOperation { Append, Replace, Hide }
internal sealed record SuperBinding(string Id, IReadOnlyDictionary<string,string>? Captures = null);
internal sealed record SuperChange(SuperOperation Operation, IReadOnlyList<SuperBinding> Actions);
internal sealed record SuperLayout(IReadOnlyList<SuperBinding> Fixed, IReadOnlyList<SuperBinding> Context)
{
    internal const int Columns = SuperPanelSettings.ActionsPerRow;
    internal bool TwoRows => Fixed.Count != 0 && Context.Count != 0;
    // 超过六个时保留一格给「更多」，分页只改变第二行。
    internal int PageCount => Context.Count <= Columns ? 1 : (Context.Count + Columns - 2) / (Columns - 1);
    internal IEnumerable<SuperBinding> Page(int page) => PageCount == 1 ? Context :
        Context.Skip(page % PageCount * (Columns - 1)).Take(Columns - 1);
}

internal static class SuperRuleEngine
{
    internal const int TextLimit = 65536;
    internal static readonly string[] Kinds = ["json","timestamp","encoded","lines","url","email","ip","uuid","base64","path","contains","regex"];
    internal static readonly string[] Tools = ["format","compact","escape","unescape","date","seconds","milliseconds","decode","unique"];
    internal const string Prefix = "smart:";
    static readonly ConditionalWeakTable<SuperSmartRule, Pattern> patterns = new();

    sealed class Pattern
    {
        public readonly Regex? Value;
        public Pattern(SuperSmartRule rule)
        {
            if (rule.Pattern is not { Length: > 0 and <= SuperSmartRule.PatternLimit } expr) return;
            try { Value = new Regex(expr, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(6)); }
            catch (ArgumentException) { } // 保存过的无效表达式单条失效
        }
    }

    internal static bool Valid(SuperSmartRule r) => r.Kind switch
    {
        "regex" => patterns.GetValue(r, static x => new Pattern(x)).Value != null,
        "contains" => r.Pattern is { Length: > 0 and <= SuperSmartRule.PatternLimit },
        _ => Kinds.Contains(r.Kind)
    };

    internal static bool Supplies(SuperSmartRule rule, SuperCustomAction custom) =>
        SuperOpenTarget.ValidCaptures(custom.Target, custom.Arguments, name => rule.Kind == "regex" &&
            patterns.GetValue(rule, static x => new Pattern(x)).Value?.GroupNumberFromName(name) >= 0);

    internal static bool Applies(SuperSmartRule r, string? program) =>
        string.IsNullOrWhiteSpace(r.Program) || !string.IsNullOrWhiteSpace(program) &&
        string.Equals(r.Program, r.Program.IndexOfAny(['\\','/']) < 0 ? Path.GetFileName(program) : program, StringComparison.OrdinalIgnoreCase);

    static bool Timestamp(string value, out long millis)
    {
        millis = 0;
        if (value.Length is not (10 or 13) ||
            !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long n)) return false;
        millis = value.Length == 10 ? n * 1000 : n;
        return millis >= 1_000_000_000_000 && millis < 4_102_444_800_000; // 2001-09-09 至 2100 年前
    }

    static bool Encoded(string text)
    {
        bool seen = false;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '%') continue;
            if (i + 2 >= text.Length || !Uri.IsHexDigit(text[i + 1]) || !Uri.IsHexDigit(text[i + 2])) return false;
            seen = true;
            i += 2;
        }
        return seen;
    }

    static bool Base64(string text) => text.Length >= 8 && text.Length % 4 == 0 &&
        Convert.TryFromBase64String(text, new byte[text.Length / 4 * 3], out _);

    internal static SuperMatchStatus Test(SuperSmartRule rule, string text, out IReadOnlyDictionary<string,string>? captures)
    {
        captures = null;
        if (text.Length > TextLimit) return SuperMatchStatus.TooLong;
        if (!Valid(rule)) return SuperMatchStatus.Invalid;
        if (string.IsNullOrWhiteSpace(text)) return SuperMatchStatus.No;
        string t = text.Trim();
        if (rule.Kind == "regex")
        {
            var regex = patterns.GetValue(rule, static x => new Pattern(x)).Value!;
            try
            {
                var match = regex.Match(text);
                if (!match.Success) return SuperMatchStatus.No;
                Dictionary<string, string>? values = null;
                foreach (var name in regex.GetGroupNames())
                {
                    if (char.IsAsciiDigit(name[0]) || match.Groups[name] is not { Success: true } group) continue;
                    values ??= new(StringComparer.Ordinal);
                    values[name] = group.Value;
                }
                captures = values;
                return SuperMatchStatus.Yes;
            }
            catch (RegexMatchTimeoutException) { return SuperMatchStatus.Timeout; }
        }
        bool yes = rule.Kind switch
        {
            "json" => t[0] is '[' or '{' && JsonText.Check(t) is null,
            "timestamp" => Timestamp(t, out _),
            "encoded" => Encoded(t),
            "lines" => t.AsSpan().IndexOfAny('\n','\r') >= 0,
            "url" => !t.Any(char.IsWhiteSpace) && Uri.TryCreate(t, UriKind.Absolute, out var url) &&
                url.Scheme is "http" or "https" && url.Host.Length > 0,
            "email" => t.Contains('@') && System.Net.Mail.MailAddress.TryCreate(t, out var mail) && mail.Address == t,
            "ip" => (t.Contains(':') || t.Count(c => c == '.') == 3) && IPAddress.TryParse(t, out _),
            "uuid" => Guid.TryParseExact(t, "D", out _),
            "base64" => Base64(t),
            "path" => Path.IsPathFullyQualified(t) && t.IndexOfAny(Path.GetInvalidPathChars()) < 0,
            "contains" => text.Contains(rule.Pattern!, StringComparison.OrdinalIgnoreCase),
            _ => false
        };
        return yes ? SuperMatchStatus.Yes : SuperMatchStatus.No;
    }

    internal static SuperLayout Plan(IEnumerable<string> general, IReadOnlyList<SuperSmartRule> rules,
        string text, string? program, Func<SuperBinding,bool> available)
    {
        // 前六个已配置的位置留给常用动作。即使停用某个能力，也不把后面的脚本提升为固定按钮。
        // 其余动作只有被规则接管才按条件出现，保留未关联的旧快捷方式。
        var configured = general.Distinct(StringComparer.Ordinal).Select(id => new SuperBinding(id)).ToArray();
        var fixedItems = configured.Take(SuperLayout.Columns).Where(available).ToArray();
        var pinned = fixedItems.Select(b => b.Id).ToHashSet(StringComparer.Ordinal);
        var controlled = rules.Take(SuperSmartRule.Limit).SelectMany(r => r.Actions).ToHashSet(StringComparer.Ordinal);
        var changes = new List<SuperChange>();
        var timer = Stopwatch.StartNew();
        foreach (var r in rules.Take(SuperSmartRule.Limit))
        {
            if (timer.ElapsedMilliseconds >= 30) break;
            if (!r.Enabled || r.Actions.Length == 0 || !Applies(r, program)) continue;
            if (Test(r, text, out var captures) != SuperMatchStatus.Yes) continue;
            var matched = r.Actions.Where(id => !pinned.Contains(id)).Select(id => new SuperBinding(id, captures)).Where(available).ToArray();
            if (matched.Length == 0) continue;
            changes.Add(new(SuperOperation.Append, matched));
            if (r.Stop) break;
        }
        var overflow = configured.Skip(SuperLayout.Columns).Where(x => !controlled.Contains(x.Id) && available(x)).ToArray();
        if (overflow.Length > 0) changes.Add(new(SuperOperation.Append, overflow));
        return Compose(fixedItems, changes);
    }

    // A 仅产生 Append。C 可直接组合 Replace / Hide，不必让匹配器了解界面。
    internal static SuperLayout Compose(IEnumerable<SuperBinding> initial, IEnumerable<SuperChange> changes)
    {
        var first = initial.DistinctBy(x => x.Id).ToList();
        var extra = new List<SuperBinding>();
        foreach (var change in changes)
        {
            switch (change.Operation)
            {
                case SuperOperation.Replace:
                    first = change.Actions.DistinctBy(x => x.Id).ToList();
                    extra.Clear();
                    break;
                case SuperOperation.Hide:
                    var ids = change.Actions.Select(x => x.Id).ToHashSet();
                    first.RemoveAll(x => ids.Contains(x.Id));
                    extra.RemoveAll(x => ids.Contains(x.Id));
                    break;
                case SuperOperation.Append:
                    extra.AddRange(change.Actions);
                    break;
            }
        }
        var top = first.Take(SuperLayout.Columns).ToArray();
        var used = top.Select(x => x.Id).ToHashSet();
        var bottom = extra.Concat(first.Skip(top.Length)).Where(x => used.Add(x.Id)).ToArray();
        return new(top, bottom);
    }

    internal static string? Transform(string tool, string text)
    {
        if (text.Length > TextLimit) return null;
        switch (tool)
        {
            case "format": return JsonText.Run(text, JsonMode.Format).Text;
            case "compact": return JsonText.Run(text, JsonMode.Compact).Text;
            case "escape": return JsonText.Run(text, JsonMode.Escape).Text;
            case "unescape": return JsonText.Run(text, JsonMode.Unescape).Text;
            case "decode": return Encoded(text) ? Uri.UnescapeDataString(text) : null;
            case "unique":
                return string.Join("\r\n", text.ReplaceLineEndings("\n").Split('\n').Distinct(StringComparer.Ordinal));
            case "date" or "seconds" or "milliseconds":
                if (!Timestamp(text.Trim(), out var ms)) return null;
                return tool switch
                {
                    "seconds" => (ms / 1000).ToString(CultureInfo.InvariantCulture),
                    "milliseconds" => ms.ToString(CultureInfo.InvariantCulture),
                    _ => DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture)
                };
            default: return null;
        }
    }
}
