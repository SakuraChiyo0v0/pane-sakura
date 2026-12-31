using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Pane.Contracts;
using Pane.Services.Updates;
using Pane.Services.Setup;

internal static class UpdateTests
{
    public static async Task<int> Run()
    {
        int count = 0;
        void Check(bool ok, string name) { count++; if (!ok) throw new Exception("023: " + name); }
        string root = Path.Combine(Path.GetTempPath(), "Pane-018-update-unit-" + Guid.NewGuid().ToString("N"));
        await using var server = new UpdateServer();
        bool auto = false;
        UpdateService Service(string suffix = "main", Action<string>? install = null) => new("0.1.99", Path.Combine(root, suffix), () => auto, install ?? (_ => { }), server.Url);
        try
        {
            // 旧选项、旧缓存和同名的上游包都不能改变生产更新渠道。这里不发起外网请求。
            const string repo = "https://github.com/SakuraChiyo0v0/pane-sakura";
            const string version = "2.4.0", name = "Pane-Setup-2.4.0.exe";
            Check(UpdateService.ProductionSource.AbsoluteUri == "https://api.github.com/repos/SakuraChiyo0v0/pane-sakura/releases/latest", "Sakura feed");
            string production = Path.Combine(root, "sakura");
            var note = new UpdateRelease(version, "", null, 3, repo + "/releases/tag/v" + version);
            void Seed(string folder, UpdateRelease release, UpdateOrigin origin)
            {
                var bytes = new byte[] { 1, 2, 3 };
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, name), bytes);
                var record = new CachedUpdate(release, Convert.ToHexString(SHA256.HashData(bytes)), origin);
                File.WriteAllText(Path.Combine(folder, "ready.json"), JsonSerializer.Serialize(record, ReleaseNotesJson.Default.CachedUpdate));
            }
            var isolated = Path.Combine(production, UpdateService.CacheFolder);
            Seed(Path.Combine(production, "updates"), note, UpdateOrigin.GitHub);
            UpdateService Production(UpdateSource old) => new("2.3.0", production, () => false,
                _ => throw new Exception("unexpected installation"), selectedSource: () => old);
            foreach (var old in new[] { UpdateSource.GitHub, UpdateSource.MirrorChyan, UpdateSource.PaneCloud })
            {
                using var svc = Production(old);
                Check(svc.EffectiveSource == UpdateSource.GitHub && svc.State == UpdateState.Idle, "ignore legacy source and cache " + old);
            }
            var other = note with { PageUrl = "https://github.com/other/app/releases/tag/v" + version };
            Seed(isolated, other, UpdateOrigin.GitHub);
            using (var svc = Production(UpdateSource.GitHub))
                Check(svc.State == UpdateState.Idle, "ignore another repository's cached release");
            Seed(isolated, note, UpdateOrigin.MirrorChyan);
            using (var svc = Production(UpdateSource.GitHub))
                Check(svc.State == UpdateState.Idle, "ignore legacy mirror cache");
            Seed(isolated, note, UpdateOrigin.GitHub);
            using (var svc = Production(UpdateSource.PaneCloud))
            {
                Check(svc.State == UpdateState.Ready && svc.Latest?.Version == version, "restore verified Sakura cache");
                static JsonElement Asset(string url)
                {
                    using var json = JsonDocument.Parse("{\"browser_download_url\":\"" + url + "\"}");
                    return json.RootElement.Clone();
                }
                var address = repo + "/releases/download/v2.4.0/" + name;
                Check(svc.ReleaseAsset(Asset(address), version, name).AbsoluteUri == address, "matching release asset");
                Check(svc.ReleasePage(note.PageUrl, version).AbsoluteUri == note.PageUrl, "matching release page");
                Check(svc.ValidateUrl("https://release-assets.githubusercontent.com/test").Host == "release-assets.githubusercontent.com", "GitHub download redirect");
                void Reject(Func<Uri> attempt)
                {
                    try { attempt(); }
                    catch (InvalidDataException) { Check(true, "refused alternate source"); return; }
                    throw new Exception("Accepted a release from a different source");
                }
                Reject(() => svc.ReleaseAsset(Asset(address), "2.4.1", name));
                Reject(() => svc.ReleaseAsset(Asset(address.Replace("pane-sakura", "another")), version, name));
                Reject(() => svc.ReleaseAsset(Asset(address), version, "SHA256SUMS.txt"));
                Reject(() => svc.ReleasePage(other.PageUrl, version));
                Reject(() => svc.ValidateUrl("https://github.com/other/app/releases/download/v2.4.0/file.zip"));
                Reject(() => svc.ValidateUrl("https://unrelated.githubusercontent.com/test"));
                Reject(() => svc.ValidateUrl("http://release-assets.githubusercontent.com/test"));
            }
            const string first = "2.3.0-sakura.1", ninth = "2.3.0-sakura.9", tenth = "2.3.0-sakura.10";
            Check(SetupFiles.CompareVersions(first, "2.4.0") > 0, "Sakura follows the legacy release");
            Check(SetupFiles.CompareVersions(tenth, ninth) > 0, "numeric revision");
            Check(SetupFiles.CompareVersions(tenth, "2.3.1-sakura.1") < 0, "new upstream resets revision");
            Check(SetupFiles.CompareVersions(first + "+abc", first) == 0, "ignore build metadata");
            Check(SetupFiles.CompareVersions("1.0.0.831", "1.0.0") == 0, "legacy PE build");
            foreach (var invalid in new[] { "2.3.0-sakura.0", "2.3.0-sakura.01", "2.03.0-sakura.1",
                         "2.3.0.1-sakura.1", "2.3.0-sakura.2147483648", "2.3.0-sakura.１", "2.3.0-beta.1",
                         "2.3.0-Sakura.1", first + "\n", first + "+abc", first + "/file", "2.4.0\n" })
                Check(!SetupFiles.IsReleaseVersion(invalid), "invalid release " + invalid);
            await using (var feed = new UpdateServer { Version = tenth })
            {
                string profile = Path.Combine(root, "revision");
                UpdateService Client(string current) => new(current, profile, () => false,
                    _ => throw new Exception("unexpected installation"), feed.Url);
                using (var client = Client(ninth))
                {
                    await client.CheckAsync(default);
                    Check(client.State == UpdateState.Available && client.Latest?.Version == tenth, "Sakura upgrade");
                    await client.DownloadAsync(default);
                    Check(client.State == UpdateState.Ready, "Sakura download");
                }
                using (var restored = Client(ninth))
                    Check(restored.State == UpdateState.Ready && restored.Latest?.Version == tenth, "Sakura restore");
                using var installed = Client(tenth);
                feed.Version = "2.4.0";
                await installed.CheckAsync(default);
                Check(installed.State == UpdateState.UpToDate, "no downgrade to legacy release");
            }
            count += await IncrementalUpdateTests.Run(root);
            using var service = Service();
            Check(service.FailedStep == null, "Idle 没有失败阶段");
            int changes = 0; service.Changed += (_, _) => { changes++; Check(service.State == UpdateState.Failed || service.FailedStep == null, "非失败事件清空阶段"); };
            await service.CheckAsync(default);
            Check(service.State == UpdateState.Available && service.Latest?.Version == "0.1.100", "99 < 100，新版可下载");
            Check(service.Latest?.Notes == "标题\n更新内容" && service.LastChecked != null, "说明转纯文本，检查时间");
            Check(server.UserAgent && !server.Credentials, "User-Agent，无凭据");
            await service.DownloadAsync(default);
            Check(service.State == UpdateState.Ready && service.DownloadProgress == 1 && changes > 3, "下载核对及状态事件");
            int downloads = server.Downloads;
            await service.CheckAsync(default);
            Check(service.State == UpdateState.Ready && server.Downloads == downloads, "已下载的版本直接 Ready");
            using (var restart = Service()) { await restart.CheckAsync(default); Check(restart.State == UpdateState.Ready && server.Downloads == downloads, "服务重建后复用并核对缓存"); }
            server.Version = "0.1.99"; await service.CheckAsync(default); Check(service.State == UpdateState.UpToDate && service.Latest == null, "已是最新");
            server.Version = "0.1.100"; server.Draft = true; await service.CheckAsync(default); Check(service.State == UpdateState.UpToDate, "忽略草稿");
            server.Draft = false; server.Preview = true; await service.CheckAsync(default); Check(service.State == UpdateState.UpToDate, "忽略预发布"); server.Preview = false;
            foreach (int status in new[] { 403, 429 })
            {
                using var limited = Service("limit" + status); server.Status = status;
                await limited.CheckAsync(default); int requests = server.Requests;
                await limited.CheckAsync(default); Check(limited.State == UpdateState.Failed && server.Requests == requests, status + " 限流不重试");
            }
            server.Status = 200;
            using (var bad = Service("bad"))
            {
                server.BadHash = true; await bad.CheckAsync(default); await bad.DownloadAsync(default);
                Check(bad.State == UpdateState.Failed && !Directory.EnumerateFiles(Path.Combine(root, "bad", UpdateService.CacheFolder)).Any(), "核对不符删除临时包");
                server.BadHash = false; await bad.DownloadAsync(default); Check(bad.State == UpdateState.Ready, "失败后可重试");
            }
            using (var offline = Service("offline"))
            {
                server.Disconnect = true; await offline.CheckAsync(default); Check(offline.State == UpdateState.Failed, "断网失败"); Check(offline.FailedStep == UpdateStep.Check, "检查失败阶段");
                server.Disconnect = false; await offline.CheckAsync(default); server.BreakDownload = true; await offline.DownloadAsync(default);
                Check(offline.State == UpdateState.Failed, "下载中断失败"); Check(offline.FailedStep == UpdateStep.Download, "下载失败阶段"); server.BreakDownload = false;
                await offline.DownloadAsync(default); Check(offline.State == UpdateState.Ready, "断网恢复下载"); Check(offline.FailedStep == null, "成功清空失败阶段");
            }
            using (var cancelled = Service("cancel"))
            {
                await cancelled.CheckAsync(default); server.Slow = true;
                using var token = new CancellationTokenSource(100); await cancelled.DownloadAsync(token.Token);
                Check(cancelled.State == UpdateState.Available && !Directory.EnumerateFiles(Path.Combine(root, "cancel", UpdateService.CacheFolder)).Any(), "下载取消清理"); server.Slow = false;
            }
            auto = true;
            using (var automatic = Service("auto")) { await automatic.CheckAsync(default); Check(automatic.State == UpdateState.Ready, "自动设置打开时连续下载"); }
            using (var automaticFailure = Service("auto-failed"))
            {
                server.BadHash = true; await automaticFailure.CheckAsync(default);
                Check(automaticFailure.FailedStep == UpdateStep.Download, "检查后自动下载失败属于下载阶段");
                server.BadHash = false;
            }
            auto = false;
            using (var installFailure = Service("install-failed", _ => throw new IOException()))
            {
                await installFailure.CheckAsync(default); await installFailure.DownloadAsync(default); installFailure.InstallAndRestart();
                Check(installFailure.FailedStep == UpdateStep.Install, "安装失败阶段");
                await installFailure.CheckAsync(default); Check(installFailure.FailedStep == null, "再次成功清空安装失败");
            }
            string? launched = null;
            using (var installer = Service("install", path => launched = path))
            {
                installer.InstallAndRestart(); Check(launched == null, "非 Ready 不启动");
                await installer.CheckAsync(default); await installer.DownloadAsync(default); installer.InstallAndRestart();
                Check(launched != null && File.Exists(launched), "Ready 启动核对过的包");
                server.Version = "0.1.101"; await installer.CheckAsync(default); await installer.DownloadAsync(default);
                Check(Directory.GetFiles(Path.Combine(root, "install", UpdateService.CacheFolder), "*.exe").Length == 1, "只保留最新安装包");
            }
            Check(UpdateService.PlainNotes(new string('a', 2100)).Length == 2000, "说明长度限制");
            // 预热共享 Timer 队列后测服务本身，不把运行时首次启动的共享线程算成服务常驻线程。
            using (var warm = Service("warm")) { }
            GC.Collect(); GC.WaitForPendingFinalizers(); long before = GC.GetTotalMemory(true);
            int threads = Process.GetCurrentProcess().Threads.Count;
            using (var idle = Service("idle"))
            {
                long delta = GC.GetTotalMemory(true) - before;
                int after = Process.GetCurrentProcess().Threads.Count;
                Check(delta < 1024 * 1024 && after <= threads, "空闲服务小于 1 MiB，无专用线程");
                Console.WriteLine($"023 idle: managedDelta={delta} bytes; threads={threads}->{after}; timer=System.Threading.Timer; due=60s; period=24h");
            }
        }
        finally { TestTemp.Delete(root, "Pane-018-update-unit-"); }
        Console.WriteLine($"PASS update assertions={count}; server=127.0.0.1; externalRequests=0");
        return count;
    }
}
