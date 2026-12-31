using System.Text.Json;
using System.Text.Json.Nodes;
using Pane.Settings;

namespace Pane.Services.Cloud;

// 只描述可以跨设备的字段。与 WebDAV、网盘、账号和具体脚本解释器无关。
internal static class SmartItems
{
    internal const string Order = "order";
    internal static string Key(JsonObject item) => (string)item["k"]!;
    internal static bool Script(JsonObject item) => Key(item).StartsWith("script/", StringComparison.Ordinal);

    static bool Id(string? s) => s is { Length: > 0 and <= 128 } &&
        s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':');
    static JsonObject Item(string key, JsonNode value) => new() { ["v"]=1, ["k"]=key, ["val"]=value };
    static bool Portable(SuperSmartRule rule) => string.IsNullOrEmpty(rule.Program) && Id(rule.Id) &&
        !string.IsNullOrWhiteSpace(rule.Name) && rule.Name.Length <= 40 && Id(rule.Kind) &&
        (rule.Pattern?.Length ?? 0) <= SuperSmartRule.PatternLimit &&
        rule.Actions.Length <= SuperSmartRule.ActionsLimit && rule.Actions.All(Id) && rule.Actions.Distinct().Count() == rule.Actions.Length;
    internal static JsonObject Removed(string id) => new() { ["v"]=1, ["k"]="rule/" + id, ["removed"]=true };
    internal static bool IsRule(JsonObject item) => Key(item).StartsWith("rule/",StringComparison.Ordinal);
    internal static bool IsOrder(JsonObject? item) => (string?)item?["k"] == Order;
    static JsonObject OrderItem(IEnumerable<SuperSmartRule> rules) => Item(Order,
        new JsonArray(rules.Select(r => (JsonNode?)JsonValue.Create(r.Id)).ToArray()));

    // 规则可能在另一端改成了程序专属。只以本机实际排序为下一次比较基线，避免反复上传不同的子集。
    internal static (JsonObject Body, bool Publish) AcceptOrder(SuperPanelSettings panel, JsonObject incoming)
    {
        var shared = (panel.SmartRules ?? []).Where(Portable).ToArray();
        var ids = shared.Select(r => r.Id).ToHashSet();
        var remote = incoming["val"]!.AsArray();
        return (OrderItem(shared), ids.Count > remote.Count && remote.All(n => ids.Contains((string)n!)));
    }

    // 同时新增两条不同的规则时，只要已有规则的相对顺序一致，就不需要用户选择。
    internal static bool SameOrder(JsonObject left, JsonObject right)
    {
        var a = left["val"]!.AsArray().Select(x => (string)x!).ToArray();
        var b = right["val"]!.AsArray().Select(x => (string)x!).ToArray();
        return a.Intersect(b).SequenceEqual(b.Intersect(a));
    }

    static JsonObject Rule(SuperSmartRule rule) => Item("rule/" + rule.Id, new JsonObject {
        ["Id"]=rule.Id, ["Name"]=rule.Name, ["Kind"]=rule.Kind, ["Enabled"]=rule.Enabled,
        ["Pattern"]=rule.Pattern, ["Stop"]=rule.Stop,
        ["Actions"]=new JsonArray(rule.Actions.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray())
    });
    static JsonObject Label(SuperCustomAction action) => Item("action/" + action.Id,
        new JsonObject { ["name"]=action.Name, ["glyph"]=action.Glyph });
    internal static JsonObject FileItem(string id, byte[] bytes) => Item("script/" + id, JsonValue.Create(Convert.ToBase64String(bytes))!);

    internal static IEnumerable<JsonObject> Settings(SuperPanelSettings panel, Dictionary<string,SmartScript> scripts)
    {
        var rules = (panel.SmartRules ?? []).Where(Portable).ToArray();
        foreach (var rule in rules) yield return Rule(rule);
        foreach (var action in SmartScript.Referenced(panel))
            if (Id(action.Id) && !string.IsNullOrWhiteSpace(action.Name) &&
                action.Name.Length <= SuperCustomAction.MaxName && action.Glyph is { Length: <= 128 }) yield return ActionItem(action,scripts);
        if (rules.Length > 0) yield return OrderItem(rules);
    }

    const string Marker = "<pane-script>";
    internal static bool Launch(JsonObject item) => (int?)item["v"] == 2 && Key(item).StartsWith("action/",StringComparison.Ordinal);

    static JsonObject ActionItem(SuperCustomAction action, Dictionary<string,SmartScript> scripts)
    {
        var item = Label(action);
        if (action.Kind != SuperCustomAction.Open || !action.IsValid ||
            action.Target!.Length > SuperCustomAction.MaxTarget || action.Arguments?.Length > SuperCustomAction.MaxTarget) return item;
        var target = action.Target!;
        var args = action.Arguments ?? "";
        var path = SmartScript.PathOf(action);
        var script = scripts.Values.FirstOrDefault(f => string.Equals(f.FilePath,path,StringComparison.OrdinalIgnoreCase));
        if (path != null && script == null || target.Contains(Marker) || args.Contains(Marker)) return item;
        if (script != null)
        {
            if (string.Equals(target.Replace('/','\\'),path,StringComparison.OrdinalIgnoreCase)) target=Marker;
            else
            {
                target=Path.GetFileName(target);
                args=args.Replace(path!,Marker,StringComparison.OrdinalIgnoreCase)
                    .Replace(path!.Replace('\\','/'),Marker,StringComparison.OrdinalIgnoreCase);
                if (!args.Contains(Marker)) return item;
                args=args.Replace("\""+Marker+"\"",Marker).Replace(Marker,"\""+Marker+"\"");
            }
        }
        else
        {
            var home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (target.StartsWith(home+"\\",StringComparison.OrdinalIgnoreCase)) target="<home>"+target[home.Length..];
        }
        var value=item["val"]!;
        item["v"]=2;
        value["target"]=target;
        value["args"]=args;
        value["script"]=script?.Id;
        value["ext"]=script == null ? null : Path.GetExtension(script.FilePath).ToLowerInvariant();
        value["scenes"]=string.Join(",",SuperCustomAction.NamesOf(action.Scenes));
        return ValidLaunch(item,value.AsObject()) ? item : Label(action);
    }

    static bool ValidLaunch(JsonObject item, JsonObject info)
    {
        if (!Launch(item) || item.Count!=3 || info.Count!=7 ||
            (string?)info["target"] is not { Length: >0 and <= SuperCustomAction.MaxTarget } target ||
            (string?)info["args"] is not { Length: <= SuperCustomAction.MaxTarget } args ||
            (string?)info["scenes"] is not { Length: <= 14 } scenes ||
            scenes.Split(',').Any(s=>s is not ("text" or "file" or "home")) ||
            target.Contains('\0') || args.Contains('\0')) return false;
        if (info["script"] == null) return info["ext"]==null && !target.Contains(Marker) && !args.Contains(Marker);
        return Id((string?)info["script"]) && (string?)info["ext"] is {} ext && SmartScript.ValidExtension(ext) &&
            (target==Marker || target==Path.GetFileName(target) && args.Contains("\""+Marker+"\""));
    }

    static SuperCustomAction Bind(SuperCustomAction action, JsonObject value, Dictionary<string,SmartScript> scripts, string root)
    {
        var target=(string)value["target"]!;
        var args=(string)value["args"]!;
        if ((string?)value["script"] is {} id)
        {
            var path=scripts.GetValueOrDefault("script/"+id)?.FilePath ?? SmartScript.ManagedPath(root,id,(string)value["ext"]!);
            if (target==Marker) target=path;
            else
            {
                args=args.Replace(Marker,path);
                // 先沿用本机同名解释器，再查找本机 PATH，不传另一端的安装目录。
                var program=target;
                target=string.Equals(Path.GetFileName(action.Target),program,StringComparison.OrdinalIgnoreCase) ? action.Target! :
                    (Environment.GetEnvironmentVariable("PATH") ?? "")
                    .Split(';',StringSplitOptions.RemoveEmptyEntries).Where(Path.IsPathFullyQualified)
                    .Select(d=>Path.Combine(d,program))
                    .FirstOrDefault(p=>string.Equals(Path.GetFileName(p),program,StringComparison.OrdinalIgnoreCase) && File.Exists(p)) ?? program;
            }
        }
        else if (target.StartsWith("<home>\\",StringComparison.Ordinal))
            target=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)+target[6..];
        var bound=action with { Kind=SuperCustomAction.Open,Target=target,Arguments=args.Length==0 ? null : args,
            SceneNames=((string)value["scenes"]!).Split(',') };
        // 远端启动参数不能让一条新动作把本机任意脚本变成同步写入目标。
        var actual=SmartScript.PathOf(bound);
        var expected=(string?)value["script"] is {} key
            ? scripts.GetValueOrDefault("script/"+key)?.FilePath ?? SmartScript.ManagedPath(root,key,(string)value["ext"]!) : null;
        if (!string.Equals(actual,expected,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("script binding");
        return bound;
    }

    internal static void Check(JsonObject item)
    {
        var key = Key(item);
        if (key == Order && item.Count == 3 && item["val"] is JsonArray order && order.Count <= SuperSmartRule.Limit &&
            order.All(n => Id((string?)n)) && order.Select(n => (string)n!).Distinct().Count() == order.Count) return;
        int slash = key.IndexOf('/');
        if (slash <= 0 || !Id(key[(slash+1)..])) throw new InvalidDataException();
        if (IsRule(item) && JsonNode.DeepEquals(item,Removed(key[5..]))) return;
        if (IsRule(item) &&
            item["val"]?.Deserialize(SettingsJson.Default.SuperSmartRule) is {} rule &&
            Portable(rule) && JsonNode.DeepEquals(Rule(rule), item)) return;
        if (key.StartsWith("action/", StringComparison.Ordinal) && item["val"] is JsonObject info &&
            (string?)info["name"] is { Length: > 0 and <= SuperCustomAction.MaxName } name && !string.IsNullOrWhiteSpace(name) &&
            (string?)info["glyph"] is { Length: <= 128 } glyph &&
            (ValidLaunch(item,info) || JsonNode.DeepEquals(Label(new(key[7..],name,glyph,SuperCustomAction.Open)),item))) return;
        if (Script(item) && (string?)item["val"] is { Length: > 0 and <= 350000 } encoded)
        {
            var bytes = Convert.FromBase64String(encoded);
            SmartScript.Validate(bytes);
            if (JsonNode.DeepEquals(item, FileItem(key[7..],bytes))) return;
        }
        throw new InvalidDataException("smart item");
    }

    // 在 SettingsStore 的写锁内再次比较，保留程序专属规则及其原有位置。
    internal static SuperPanelSettings? Merge(SuperPanelSettings panel, JsonObject incoming, JsonObject? expected, Dictionary<string,SmartScript> scripts, string root)
    {
        string key = Key(incoming);
        if (key == Order)
        {
            var rules = panel.SmartRules ?? [];
            var shared = rules.Where(Portable).ToDictionary(r => r.Id);
            var ids = incoming["val"]!.AsArray().Select(v => (string)v!).Where(shared.ContainsKey).ToArray();
            var common = expected?["val"]?.AsArray().Select(v => (string)v!).Where(shared.ContainsKey).ToArray() ?? [];
            if (!shared.Keys.Where(common.Contains).SequenceEqual(common)) return null;
            // 两边各自插入新规则，按相同的公共节点合并，同位置的新增项用稳定的 Id 顺序。
            if (expected != null && SameOrder(expected,incoming) && common.Except(ids).Any() && ids.Except(common).Any())
            {
                var merged = new List<string>();
                int left = 0, right = 0;
                foreach (var anchor in common.Intersect(ids).Append(""))
                {
                    var added = new List<string>();
                    while (left < common.Length && common[left] != anchor) added.Add(common[left++]);
                    while (right < ids.Length && ids[right] != anchor) added.Add(ids[right++]);
                    merged.AddRange(added.Order(StringComparer.Ordinal));
                    if (anchor != "") merged.Add(anchor);
                    left++; right++;
                }
                ids=merged.ToArray();
            }
            var queue = new Queue<SuperSmartRule>(ids.Select(i => shared[i]));
            var ordered = rules.Select(r => ids.Contains(r.Id) ? queue.Dequeue() : r).ToArray();
            return ordered.SequenceEqual(rules) ? panel : panel with { SmartRules=ordered };
        }
        if (IsRule(incoming))
        {
            var rules = panel.SmartRules ?? [];
            string ruleId = key[5..];
            var current = rules.FirstOrDefault(r => r.Id == ruleId);
            if (current != null && !Portable(current)) return panel;
            var value = current == null ? null : Rule(current);
            if (JsonNode.DeepEquals(value,incoming)) return panel;
            if (current == null && expected?["removed"] != null) expected=null;
            if (!JsonNode.DeepEquals(value,expected)) return null;
            if (incoming["removed"] != null)
                return current == null ? panel : panel with { SmartRules=rules.Where(r => r.Id != ruleId).ToArray() };
            if (current == null && rules.Length >= SuperSmartRule.Limit) return null;
            var rule = incoming["val"]!.Deserialize(SettingsJson.Default.SuperSmartRule)!;
            return panel with { SmartRules = current == null ? [..rules,rule] :
                rules.Select(r => r.Id == rule.Id ? rule : r).ToArray() };
        }
        string id = key[7..];
        if (!(panel.SmartRules ?? []).Any(r => Portable(r) && r.Actions.Contains(SuperActionIds.CustomPrefix + id))) return panel;
        var actions = panel.CustomActions;
        var local = actions.FirstOrDefault(c => c.Id == id);
        var label = local == null ? null : ActionItem(local,scripts);
        if (JsonNode.DeepEquals(label,incoming)) return panel;
        if (!JsonNode.DeepEquals(label,expected) ||
            local == null && actions.Length >= SuperPanelSettings.MaxCustomActions) return null;
        string name = (string)incoming["val"]!["name"]!, glyph = (string)incoming["val"]!["glyph"]!;
        var next=(local ?? new SuperCustomAction(id,name,glyph,SuperCustomAction.Open) { SceneNames=["text"] })
            with { Name=name,Glyph=glyph };
        if (Launch(incoming)) next=Bind(next,incoming["val"]!.AsObject(),scripts,root);
        return panel with { CustomActions = local == null ? [..actions,next] :
            actions.Select(a => a.Id == id ? next : a).ToArray() };
    }
}
