using Pane.Localization;
using Pane.Services;
using Pane.Settings;

namespace Pane.Views;

// 预设、设置页、面板共用动作目录。SmartRules=null 时只计算预设，不自动写入用户文件。
internal static class SuperSmartActions
{
    internal const string Open = "smart:open";
    internal static string Label(string kind) => kind switch
    {
        "json" => Strings.Smart_Json, "timestamp" => Strings.Smart_Stamp,
        "encoded" => Strings.Smart_Encoded, "lines" => Strings.Smart_Lines,
        "url" => Strings.Smart_Url, "email" => Strings.Smart_Email, "ip" => Strings.Smart_Ip,
        "uuid" => "UUID", "base64" => "Base64", "path" => Strings.Smart_Path,
        "regex" => Strings.Smart_Regex, "contains" => Strings.Smart_Contains,
        _ => kind
    };

    internal static string Description(SuperSmartRule rule) => rule.Kind switch
    {
        "json" => Strings.Smart_JsonHint, "timestamp" => Strings.Smart_StampHint,
        "encoded" => Strings.Smart_EncodedHint, "lines" => Strings.Smart_LinesHint,
        "regex" or "contains" => rule.Pattern ?? "",
        _ => Label(rule.Kind)
    };

    internal static SuperSmartRule[] Rules(SuperPanelSettings panel)
    {
        if (panel.SmartRules is { } saved) return saved;
        // 只复用已经由用户启用的同名文字动作，绝不按名称启动池中闲置的脚本。
        string Existing(string name, string fallback) =>
            panel.Actions?.Skip(SuperLayout.Columns).FirstOrDefault(id => !string.IsNullOrEmpty(id) && panel.Custom(id) is { IsValid:true } a &&
                a.Name == name && a.Scenes.HasFlag(SuperScene.Text)) ?? SuperRuleEngine.Prefix + fallback;
        return [
            new("json", Label("json"), "json") { Actions = [Existing("JSON " + Strings.Smart_Format, "format"),
                "smart:compact", "smart:escape", "smart:unescape"] },
            new("timestamp", Label("timestamp"), "timestamp") { Actions = [Existing(Strings.Smart_TimeAction, "date"),
                "smart:seconds", "smart:milliseconds"] },
            new("encoded", Label("encoded"), "encoded") { Actions = [Existing(Strings.Smart_Encoded, "decode")] },
            new("lines", Label("lines"), "lines") { Actions = [Existing(Strings.Smart_Unique, "unique")] }
        ];
    }

    // 只缩短按钮标签，设置页、提示和执行时保留脚本原名。
    internal static string Caption(SuperActionInfo info)
    {
        if (info.Custom == null) return info.Name;
        if (info.Name == "JSON " + Strings.Smart_Format) return Strings.Smart_Format;
        if (info.Name == Strings.Smart_TimeAction) return Strings.Smart_Date;
        return info.Name;
    }

    internal static SuperActionInfo? Resolve(string id, PaneSettings s)
    {
        if (id == Open) return new(id, Strings.Common_Open, "external", "open-selection", SuperScene.Text, null);
        if (!id.StartsWith(SuperRuleEngine.Prefix, StringComparison.Ordinal))
            return SuperActionCatalog.Resolve(id, s, SuperScene.Text);
        var (title, glyph) = id[SuperRuleEngine.Prefix.Length..] switch
        {
            "format" => (Strings.Smart_Format, "braces"),
            "compact" => (Strings.Smart_Compact, "fold"),
            "escape" => (Strings.Smart_Escape, "code"),
            "unescape" => (Strings.Smart_Unescape, "undo"),
            "date" => (Strings.Smart_Date, "calendar"),
            "seconds" => (Strings.Smart_Seconds, "timer"),
            "milliseconds" => (Strings.Smart_Millis, "history"),
            "decode" => (Strings.Smart_Encoded, "link"),
            "unique" => (Strings.Smart_Unique, "list-ordered"),
            _ => ("","")
        };
        return title.Length == 0 ? null : new(id, title, glyph, "smart", SuperScene.Text, null);
    }

    internal static SuperLayout Plan(PaneSettings settings, string text, string? program, Func<string?,bool> enabled)
    {
        var panel = settings.SuperPanel;
        var rule = panel.RuleFor(program);
        IEnumerable<string> front = rule?.Mode == SuperProgramRule.Prepend ? rule.Actions : [];
        var general = panel.TextActionIds(settings.Ai.Actions.Select(a => a.Id));
        return SuperRuleEngine.Plan(front.Concat(general), Rules(panel), text, program, binding =>
            Resolve(binding.Id, settings) is { } info && enabled(info.Module) &&
            (info.Custom == null || SuperOpenTarget.CapturesAvailable(info.Custom, binding.Captures)));
    }
}
