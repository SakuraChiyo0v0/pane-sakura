using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Pane.Contracts;
using Pane.Settings;

namespace Pane.Services.Cloud;

internal sealed partial class SyncService
{
    public IReadOnlyList<string> UnavailableSmartScripts => Options.SyncSmart ? smart.Unavailable : [];
    public IReadOnlyList<SmartSyncConflict> SmartConflicts => Options.SyncSmart ? smart.Conflicts : [];

    public Task<CloudResult> ResolveSmartAsync(SmartSyncConflict conflict, bool keepLocal, CancellationToken ct) =>
        Operation(async () =>
        {
            await StopWorker();
            var o = Options;
            if (!o.SyncSmart || !o.Enabled || unlocked == null || o.LibraryId != unlockedLibrary || o.LibraryId == null)
                throw new LibraryError("smart_changed");
            var path = journals.PathFor(o.Backend,o.LibraryId);
            var j = journals.Load(path,LibraryEnvelope.KeyId(unlocked));
            if (j.Pending != null || !j.Records.TryGetValue(conflict.Id,out var r) || !r.SmartConflict ||
                r.SmartIncoming == null) throw new LibraryError("smart_changed");
            smart.Capture(j,unlocked,localDeviceId);
            if (!j.Records.ContainsKey(conflict.Id) || !r.SmartConflict || r.SmartIncoming == null || smart.Describe(conflict.Id,r) != conflict)
                throw new LibraryError("smart_changed");
            if (keepLocal) r.SmartIncoming=null;
            r.SmartConflict=false;
            smart.Apply(j);
            if (r.SmartConflict || r.SmartIncoming != null || r.Body == null) throw new LibraryError("smart_changed");
        // 两种选择都写一条以双方版本为父提交的新记录，另一台只需接收一次。
        r.Dirty=true;
            j.Save(path);
        },ct);

    // 复用同步库的加密记录、因果关系、断线重试及检查点。每条规则和每个文件分别处理。
    sealed class SmartActionsCategory(SettingsStore store) : ISyncCategory
    {
        internal const string Category = "smart";
        public string Name => Category;
        public bool Enabled(SyncOptions options) => options.SyncSmart;
        internal IReadOnlyList<SmartSyncConflict> Conflicts { get; private set; } = [];
        internal IReadOnlyList<string> Unavailable { get; private set; } = [];
        public bool CanSend(SyncRecord r) => !r.SmartConflict && r.Body != null &&
            (!SmartItems.Script(r.Body) || !Unavailable.Contains(SmartItems.Key(r.Body)[7..]));

        static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        internal string? Selection()
        {
            var settings = store.Current;
            if (!settings.SyncOptions.SyncSmart) return null;
            var scripts = Scripts(settings);
            return scripts.Count == 0 ? null : Hash(string.Join("\n",scripts.OrderBy(kv => kv.Key,StringComparer.Ordinal)
                .Select(kv => kv.Key + "\0" + kv.Value.FilePath)));
        }

        internal static bool OutOfScope(SyncJournal j, SyncOptions options, string? selection)
        {
            if (j.Pending?["snapshots"] is not JsonObject pending) return false;
            return pending.Any(kv => j.Records.GetValueOrDefault(kv.Key)?.Category switch
            {
                Category => !options.SyncSmart || selection != j.ScriptSelection && kv.Value is JsonObject item && SmartItems.Script(item),
                "settings" => options.SyncSmart && (string?)kv.Value?["k"] == "SuperPanel.CustomActions",
                _ => false
            });
        }
        Dictionary<string,SmartScript> Scripts(PaneSettings s) =>
            SmartScript.Candidates(s,store.DirectoryPath).ToDictionary(f => "script/" + f.Id);

