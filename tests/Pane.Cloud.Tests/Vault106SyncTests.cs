using System.Reflection;
using System.Security.Cryptography;
using Pane.Contracts;
using Pane.Services.Ai;
using Pane.Services.Cloud;
using Pane.Settings;

internal static partial class Program
{
    /// <summary>
    /// PANE-106（任务 200 7.3）：密钥库 &lt;数据目录&gt;\agent\ 不进任何同步（Pane 云、网盘、WebDAV 共用同一套同步类别）。
    /// 同步只认固定的几类记录：settings、usage 两个特殊类别，加上 clip、cliptags、control、notes、smart；没有按目录搬文件的类别。
    /// 这里固定类别清单（新增类别时必须重新确认不含 agent\），并核对 agent\ 里的值、名字不会出现在设置同步叶子里。
    /// </summary>
    static async Task Vault106SyncTests()
    {
        int before = checks;
        var root = Directory.CreateTempSubdirectory("Pane-106-sync-");
        try
        {
            string marker = "VAULT106" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
            string agent = Path.Combine(root.FullName, "agent");
            Directory.CreateDirectory(Path.Combine(agent, "secrets"));
            File.WriteAllText(Path.Combine(agent, "vault.json"), "{\"version\":1,\"secrets\":[{\"id\":\"sec_" + marker + "\",\"name\":\"" + marker + "\"}]}");
            new SecretStore(Path.Combine(agent, "secrets")).Write("sec_" + marker, "sk-proj-" + marker);

            var store = new SettingsStore(root.FullName, Defaults());
            var protectedScript = Path.Combine(agent,"secrets","private.py");
            File.WriteAllText(protectedScript,marker);
            var defaults = Defaults();
            store.Save(defaults with {
                Modules = new() { ["agent"] = true },
                SyncOptions = new SyncOptions { Enabled=true, Clipboard=true, Backend=SyncBackendKind.Folder,
                    SmartActions=true, SmartScripts=new() { ["vault"]=protectedScript } },
                SuperPanel = defaults.SuperPanel with {
                    SmartRules=[new("rule","Rule","json") { Actions=["custom:vault"] }],
                    CustomActions=[new("vault","Example","code","open") { Target=protectedScript }]
                }
            });
            await using var sync = new SyncService(store);
            var field = typeof(SyncService).GetField("categories", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("SyncService.categories 不在了：请同步更新本测试");
            var names = ((System.Collections.IDictionary)field.GetValue(sync)!).Keys.Cast<string>().OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Check(names.SequenceEqual(["clip", "cliptags", "control", "notes", "smart"]), "106 固定同步类别 " + string.Join(",", names));
            var smart = (ISyncCategory)((System.Collections.IDictionary)field.GetValue(sync)!)["smart"]!;
            var journal = new SyncJournal();
            smart.Capture(journal,new byte[32],"local");
            Check(journal.Records.Count==3 && journal.Records.Values.All(r => r.Body != null && !SmartItems.Script(r.Body)
                && !r.Body.ToJsonString().Contains(marker,StringComparison.Ordinal)),
                "106 即使本机已批准，智能动作也不能采集密钥库目录中的脚本");
            Check(!names.Any(n => n.Contains("agent", StringComparison.OrdinalIgnoreCase) || n.Contains("secret", StringComparison.OrdinalIgnoreCase) || n.Contains("vault", StringComparison.OrdinalIgnoreCase)),
                "106 没有密钥库的同步类别");
            var leaves = SyncData.Leaves(store.Current);
            Check(!leaves.Any(p => p.Key.StartsWith("Agent", StringComparison.Ordinal) || (p.Value?.ToJsonString().Contains(marker, StringComparison.Ordinal) ?? false)),
                "106 设置同步叶子里没有 Agent 设置和密钥库内容");
            Console.WriteLine($"PASS vault 106 no-sync assertions={checks - before}");
        }
        finally { root.Delete(true); }
    }
}
