using Pane.Contracts;
using Pane.Services;
using Pane.Settings;
using System.Text.Json;
using static Pane.Services.SuperRuleEngine;

internal static class SuperSmartTests
{
    internal static int Run(PaneSettings defaults)
    {
        int checks = 0;
        void Check(bool ok, string what)
        {
            if (!ok) throw new Exception("Smart: " + what);
            checks++;
        }
        SuperSmartRule Rule(string kind, params string[] actions) => new(kind, kind, kind) { Actions = actions };
        bool Is(string kind, string text) => Test(Rule(kind), text, out _) == SuperMatchStatus.Yes;
        var json = Rule("json","pretty","compact");
        var lines = Rule("lines","compact","unique");
        var stamp = Rule("timestamp","date");
        string[] general = ["translate","summary","polish","explain","search","copy","pretty","date","unique"];
        SuperLayout Layout(string text, params SuperSmartRule[] rules) => Plan(general, rules, text, "editor.exe", _ => true);
        const string obj = "{\r\n\"n\":1.00, \"n\":2}";
        Check(Is("json",obj) && Is("json"," [] ") && !Is("json","[1,]") && !Is("json","0"),"strict JSON");
        Check(Is("timestamp","1700000000") && Is("timestamp","1700000000123") && !Is("timestamp","9999999999999"),"seconds & millis");
        Check(Is("lines","a\rb") && !Is("lines","a\n"),"line detection");
        Check(Is("encoded","x%20%E4%B8%AD") && !Is("encoded","20%") && !Is("encoded","%2g"),"percent escapes");
        Check(Is("ip","::1") && !Is("ip","1234") && Is("ip","10.0.0.1"),"IP");
        Check(Is("url","https://example.org/") && !Is("url","file:///tmp"),"HTTP only");
        Check(Is("path",@"C:\非真实路径\测试.txt") && !Is("path","a.txt"),"lexical path");
        Check(Is("uuid","00000000-0000-0000-0000-000000000000") && Is("email","hi@example.org") && Is("base64","5L2g5aW9"),"typed matches");
        Check(Transform("compact",obj) == "{\"n\":1.00,\"n\":2}","preserve duplicate keys and precision");
        Check(Transform("unescape",Transform("escape",obj)!)==obj, "escape/unescape round trip");
        Check(Transform("format",new string('x', TextLimit+1))==null && Transform("date","not-a-time")==null,
            "unusable inputs yield no output");
        Check(Transform("format","not json")==null && Transform("decode","%00")=="\0","invalid value handled before clipboard");
        Check(Transform("date","1700000000123")!.Contains(".123 ") && Transform("seconds","1700000000123")=="1700000000"
            && Transform("milliseconds","1700000000")=="1700000000000","time conversion");
        Check(Transform("decode","%E4%B8%AD%20A+B")=="中 A+B" && Transform("unique","b\na\nb")=="b\r\na","clipboard transformations");
        var one = Layout("word",json,lines,stamp);
        var two = Layout(obj,json,lines,stamp);
        Check(!one.TwoRows && one.Fixed.Select(x=>x.Id).SequenceEqual(general.Take(6)), "no match");
        Check(two.TwoRows && two.Fixed.SequenceEqual(one.Fixed) && two.Context.Select(x=>x.Id).SequenceEqual(["pretty","compact","unique"]), "stable first row / priority / dedup");
        Check(Layout(obj,json with { Stop=true },lines,stamp).Context.Count==2,"stop after match");
        Check(Layout(obj,json with { Enabled=false },lines,stamp).Context.Count==2,"disabled rule");
        Check(Layout("{}",json with {Program="other.exe"},lines,stamp).Context.Count==0,"per app");
        Check(Layout("{}",json with {Program="EDITOR.EXE"},lines,stamp).Context.Count==2, "app-specific match");
        Check(Plan(["copy"],[json with {Actions=["pretty","pretty"]},lines],obj,null,_=>true).Context
            .Select(a=>a.Id).SequenceEqual(["pretty","compact","unique"]), "overlapping and repeated IDs");
        var copy = json with { Actions = ["copy"], Stop = true };
        var few = Plan(["copy","search"],[copy,lines],obj,null,_ => true);
        Check(few.Fixed.Select(x=>x.Id).SequenceEqual(["copy","search"]) && few.Context.Count == 2,
            "pinned actions do not move, repeat or block a later match");
        Check(Plan(["copy"], [copy with { Enabled=false }], "text", null, _ => true).Fixed.Single().Id=="copy",
            "disabled rule cannot swallow a fixed action");
        var partial = Plan(general,[json,lines,stamp],"plain",null,x=>x.Id!="translate");
        Check(partial.Fixed.Count == 5 && partial.Context.Count == 0,"do not promote conditional scripts if module disabled");
        Check(Plan(general,[],obj,null,_=>true).Context.Count==3, "unbound legacy extras remain reachable");
        Check(Applies(json with {Program="Editor.exe"},@"D:\bin\EDITOR.EXE") && !Applies(json with {Program="editor.exe"},null),"program scope");
        Check(Plan(["copy"],[json with {Stop=true},lines],obj,null,x=>x.Id=="unique"||x.Id=="copy").Context.Single().Id=="unique","unavailable actions never block later matches");
        var regex = Rule("regex","lookup") with {Pattern=@"^https://example\.org/(?<owner>[^/]+)/(?<repo>[^/]+)$"};
        var captured = Plan(["copy"],[regex],"https://example.org/a b/a?b#c",null,_=>true).Context.Single();
        var input = new SuperActionContext("raw",[],0){Captures=captured.Captures};
        var custom = new SuperCustomAction("abc","test","globe","open"){Target="https://example.org/{match:owner}/{match:repo}"};
        Check(SuperOpenTarget.Prepare(custom,input).FileName=="https://example.org/a%20b/a%3Fb%23c","URL capture encoding");
        Check(!SuperOpenTarget.CapturesAvailable(custom,null) && SuperOpenTarget.CapturesAvailable(custom,captured.Captures),"missing groups");
        Check(Supplies(regex,custom) && !Supplies(json,custom) && !Supplies(regex,custom with {Arguments="{match:unknown}"}), "references validated before saving");
        Check(!SuperOpenTarget.ValidCaptures("https://example.org/{match:}", null) &&
            !SuperOpenTarget.ValidCaptures("https://example.org/{match:a}/{match:broken", null) &&
            !SuperOpenTarget.ValidCaptures(null, "{match:1}") &&
            !SuperOpenTarget.ValidCaptures("https://example.org:{match:repo}/a",null), "malformed captures or dynamic port rejected");
        var optional = regex with {Pattern=@"^(?<owner>x)(?<repo>y)?$"};
        Check(Test(optional,"x",out var missing)==SuperMatchStatus.Yes && !SuperOpenTarget.CapturesAvailable(custom, missing),
            "optional unmatched capture hides action");
        bool Rejected(SuperCustomAction action)
        {
            try { SuperOpenTarget.Prepare(action,input); return false; }
            catch (ArgumentException) { return true; }
        }
        Check(Rejected(custom with {Target="https://{match:owner}/"}) && Rejected(custom with {Target="https://example.org/{match:missing}"}),"fixed authority");
        Check(Rejected(custom with {Target="https://example.org/{match:bad-key}"}) &&
            Rejected(custom with {Target=Environment.ProcessPath,Arguments="{match:}"}), "invalid template refused at execution");
        Check(SuperOpenTarget.Prepare(custom with { Target=Environment.ProcessPath, Arguments="--name {match:owner}" },input)
            .ArgumentList.SequenceEqual(["--name","a b"]),"single argument");
        Check(Test(regex with {Pattern="["},"test",out _)==SuperMatchStatus.Invalid,"invalid regex");
        Check(Test(regex,new string('x',TextLimit+1),out _)==SuperMatchStatus.TooLong,"input limit");
        Check(Test(regex with {Pattern="^(a+)+$"},new string('a',8000)+"!",out _)==SuperMatchStatus.Timeout,"regex timeout");
        Check(Test(Rule("contains") with {Pattern="HELLO"},"hello there",out _)==SuperMatchStatus.Yes,"literal");
        var many = Compose([new("copy")],[new(SuperOperation.Append, Enumerable.Range(1,13).Select(x=>new SuperBinding(x.ToString())).ToList())]);
        Check(many.PageCount==3 && many.Page(3).SequenceEqual(many.Page(0)) && Enumerable.Range(0,3).SelectMany(i=>many.Page(i)).SequenceEqual(many.Context),"overflow reachable");
        var customLayout = Compose([new("old")],[new(SuperOperation.Replace,[new("a"),new("b")]),new(SuperOperation.Append,[new("b"),new("c")]),new(SuperOperation.Hide,[new("b")])]);
        Check(customLayout.Fixed.Single().Id=="a" && customLayout.Context.Single().Id=="c","C: replace/append/hide");
        var order = Compose([new("one"),new("two")],
            [new(SuperOperation.Append, [new("three")]), new(SuperOperation.Hide,[new("one"),new("three")]),
             new(SuperOperation.Append,[new("one")])]);
        Check(order.Fixed.Single().Id=="two" && order.Context.Single().Id=="one","C: a hidden action may be appended later");
        var reset = Compose([new("initial")],[new(SuperOperation.Append,[new("earlier")]),
            new(SuperOperation.Replace,[new("replacement"),new("replacement")])]);
        Check(reset.Fixed.Single().Id=="replacement" && reset.Context.Count==0,"C: replacement drops earlier additions");
        Check(!defaults.SuperPanel.SmartEnabled && defaults.SuperPanel.SmartRules is null,"opt-in legacy");
        var store = new SettingsStore(Path.Combine(Path.GetTempPath(), "smart-"+Guid.NewGuid().ToString("N")), defaults);
        try
        {
            store.Save(defaults with {SuperPanel=defaults.SuperPanel with {SmartEnabled=true,SmartRules=[regex,json],Actions=general}});
            store.Load();
            var saved=store.Current.SuperPanel;
            Check(saved.SmartEnabled && saved.SmartRules is [var first,_] && first.Pattern==regex.Pattern && first.Actions.Single()=="lookup"
                && saved.Actions!.SequenceEqual(general),"settings round trip");
            // Windows 允许其他进程短暂持有只读句柄，期间不能替换目标文件。
            if (OperatingSystem.IsWindows())
            {
                var settingsPath = Path.Combine(store.DirectoryPath, "settings.json");
                var migrated = store.Current;
                var snapshot = File.ReadAllBytes(settingsPath);
                using (var reader = File.Open(settingsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    var save = Task.Run(() => store.Save(defaults));
                    var pending = SpinWait.SpinUntil(() => File.Exists(settingsPath + ".tmp"), 5000);
                    Thread.Sleep(60);
                    reader.Dispose();
                    save.GetAwaiter().GetResult();
                    Check(pending && !File.Exists(settingsPath + ".tmp") && !store.Current.SuperPanel.SmartEnabled,
                        "short-lived file lock is retried");
                }
                var baseline = File.ReadAllBytes(settingsPath);
                using (File.Open(settingsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    bool failed = false;
                    try { store.Save(migrated); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed = true; }
                    Check(failed && !store.Current.SuperPanel.SmartEnabled && File.ReadAllBytes(settingsPath).SequenceEqual(baseline),
                        "persistent lock is reported without losing the last valid settings");
                }
                store.Save(migrated);
                Check(File.ReadAllBytes(settingsPath).SequenceEqual(snapshot), "settings writable again after release");
            }
            var repaired=JsonSerializer.Deserialize("""{"SmartEnabled":true,"SmartRules":[42,{"Id":"x","Name":"Y","Kind":"lines","Actions":["copy"]}],"Actions":["copy"]}""",SettingsJson.Default.SuperPanelSettings)!;
            Check(repaired.SmartRules?.Length==1 && repaired.Actions?.Single()=="copy","invalid rule recovery");
            var nullFlag=JsonSerializer.Deserialize("""{"SmartEnabled":null,"SmartRules":[],"Actions":["search"]}""",SettingsJson.Default.SuperPanelSettings)!;
            Check(!nullFlag.SmartEnabled && nullFlag.SmartRules is [] && nullFlag.Actions?.Single()=="search","null flag leaves legacy actions intact");
            var old=JsonSerializer.Deserialize("""{"Actions":["copy"]}""",SettingsJson.Default.SuperPanelSettings)!;
            Check(!old.SmartEnabled && old.SmartRules==null && old.Actions?.Single()=="copy","old settings opt-in only");
            store.Save(defaults with {SuperPanel=defaults.SuperPanel with {SmartEnabled=true,SmartRules=[]}});
            store.Load();
            Check(store.Current.SuperPanel.SmartRules is [], "empty list survives reload");
            string[] tooMany=Enumerable.Range(0,20).Select(i=>"custom:"+i).ToArray();
            var oversized=Enumerable.Range(1,80).Select(i=>json with {Id="r"+i,Actions=tooMany}).ToArray();
            store.Save(defaults with {SuperPanel=defaults.SuperPanel with {SmartRules=[null!,json,json,.. oversized]}});
            store.Load();
            var limited=store.Current.SuperPanel.SmartRules!;
            Check(limited.Length==SuperSmartRule.Limit && limited[0].Id==json.Id && limited[1].Id=="r1" &&
                limited[1].Actions.Length==SuperSmartRule.ActionsLimit,"normalize IDs, null entries and limits");
        }
        finally { if (Directory.Exists(store.DirectoryPath)) Directory.Delete(store.DirectoryPath,true); }
        return checks;
    }
}