        public void Capture(SyncJournal j, byte[] key, string device)
        {
            var settings = store.Current;
            if (!Enabled(settings.SyncOptions)) return;
            var seen = new HashSet<string>();
            var unavailable = new List<string>();
            void Track(JsonObject body)
            {
                var id = SyncCrypto.Id(key,Category,SmartItems.Key(body));
                seen.Add(id);
                var previous = j.Records.GetValueOrDefault(id);
                if (previous?.Unknown != null || JsonNode.DeepEquals(previous?.Body,body)) return;
                var record = Local(j,id,Category,device);
                record.Body = body;
                if (record.SmartIncoming != null)
                {
                    // 上次无法写入的期间，本机可能也修改了文件。
                    record.SmartConflict = !JsonNode.DeepEquals(body,record.SmartIncoming);
                    if (!record.SmartConflict) { record.SmartIncoming=null; record.Dirty=false; }
                }
            }
            foreach (var item in SmartItems.Settings(settings.SuperPanel,Scripts(settings))) Track(item);
            foreach (var script in Scripts(settings).Values)
            {
                var id = SyncCrypto.Id(key,Category,"script/" + script.Id);
                seen.Add(id);
                try
                {
                    // 新绑定的本机空文件只作接收位置，不将空内容推给其他设备。
                    var bytes = script.Read(allowEmpty: j.Records.GetValueOrDefault(id)?.Body == null);
                    if (bytes.Length > 0) Track(SmartItems.FileItem(script.Id,bytes));
                }
                catch (Exception e) when (SmartScript.Unavailable(e))
                {
                    unavailable.Add(script.Id);
                }
            }
            Unavailable = unavailable.ToArray();
            foreach (var (id,r) in j.Records.Where(p => p.Value.Category == Category && !seen.Contains(p.Key)).ToArray())
            {
                if (r.Unknown != null || r.SmartIncoming != null && SmartItems.Script(r.SmartIncoming) || j.Pending?["snapshots"]?[id] != null) continue;
                // 只同步之前已共享规则的删除。程序限定、解除引用和文件缺失均不能删除其他设备的文件。
                if (r.Body is {} body && SmartItems.IsRule(body) && settings.SuperPanel.SmartRules is {} rules &&
                    !rules.Any(rule => rule.Id == SmartItems.Key(body)[5..]))
                    Track(SmartItems.Removed(SmartItems.Key(body)[5..]));
                else j.Records.Remove(id);
            }
        }

        public Task<JsonObject> Encode(string id, SyncRecord record, byte[] key, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var body = record.Body ?? throw new InvalidDataException();
            SmartItems.Check(body);
            return Task.FromResult(new JsonObject { ["c"]=Category, ["id"]=id, ["base"]=record.Base,
                ["data"]=SyncCrypto.Encrypt(key,Category,id,body.ToJsonString()) });
        }

        public Task Receive(SyncJournal j, JsonObject wire, byte[] key, bool initial, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (wire["data"] == null) return Task.CompletedTask;
            string id=(string)wire["id"]!, writer=(string)wire["dev"]!;
            var body = JsonNode.Parse(SyncCrypto.Decrypt(key,Category,id,(string)wire["data"]!))!.AsObject();
            if ((int?)body["v"] != 1 && !SmartItems.Launch(body))
            {
                j.Records[id] = new() { Category=Category, Unknown=wire.DeepClone().AsObject() };
                return Task.CompletedTask;
            }
            SmartItems.Check(body);
            string k=SmartItems.Key(body);
            if (SyncCrypto.Id(key,Category,k) != id) throw new InvalidDataException("smart id");
            var r=j.Records.GetValueOrDefault(id);
            if (r == null || r.Unknown != null) j.Records[id]=r=new() { Category=Category };
            // 旧版只有名称和图标，不能用它清空本机已有的启动信息。
            if (r.Body != null && SmartItems.Launch(r.Body) && !SmartItems.Launch(body) &&
                k.StartsWith("action/") && JsonNode.DeepEquals(r.Body["val"]!["name"],body["val"]!["name"]) &&
                JsonNode.DeepEquals(r.Body["val"]!["glyph"],body["val"]!["glyph"])) return Task.CompletedTask;
            var op=(string?)wire["opId"];
            if (op != null && op == r.Operation) return Task.CompletedTask;
            bool concurrent = r.Writer != null && ((long?)wire["parents"]?[r.Writer] ?? 0) < r.Base;
            bool same = JsonNode.DeepEquals(body,r.Body);
            bool compatibleOrder = SmartItems.IsOrder(body) && r.Body != null && SmartItems.SameOrder(body,r.Body);
            // 对端明确保留了自己的版本，且已经看过本机版本。不要再弹同一个冲突。
            bool resolved = r.SmartConflict && !r.Dirty && JsonNode.DeepEquals(r.SmartIncoming,body) &&
                r.Applied != null && r.Applied.All(p => ((long?)wire["parents"]?[p.Key] ?? 0) >= (long)p.Value!);
            r.SmartConflict = !same && !resolved && !compatibleOrder && (r.Dirty || concurrent || r.SmartConflict);
            r.SmartIncoming = same ? null : body;
            r.Dirty &= r.SmartConflict;
            r.Writer = r.Device = writer;
            r.Base = (long)wire["seq"]!;
            r.Operation = op;
            return Task.CompletedTask;
        }
        public void Rejected(SyncJournal journal, JsonObject rejection) => throw new InvalidDataException();

