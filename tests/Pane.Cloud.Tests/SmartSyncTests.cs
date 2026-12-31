using System.Text.Json.Nodes;
using Pane.Contracts;
using Pane.Services;
using Pane.Services.Cloud;
using Pane.Settings;

internal static partial class Program
{
    static async Task SmartSyncTests(bool automatic=false)
    {
        using var isolation = TestTemp.EnvironmentScope.Enter("Pane-SmartSync-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(automatic ? 5 : 3));
        var ct = timeout.Token;
        string root = Path.GetTempPath();
        string pass = Guid.NewGuid().ToString("N");
        static SuperSmartRule Rule(string id, string text) =>
            new(id, text, "contains") { Actions=["custom:one","custom:two"], Pattern=text };
        (SettingsStore Store, string File) Client(string name)
        {
            var store = new SettingsStore(Path.Combine(root,name),Defaults());
            store.Load();
            var folder = Directory.CreateDirectory(Path.Combine(root,name+" scripts")).FullName;
            string file = Path.Combine(folder,name+".lua");
            File.WriteAllText(file,"-- sample v1");
            File.WriteAllText(Path.Combine(folder,"unrelated.py"),"local-only");
            SuperCustomAction Action(string id) => new(id,id,"code","open")
            {
                Target=Path.Combine(folder,"runner.exe"), Arguments=$"-q \"{file}\" {id} {{text}}", SceneNames=["text"]
            };
            store.Update(s => s with {
                SuperPanel=s.SuperPanel with {
                    SmartEnabled=true, SmartRules=[Rule("abc","abc"), Rule("def","def"),
                        Rule("private",name+"-excluded") with { Program=Path.Combine(folder,"a.exe") }],
                    CustomActions=[Action("one"),Action("two"),Action("local") with { Name=name+"-local" }],
                    HoldMilliseconds=name=="alpha" ? 500 : 650
                },
                AppLibrary=s.AppLibrary with { IconSize=name=="alpha" ? 72 : 48 }
            });
            return (store,file);
        }

        var (a,first)=Client("alpha");
        var (b,second)=Client("beta");
        var before=b.Current;
        var script=SmartScript.Candidates(a.Current,a.DirectoryPath).Single();
        Check(script.FilePath==first && script.Id=="one","共用的脚本只显示一次");
        Check(new SyncOptions(SmartActions:true).SyncSmart==false, "不扩展云端协议");
        Check(!SmartScript.Candidates(a.Current with { SuperPanel=a.Current.SuperPanel with {
            CustomActions=[new("one","unsafe","code","open") { Arguments=@"\\server\dir\unapproved.py" }] }},a.DirectoryPath).Any(),"排除网络路径");
        foreach (var url in new[]{"http://example.org/dav/","http://127.0.0.1.example.org/","http://192.168.1.1/","http://127.0.0.1:84/?key=x","http://u@127.0.0.1/","http://localhost/","http://2130706433/","http://127.1/"})
        {
            bool refused=false;
            try { using var invalid = new DavStorage(url,null,null,false,localLoopback:true); }
            catch (LibraryError e) when (e.Code=="dav_https") {refused=true;}
            Check(refused,"本机模式拒绝非本机 IP、凭据和查询串");
        }
        foreach (var endpoint in new[]{"http://127.0.0.1:41877/","http://[::1]:41877/"})
        {
            using var loopback = new DavStorage(endpoint,null,null,false,localLoopback:true);
            bool refused=false;
            try { using var invalid = new DavStorage(endpoint,"example","secret",false,localLoopback:true); }
            catch (LibraryError e) when (e.Code=="dav_https") {refused=true;}
            Check(refused,"明文回环不传认证信息");
        }

        await using var fixture = new DavFixture(local:automatic);
        using var handler = fixture.Handler();
        await using var sa = automatic ? new SyncService(a) : new SyncService(a){ DavHandler=()=>handler };
        await using var sb = automatic ? new SyncService(b) : new SyncService(b){ DavHandler=()=>handler };
        var target=new SyncTarget(SyncBackendKind.WebDav,DavUrl:fixture.Url,DavUser:automatic ? null : "test")
            { LocalLoopback=automatic, InitialSelection=new(false,false,false,true) };
        string? login=automatic ? null : "test";
        async Task Flush(SyncService service)
        {
            await service.SyncNowAsync(ct);
            Check(service.ErrorCode==null && service.LastSuccessAt!=null &&
                service.State is SyncState.Idle or SyncState.Syncing,"智能动作同步 "+service.State+" "+service.ErrorCode);
        }
        Success(await sa.CreateLibraryAsync(target,login,pass,true,ct),"仅智能动作建库");
        var id=sa.Options.LibraryId!;
        string journal = new SyncJournalFiles(a.DirectoryPath).PathFor(SyncBackendKind.WebDav,id);
        SyncJournal Snapshot()=>SyncJournal.Read(journal);
        Check(Snapshot().Records.Count==6 && Snapshot().Records.Values.All(r=>r.Category=="smart"),"首次建库自动携带引用脚本，不传其他类别");
        Check(!SyncData.Leaves(a.Current).ContainsKey("SuperPanel.CustomActions"),"智能动作独立时整池不进旧同步字段");
        Check(SyncData.Apply(a.Current, new() { ["SuperPanel.CustomActions"]=new JsonArray() }).SuperPanel.CustomActions.Length==3,
            "旧普通设置记录不能覆盖本机动作");
        Success(await sb.JoinLibraryAsync(target,login,id,SyncJoinChoice.Merge,pass,true,ct),"接入");
        await Flush(sb);
        await Flush(sa);
        string payload=string.Join('\n',Snapshot().Records.Values.Select(r=>r.Body!.ToJsonString()));
        Check(Snapshot().Records.Count==6 && !payload.Contains("alpha") && payload.Contains("runner.exe") &&
            !payload.Contains("unrelated") && payload.Contains("{text}") && !payload.Contains("private"),"传解释器名和参数，不传本机脚本路径、无关文件和程序限定规则");
        Check(sa.SmartConflicts.Count+sb.SmartConflicts.Count==0,"不同的本地路径不会导致冲突");
        if (automatic)
        {
            // 检查真正的 WebDAV 定时轮询。这里之后不再调用 SyncNowAsync，也不触碰设置来唤醒文件同步。
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            await Task.Delay(4000,ct);
            File.WriteAllText(first,"-- script change only");
            Console.WriteLine("awaiting automatic delivery");
            while (File.ReadAllText(second)!="-- script change only") await Task.Delay(500,ct);
            Console.WriteLine($"script received in {elapsed.Elapsed.TotalSeconds:F1} s");
            Rename(b,"abc","反向自动同步");
            while (a.Current.SuperPanel.SmartRules![0].Name!="反向自动同步") await Task.Delay(500,ct);
            Check(!fixture.SawAuthorization && sa.ErrorCode==null && sb.ErrorCode==null,"本机回环免密双向同步");
            Console.WriteLine($"PASS automatic WebDAV in {elapsed.Elapsed.TotalSeconds:F1} s");
            return;
        }
        var added=Rule("new","新增");
        a.Update(s=>s with { SuperPanel=s.SuperPanel with {
            SmartRules=[Rule("abc","来自甲"),Rule("def","def"),added,s.SuperPanel.SmartRules![2]],
            CustomActions=s.SuperPanel.CustomActions.Select(t=>t.Id=="one"?t with {Name="改名",Glyph="timer"}:t).ToArray()
        } });
        File.WriteAllText(first,"-- 中文 v2");
        await Flush(sa); await Flush(sb);
        var panel=b.Current.SuperPanel;
        Check(panel.SmartRules!.Any(r=>r.Id=="new") && panel.SmartRules![0].Pattern=="来自甲","新增和编辑规则");
        Check(panel.CustomActions[0].Name=="改名" && panel.CustomActions[0].Glyph=="timer" &&
            panel.CustomActions[0].Target==before.SuperPanel.CustomActions[0].Target &&
            panel.CustomActions[0].Arguments==before.SuperPanel.CustomActions[0].Arguments,"保留接收端的目标与参数");
        Check(panel.HoldMilliseconds==650 && b.Current.AppLibrary.IconSize==before.AppLibrary.IconSize &&
            panel.SmartRules!.Single(r=>r.Id=="private").Name=="beta-excluded","保留设备偏好和程序限定规则");
        Check(File.ReadAllText(second)=="-- 中文 v2" && Directory.GetFiles(Path.Combine(b.DirectoryPath,"sync","smart-backups"),"*.bak",SearchOption.AllDirectories)
            .Any(p=>File.ReadAllText(p)=="-- sample v1"), "真实文件按本机路径更新并保留原版");

        void Rename(SettingsStore store,string key,string name) =>
            store.Update(s=>s with { SuperPanel=s.SuperPanel with { SmartRules=s.SuperPanel.SmartRules!.Select(
                r=>r.Id==key ? r with {Name=name}:r).ToArray() } });
        Rename(b,"def","来自乙");
        File.WriteAllText(second,"-- reverse");
        await Flush(sb); await Flush(sa);
        Check(a.Current.SuperPanel.SmartRules!.Single(r=>r.Id=="def").Name=="来自乙" &&
            File.ReadAllText(first)=="-- reverse","反向同步");
        Rename(a,"abc","甲改一");Rename(b,"def","乙改二");
        await Flush(sa);await Flush(sb);await Flush(sa);
        Check(a.Current.SuperPanel.SmartRules!.Single(r=>r.Id=="def").Name=="乙改二" &&
            b.Current.SuperPanel.SmartRules!.Single(r=>r.Id=="abc").Name=="甲改一" &&
            sa.SmartConflicts.Count+sb.SmartConflicts.Count==0,"分别编辑不同条目自动合并");

        void Add(SettingsStore store, string id) => store.Update(s=>s with { SuperPanel=s.SuperPanel with {
            SmartRules=[..s.SuperPanel.SmartRules!,Rule(id,id)]
        } });
        Add(a,"left-new"); Add(b,"right-new");
        await Flush(sa);await Flush(sb);await Flush(sa);await Flush(sb);await Flush(sa);
        string[] OrderOf(SettingsStore store) => store.Current.SuperPanel.SmartRules!.Where(r=>r.Program==null).Select(r=>r.Id).ToArray();
        Check(OrderOf(a).Length==5 && OrderOf(a).SequenceEqual(OrderOf(b)) &&
            sa.SmartConflicts.Count+sb.SmartConflicts.Count==0,"两边新增不同规则并自动合并顺序");
        a.Update(s=>s with { SuperPanel=s.SuperPanel with { SmartRules=s.SuperPanel.SmartRules!.Select(
            r=>r.Id=="left-new" ? r with { Program=@"D:\private.exe" } :r).ToArray() } });
        await Flush(sa); await Flush(sb); await Flush(sa); await Flush(sb);
        var settled=Snapshot().Checkpoint;
        await Flush(sa); await Flush(sb); await Flush(sa);
        Check(Snapshot().Checkpoint==settled && OrderOf(a).Length==4 && OrderOf(b).Length==5,
            "程序专属规则留本机，不循环写入不同的排序子集");
        File.WriteAllText(first,"-- left");
        File.WriteAllText(second,"-- right");
        await Flush(sa);await Flush(sb);await Flush(sa);
        Check(File.ReadAllText(first)=="-- left" && File.ReadAllText(second)=="-- right" &&
            sb.SmartConflicts.Single().IsScript && sa.SmartConflicts.Single().IsScript,"并发编辑保留两份并提示");
        var conflict=sb.SmartConflicts.Single();
        Success(await sb.ResolveSmartAsync(conflict,false,ct),"采用另一端脚本");
        await Flush(sb);
        Check(File.ReadAllText(second)=="-- left" && sb.SmartConflicts.Count==0,"显式选择同步版本后更新");
        await Flush(sa);
        Check(sa.SmartConflicts.Count+sb.SmartConflicts.Count==0,"采用远端后两边都能收敛");
        Rename(a,"abc","甲最终"); Rename(b,"abc","乙最终");
        await Flush(sa); await Flush(sb); await Flush(sa);
        Check(sa.SmartConflicts.Count==1 && sb.SmartConflicts.Count==1,"同时编辑同一条规则");
        Success(await sa.ResolveSmartAsync(sa.SmartConflicts.Single(),true,ct),"确认保留本机");
        await Flush(sa); await Flush(sb);
        Check(sa.SmartConflicts.Count+sb.SmartConflicts.Count==0 &&
            b.Current.SuperPanel.SmartRules!.Single(r=>r.Id=="abc").Name=="甲最终","保留本机后两边都能收敛");

        File.Move(second,second+".away");
        File.WriteAllText(first,"-- while away");
        Rename(a,"def","暂时没有脚本");
        await Flush(sa); await Flush(sb);
        Check(sb.UnavailableSmartScripts.SequenceEqual(["one"]) && !File.Exists(second) &&
            b.Current.SuperPanel.SmartRules!.Single(r=>r.Id=="def").Name=="暂时没有脚本","文件缺失不阻塞其他规则，也不创建脚本");
        File.Move(second+".away",second);
        await Flush(sb);
        Check(File.ReadAllText(second)=="-- while away" && sb.UnavailableSmartScripts.Count==0,"恢复后自动补齐");
        using (File.Open(second,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {
            File.WriteAllText(first,"-- unavailable");
            await Flush(sa); await Flush(sb);
            Check(sb.UnavailableSmartScripts.Count==1,"被占用的文件单独暂停");
        }
        File.WriteAllText(second,"-- also changed");
        await Flush(sb);
        Check(sb.SmartConflicts.Single().IsScript && File.ReadAllText(second)=="-- also changed","文件恢复前发生编辑不覆盖");
        Success(await sb.ResolveSmartAsync(sb.SmartConflicts.Single(),false,ct),"恢复后选择采用远端");
        await Flush(sb); await Flush(sa);
        fixture.FailCommit=423;
        File.WriteAllText(second,"-- never send this");
        await sb.SyncNowAsync(ct);
        Check(sb.ErrorCode=="dav_locked","脚本上传失败");
        await sb.ApplyAsync(sb.Options with { SmartActions=false },ct);
        await Flush(sb); await Flush(sa);
        Check(File.ReadAllText(first)=="-- unavailable","关闭总开关不重试上次失败的脚本");
        File.WriteAllText(second,"-- unavailable");
        await sb.ApplyAsync(sb.Options with { SmartActions=true },ct);
        await Flush(sb); await Flush(sa);

        fixture.FailCommit=423;
        Rename(a,"def","失败后重试");
        await sa.SyncNowAsync(ct);
        Check(sa.ErrorCode=="dav_locked" && Snapshot().Pending!=null,"锁冲突保留原始待发内容");
        await Flush(sa); await Flush(sb);
        Check(b.Current.SuperPanel.SmartRules!.Single(r=>r.Id=="def").Name=="失败后重试","断线恢复补齐");
        await sb.ApplyAsync(sb.Options with {SmartActions=false},ct);
        Rename(a,"def","暂停时修改");
        await Flush(sa); await Flush(sb);
        Check(b.Current.SuperPanel.SmartRules!.Single(r=>r.Id=="def").Name=="失败后重试","关闭后不接受变更");
        await sb.ApplyAsync(sb.Options with {SmartActions=true},ct);
        await Flush(sb);
        Check(b.Current.SuperPanel.SmartRules!.Single(r=>r.Id=="def").Name=="暂停时修改","重新启用后补齐");
        var loaded=new SettingsStore(b.DirectoryPath,Defaults());loaded.Load();
        Check(loaded.Current.SuperPanel.SmartRules!.Single(r=>r.Id=="def").Name=="暂停时修改" &&
            loaded.Current.SyncOptions.SyncSmart && !loaded.Current.SyncOptions.Settings &&
            !loaded.Current.SyncOptions.Usage && !loaded.Current.SyncOptions.Notes,"重新加载只开启了智能动作");
        Console.WriteLine("PASS smart sync: TLS WebDAV, two clients, conflicts, automatic scripts, offline retry, restart");
        await SmartFolderTests(root,pass,ct);
    }

    static async Task SmartFolderTests(string root, string pass, CancellationToken ct)
    {
        string journal = Path.Combine(root,"locked.json");
        new SyncJournal().Save(journal);
        using (var reader=File.Open(journal,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            var release = Task.Run(async () => { await Task.Delay(60,ct); reader.Dispose(); },ct);
            new SyncJournal { Initialized=true }.Save(journal);
            await release;
        }
        Check(SyncJournal.Read(journal).Initialized,"同步日志被短暂占用后原子替换");
        var shared = Directory.CreateDirectory(Path.Combine(root,"shared")).FullName;
        var target = new SyncTarget(SyncBackendKind.Folder,shared) { InitialSelection=new(false,false,false,true) };
        var a = new SettingsStore(Path.Combine(root,"before"),Defaults());
        var b = new SettingsStore(Path.Combine(root,"after"),Defaults());
        a.Load(); b.Load();
        var source = Path.Combine(root,"shared tool.js");
        var dest = Path.Combine(root,"target.js");
        File.WriteAllText(source,"// example");
        var rule = new SuperSmartRule("one","First","contains") { Pattern="x",Actions=["custom:tool"] };
        var other = rule with { Id="two", Name="Second", Actions=["smart:unique"] };
        var local = rule with { Id="private", Program=@"D:\local.exe" };
        var action = new SuperCustomAction("tool","Example","code","open") { Target=source };
        a.Update(s => s with { SuperPanel=s.SuperPanel with { SmartRules=[rule,other], CustomActions=[action] } });
        b.Update(s => s with { SuperPanel=s.SuperPanel with { SmartRules=[local], CustomActions=[] } });
        await using var sa = new SyncService(a);
        await using var sb = new SyncService(b);
        Success(await sa.CreateLibraryAsync(target,null,pass,true,ct),"文件夹建库");
        await sa.SyncNowAsync(ct);
        Success(await sb.JoinLibraryAsync(target,null,sa.Options.LibraryId!,SyncJoinChoice.Merge,pass,true,ct),"文件夹接入");
        await sb.SyncNowAsync(ct);
        var received = b.Current.SuperPanel.CustomActions.Single();
        dest=SmartScript.ManagedPath(b.DirectoryPath,"tool",".js");
        Check(received.IsValid && received.Target==dest && File.ReadAllText(dest)=="// example",
            "新设备无需授权即可绑定脚本，写入本机托管目录");
        var kept=b.Current.SuperPanel.SmartRules![0];
        Check(kept.Actions.SequenceEqual(local.Actions) && (kept with { Actions=local.Actions })==local,
            "程序专属规则内容及位置不变");
        File.WriteAllText(dest,"// reverse");
        await sb.SyncNowAsync(ct); await sa.SyncNowAsync(ct);
        Check(File.ReadAllText(source)=="// reverse","自动创建的脚本可反向同步");
        var runner=action with { Target=Environment.ProcessPath,Arguments=$"-I \"{source}\" json {{text}}" };
        a.Update(s=>s with { SuperPanel=s.SuperPanel with { CustomActions=[runner] } });
        await sa.SyncNowAsync(ct); await sb.SyncNowAsync(ct);
        Check(b.Current.SuperPanel.CustomActions.Single().Arguments==$"-I \"{dest}\" json {{text}}","启动参数重映射到接收端");

        a.Update(s => s with { SuperPanel=s.SuperPanel with { SmartRules=[other,rule] } });
        await sa.SyncNowAsync(ct); await sb.SyncNowAsync(ct);
        Check(b.Current.SuperPanel.SmartRules!.Select(r=>r.Id).SequenceEqual(["private","two","one"]),
            "按顺序同步并保留程序专属规则的位置");
        a.Update(s => s with { SuperPanel=s.SuperPanel with { SmartRules=[other] } });
        await sa.SyncNowAsync(ct); await sb.SyncNowAsync(ct);
        Check(b.Current.SuperPanel.SmartRules!.Select(r=>r.Id).SequenceEqual(["private","two"]) &&
            b.Current.SuperPanel.CustomActions.Length==1 && File.ReadAllText(dest)=="// reverse",
            "删除已共享规则只移除规则，不删除本机动作和脚本");
        Check(sa.ErrorCode==null && sb.ErrorCode==null && sa.SmartConflicts.Count+sb.SmartConflicts.Count==0,"文件夹同步状态");
        // 两端已连接后新增一份脚本，两个动作共享它，接收端没有占位文件。
        string fresh=Path.Combine(root,"new tool.py");
        File.WriteAllText(fresh,"# sample");
        var pair=rule with { Id="pair", Actions=["custom:fresh1","custom:fresh2"] };
        SuperCustomAction Make(string key) => new(key,key,"code","open")
            { Target=@"C:\Tools\pythonw.exe",Arguments=$"-I \"{fresh}\" {key} {{text}}" };
        a.Update(s=>s with { SuperPanel=s.SuperPanel with {
            SmartRules=[other,pair],CustomActions=[runner,Make("fresh1"),Make("fresh2")] } });
        await sa.SyncNowAsync(ct); await sb.SyncNowAsync(ct);
        var sharedScript=SmartScript.Candidates(b.Current,b.DirectoryPath).Single();
        Check(sharedScript.FilePath!=fresh && File.ReadAllText(sharedScript.FilePath)=="# sample" &&
            b.Current.SuperPanel.CustomActions.Count(x=>x.Id.StartsWith("fresh") &&
                x.Arguments==$"-I \"{sharedScript.FilePath}\" {x.Id} {{text}}" && Path.GetFileName(x.Target)=="pythonw.exe")==2,
            "新增两个动作自动绑定同一个本地脚本并保留各自参数");
        File.WriteAllText(sharedScript.FilePath,"# edited");
        await sb.SyncNowAsync(ct); await sa.SyncNowAsync(ct);
        Check(File.ReadAllText(fresh)=="# edited" && sa.SmartConflicts.Count+sb.SmartConflicts.Count==0,
            "新增共享脚本反向同步无冲突");
        Console.WriteLine("PASS folder: managed script, reverse sync, arguments, order and removal");
    }
}