        internal SmartSyncConflict Describe(string id, SyncRecord r)
        {
            var incoming = r.SmartIncoming!;
            string k = SmartItems.Key(incoming);
            bool script = SmartItems.Script(incoming);
            string title = script ? Path.GetFileName(Scripts(store.Current).GetValueOrDefault(k)?.FilePath) ?? k :
                k == SmartItems.Order ? "" : (string?)incoming["val"]?["Name"] ?? (string?)incoming["val"]?["name"] ??
                (string?)r.Body?["val"]?["Name"] ?? k;
            return new(id, Hash(r.Body?.ToJsonString() + "\0" + incoming.ToJsonString()),title,script);
        }

        public void Apply(SyncJournal journal)
        {
            var changes = journal.Records.Values.Where(r => r.Category == Category && r.SmartIncoming != null && !r.SmartConflict)
                .OrderBy(r => SmartItems.IsRule(r.SmartIncoming!) ? 0 : SmartItems.Script(r.SmartIncoming!) ? 3 : SmartItems.IsOrder(r.SmartIncoming) ? 2 : 1).ToArray();
            string? directory = null;
            string Backup(string name)
            {
                directory ??= Path.Combine(store.DirectoryPath,"sync","smart-backups",DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff"));
                Directory.CreateDirectory(directory);
                return Path.Combine(directory,name);
            }

            if (changes.Length > 0) store.UpdateFromSync(current =>
            {
                if (!Enabled(current.SyncOptions)) throw new LibraryError("smart_changed");
                var panel = current.SuperPanel;
                foreach (var item in changes)
                {
                    var incoming = item.SmartIncoming!;
                    string k = SmartItems.Key(incoming);
                    if (SmartItems.Script(incoming))
                    {
                        if (!Scripts(current with { SuperPanel=panel }).TryGetValue(k,out var script)) continue;
                        try
                        {
                            byte[] expected = item.Body == null ? [] : Convert.FromBase64String((string)item.Body["val"]!);
                            var bytes = Convert.FromBase64String((string)incoming["val"]!);
                            var name = Path.GetFileName(script.FilePath);
                            if (name.Length > 100) name=name[..100];
                            if (item.Body == null && !File.Exists(script.FilePath) && script.CreateManaged(store.DirectoryPath,bytes))
                                Unavailable = Unavailable.Where(id => id != script.Id).ToArray();
                            else item.SmartConflict = !script.Replace(expected,bytes,Backup(name + "." + Hash(k)[..10] + ".bak"));
                        }
                        catch (Exception e) when (SmartScript.Unavailable(e))
                        {
                            if (!Unavailable.Contains(script.Id)) Unavailable = [..Unavailable,script.Id];
                            continue;
                        }
                    }
                    else
                    {
                        var updated = SmartItems.Merge(panel,incoming,item.Body,Scripts(current with { SuperPanel=panel }),store.DirectoryPath);
                        item.SmartConflict = updated == null;
                        if (updated != null) panel = updated;
                    }
                    if (item.SmartConflict) continue;
                    if (SmartItems.IsOrder(incoming)) (item.Body,item.Dirty) = SmartItems.AcceptOrder(panel,incoming);
                    else item.Body=incoming;
                    item.SmartIncoming = null;
                }
                if (ReferenceEquals(panel,current.SuperPanel)) return current;
                File.Copy(Path.Combine(store.DirectoryPath,"settings.json"),Backup("settings.json"));
                return current with { SuperPanel=panel };
            });
            Conflicts = journal.Records.Where(p => p.Value.Category == Category && p.Value.SmartConflict &&
                (!SmartItems.Script(p.Value.SmartIncoming!) || !Unavailable.Contains(SmartItems.Key(p.Value.SmartIncoming!)[7..])))
                .Select(p => Describe(p.Key,p.Value)).ToArray();
        }
    }
}
