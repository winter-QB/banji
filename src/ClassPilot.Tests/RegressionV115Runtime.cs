using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClassPilot.Core.Backup;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.IO;
using ClassPilot.Core.Settings;
using ClassPilot.Core.Updates;

namespace ClassPilot.Tests;

/// <summary>
/// v1.15 运行时修复回归测试（E1：自动更新/备份/JSON 存储/日志/IPC/语音与音量）。
/// 只测纯逻辑与隔离临时目录，不弹窗、不写真实用户数据；临时目录统一放 D 盘（无 D 盘时才回退系统临时目录）。
/// </summary>
public static class RegressionV115Runtime
{
    // =========================================================================
    // 测试辅助
    // =========================================================================

    private static string NewTempDir(string tag)
    {
        var root = Directory.Exists(@"D:\")
            ? @"D:\Program\workshop\.runtime\tmp\v115-tests"
            : Path.Combine(Path.GetTempPath(), "classpilot-v115-tests");
        var dir = Path.Combine(root, tag + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
    }

    private static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private sealed class SyncProgress : IProgress<double>
    {
        private readonly Action<double> _onReport;
        public SyncProgress(Action<double> onReport) => _onReport = onReport;
        public void Report(double value) => _onReport(value);
    }

    /// <summary>极简本地 HTTP 服务（TcpListener 实现，不依赖 HttpListener 的 URL ACL）。</summary>
    private sealed class LocalHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Func<Stream, Task> _handler;

        public int Port { get; }

        public LocalHttpServer(Func<Stream, Task> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { break; }
                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        try
                        {
                            using var stream = client.GetStream();
                            await _handler(stream);
                        }
                        catch { /* 客户端取消/断开属预期 */ }
                    }
                });
            }
        }

        public static async Task ReadRequestHeadersAsync(Stream stream)
        {
            var buffer = new byte[8192];
            var sb = new StringBuilder();
            while (!sb.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var read = await stream.ReadAsync(buffer, 0, buffer.Length);
                if (read <= 0) break;
                sb.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }
        }

        public static async Task WriteHeadAsync(Stream stream, long contentLength)
        {
            var head = $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {contentLength}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
            await stream.FlushAsync();
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
            try { _cts.Dispose(); } catch { }
        }
    }

    private static string RunPowerShell51(string command, int timeoutMs = 60000)
    {
        var ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(ps)) ps = "powershell.exe";
        using var p = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = ps,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };
        p.StartInfo.ArgumentList.Add("-NoProfile");
        p.StartInfo.ArgumentList.Add("-ExecutionPolicy");
        p.StartInfo.ArgumentList.Add("Bypass");
        p.StartInfo.ArgumentList.Add("-Command");
        p.StartInfo.ArgumentList.Add(command);
        p.Start();
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(true); } catch { }
            throw new Exception("PowerShell 5.1 执行超时");
        }
        var text = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
        if (p.ExitCode != 0) throw new Exception($"PowerShell 5.1 退出码 {p.ExitCode}：{text.Trim()}");
        return text;
    }

    private static string PsQuote(string path) => "'" + path.Replace("'", "''") + "'";

    /// <summary>用真实 Windows PowerShell 5.1 的语法解析器检查脚本语法（不执行脚本）。</summary>
    private static void AssertPowerShell51Parses(string scriptPath, string? label = null)
    {
        var command =
            "$t=$null; $e=$null; [System.Management.Automation.Language.Parser]::ParseFile(" + PsQuote(scriptPath) +
            ", [ref]$t, [ref]$e) | Out-Null; if ($e -and $e.Count -gt 0) { $e | ForEach-Object { Write-Output $_.Message }; exit 1 }";
        var output = RunPowerShell51(command);
        Assert.True(string.IsNullOrWhiteSpace(output), (label ?? Path.GetFileName(scriptPath)) + " PowerShell 5.1 语法错误：" + output);
    }

    // =========================================================================
    // I12 + S1：自动更新
    // =========================================================================

    [ClassPilotTest]
    public static void 更新目录与语音临时目录优先落在D盘()
    {
        if (Directory.Exists(@"D:\"))
        {
            Assert.True(AppPaths.UpdateDir.StartsWith(@"D:\ClassPilotData\updates", StringComparison.OrdinalIgnoreCase),
                "更新目录应在 D:\\ClassPilotData\\updates：" + AppPaths.UpdateDir);
            Assert.True(AppPaths.TempDir.StartsWith(@"D:\ClassPilotData\tmp", StringComparison.OrdinalIgnoreCase),
                "语音临时目录应在 D:\\ClassPilotData\\tmp：" + AppPaths.TempDir);
        }
        else
        {
            Assert.True(AppPaths.UpdateDir.StartsWith(AppPaths.Root, StringComparison.OrdinalIgnoreCase),
                "无 D 盘时应回退数据目录：" + AppPaths.UpdateDir);
            Assert.True(AppPaths.TempDir.StartsWith(AppPaths.Root, StringComparison.OrdinalIgnoreCase),
                "无 D 盘时应回退数据目录：" + AppPaths.TempDir);
        }
    }

    [ClassPilotTest]
    public static void 更新包校验_SHA256摘要一致与大小匹配()
    {
        var dir = NewTempDir("update-validate");
        try
        {
            var file = Path.Combine(dir, "ClassPilot-Setup-1.15.0.exe");
            var bytes = new byte[4096];
            for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)(i % 251);
            File.WriteAllBytes(file, bytes);
            var hash = Sha256Hex(bytes);

            // 正确摘要（带 sha256: 前缀、大写也应通过）
            AutoUpdateService.ValidatePackage(file, "sha256:" + hash, bytes.Length, minimumBytes: 1);
            AutoUpdateService.ValidatePackage(file, "SHA256:" + hash.ToLowerInvariant(), bytes.Length, minimumBytes: 1);
            AutoUpdateService.ValidatePackage(file, "sha256:" + hash, bytes.Length); // 有摘要时不强制 ≥10MB，摘要一致即可
            // 没有摘要但 API 提供了大小：至少校验大小 ≥阈值 且与 API size 一致
            AutoUpdateService.ValidatePackage(file, null, bytes.Length, minimumBytes: 1);
            AutoUpdateService.ValidatePackage(file, "", bytes.Length, minimumBytes: 1);

            // 摘要不一致
            var wrong = Sha256Hex(Encoding.UTF8.GetBytes("other"));
            var ex = Assert.Throws<InvalidOperationException>(() =>
                AutoUpdateService.ValidatePackage(file, "sha256:" + wrong, bytes.Length, minimumBytes: 1));
            Assert.True(ex.Message.Contains("SHA256", StringComparison.Ordinal), "摘要不一致应给出 SHA256 中文错误：" + ex.Message);

            // 大小与 API size 不一致
            var sizeEx = Assert.Throws<InvalidOperationException>(() =>
                AutoUpdateService.ValidatePackage(file, "sha256:" + hash, bytes.Length + 1, minimumBytes: 1));
            Assert.True(sizeEx.Message.Contains("大小", StringComparison.Ordinal), "大小不一致应给出中文错误：" + sizeEx.Message);

            // 没有摘要且小于阈值（默认 10MB）
            var smallEx = Assert.Throws<InvalidOperationException>(() =>
                AutoUpdateService.ValidatePackage(file, null, bytes.Length));
            Assert.True(smallEx.Message.Contains("大小异常", StringComparison.Ordinal), "过小应提示大小异常：" + smallEx.Message);

            // 摘要缺失且 API 未给 size：无法确认完整，拒绝
            var noInfo = Assert.Throws<InvalidOperationException>(() =>
                AutoUpdateService.ValidatePackage(file, null, 0, minimumBytes: 1));
            Assert.True(noInfo.Message.Contains("缺少校验信息", StringComparison.Ordinal), "缺摘要且缺 size 应拒绝：" + noInfo.Message);

            // 摘要格式错误
            var badDigest = Assert.Throws<InvalidOperationException>(() =>
                AutoUpdateService.ValidatePackage(file, "sha256:not-a-hash", bytes.Length, minimumBytes: 1));
            Assert.True(badDigest.Message.Contains("摘要", StringComparison.Ordinal), "摘要格式错误应提示：" + badDigest.Message);

            // 文件不存在
            Assert.Throws<InvalidOperationException>(() =>
                AutoUpdateService.ValidatePackage(Path.Combine(dir, "missing.exe"), null, 1, minimumBytes: 1));
        }
        finally { TryDeleteDir(dir); }
    }

    [ClassPilotTest]
    public static void 更新下载_校验通过后落盘并清理part()
    {
        var dir = NewTempDir("update-download-ok");
        try
        {
            var payload = new byte[256 * 1024];
            for (var i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 7 % 256);
            using var server = new LocalHttpServer(async stream =>
            {
                await LocalHttpServer.ReadRequestHeadersAsync(stream);
                await LocalHttpServer.WriteHeadAsync(stream, payload.Length);
                await stream.WriteAsync(payload);
                await stream.FlushAsync();
            });
            var info = new UpdateInfo("v1.15.0", ParseVersion("1.15.0"), "", "ClassPilot-Setup-1.15.0.exe",
                $"http://127.0.0.1:{server.Port}/ClassPilot-Setup-1.15.0.exe", payload.Length, "sha256:" + Sha256Hex(payload));
            using var svc = new AutoUpdateService();
            var lastProgress = -1.0;
            var progress = new SyncProgress(p => lastProgress = p);
            var path = svc.DownloadAsync(info, progress, CancellationToken.None, dir).GetAwaiter().GetResult();
            Assert.Equal(Path.Combine(dir, "ClassPilot-Setup-1.15.0.exe"), path);
            Assert.True(File.Exists(path), "下载完成后应存在正式安装包");
            Assert.True(File.ReadAllBytes(path).AsSpan().SequenceEqual(payload), "落盘内容应与下载内容一致");
            Assert.Equal(1.0, lastProgress, "校验通过后进度应到 100%");
            Assert.Equal(0, Directory.GetFiles(dir, "*.part-*").Length, "成功后不应残留 .part 文件");
        }
        finally { TryDeleteDir(dir); }
    }

    [ClassPilotTest]
    public static void 更新下载_摘要不一致时删除残留且不破坏旧文件()
    {
        var dir = NewTempDir("update-download-bad");
        try
        {
            var target = Path.Combine(dir, "ClassPilot-Setup-1.15.0.exe");
            File.WriteAllBytes(target, new byte[] { 1, 2, 3, 4 }); // 模拟上一次成功下载的旧安装包
            var payload = new byte[128 * 1024];
            Array.Fill(payload, (byte)0x5A);
            using var server = new LocalHttpServer(async stream =>
            {
                await LocalHttpServer.ReadRequestHeadersAsync(stream);
                await LocalHttpServer.WriteHeadAsync(stream, payload.Length);
                await stream.WriteAsync(payload);
                await stream.FlushAsync();
            });
            var wrongHash = Sha256Hex(Encoding.UTF8.GetBytes("tampered"));
            var info = new UpdateInfo("v1.15.0", ParseVersion("1.15.0"), "", "ClassPilot-Setup-1.15.0.exe",
                $"http://127.0.0.1:{server.Port}/ClassPilot-Setup-1.15.0.exe", payload.Length, "sha256:" + wrongHash);
            using var svc = new AutoUpdateService();
            var ex = Assert.Throws<InvalidOperationException>(() =>
                svc.DownloadAsync(info, null, CancellationToken.None, dir).GetAwaiter().GetResult());
            Assert.True(ex.Message.Contains("SHA256", StringComparison.Ordinal), "校验失败应抛出中文 SHA256 错误：" + ex.Message);
            Assert.Equal(0, Directory.GetFiles(dir, "*.part-*").Length, "校验失败后应清理 .part 残留");
            Assert.True(File.Exists(target), "校验失败不应删除已有的旧安装包");
            Assert.True(File.ReadAllBytes(target).AsSpan().SequenceEqual(new byte[] { 1, 2, 3, 4 }), "旧安装包内容不应被破坏");
        }
        finally { TryDeleteDir(dir); }
    }

    [ClassPilotTest]
    public static void 更新下载_取消后清理part残留()
    {
        var dir = NewTempDir("update-download-cancel");
        try
        {
            const int total = 4 * 1024 * 1024;
            using var server = new LocalHttpServer(async stream =>
            {
                await LocalHttpServer.ReadRequestHeadersAsync(stream);
                await LocalHttpServer.WriteHeadAsync(stream, total);
                await stream.WriteAsync(new byte[64 * 1024]);
                await stream.FlushAsync();
                await Task.Delay(3000); // 等客户端取消
            });
            var info = new UpdateInfo("v1.15.0", ParseVersion("1.15.0"), "", "ClassPilot-Setup-1.15.0.exe",
                $"http://127.0.0.1:{server.Port}/ClassPilot-Setup-1.15.0.exe", total, null);
            using var svc = new AutoUpdateService();
            using var cts = new CancellationTokenSource();
            var progress = new SyncProgress(p => { if (p < 1.0) cts.Cancel(); });
            Assert.Throws<OperationCanceledException>(() =>
                svc.DownloadAsync(info, progress, cts.Token, dir).GetAwaiter().GetResult());
            Assert.Equal(0, Directory.GetFiles(dir, "*.part-*").Length, "取消后应清理 .part 残留");
            Assert.False(File.Exists(Path.Combine(dir, "ClassPilot-Setup-1.15.0.exe")), "取消后不应生成正式安装包");
        }
        finally { TryDeleteDir(dir); }
    }

    [ClassPilotTest]
    public static void 更新脚本_含超时与退出码检查且PS51语法正确()
    {
        var script = AutoUpdateService.BuildUpdaterScript();
        Assert.True(script.Contains("WaitForExit(45000)", StringComparison.Ordinal), "脚本应最多等待主进程 45 秒");
        Assert.True(script.Contains("ExitCode", StringComparison.Ordinal), "脚本应检查安装程序退出码");
        Assert.True(script.Contains("Show-Error", StringComparison.Ordinal), "安装失败应弹窗提示");
        Assert.True(script.Contains("apply-update.log", StringComparison.Ordinal), "脚本应写更新日志");
        Assert.True(script.Contains("exit 2", StringComparison.Ordinal) && script.Contains("exit 4", StringComparison.Ordinal),
            "等待超时与安装失败都应返回非 0 退出码");
        Assert.True(script.Contains("$InstallDir", StringComparison.Ordinal) && script.Contains("/S", StringComparison.Ordinal),
            "应保留静默安装与安装目录参数");

        var dir = NewTempDir("update-script");
        try
        {
            var path = Path.Combine(dir, "apply-update.ps1");
            File.WriteAllText(path, script, new UTF8Encoding(true)); // 与 LaunchUpdater 一致：带 BOM
            AssertPowerShell51Parses(path, "apply-update.ps1");
        }
        finally { TryDeleteDir(dir); }
    }

    [ClassPilotTest]
    public static void 更新提醒_明天提醒当天不弹次日恢复()
    {
        var info = new UpdateInfo("v1.15.0", ParseVersion("1.15.0"), "", "ClassPilot-Setup-1.15.0.exe", "https://example/x.exe", 1);
        var today = new DateOnly(2026, 12, 26);
        var settings = new AppSettings { UpdateSnoozeUntil = today.AddDays(1) };
        Assert.False(AutoUpdateService.ShouldPrompt(info, settings, today), "选择“明天提醒”后当天不应再弹");
        Assert.True(AutoUpdateService.ShouldPrompt(info, settings, today.AddDays(1)), "次日应重新提示");
        Assert.True(AutoUpdateService.ShouldPrompt(info, settings, today.AddDays(2)), "之后仍应提示");

        // 跳过 1.15.0 不影响更高的 1.15.1；过期的 snooze 不再生效
        settings.UpdateSkippedVersion = "1.15.0";
        Assert.False(AutoUpdateService.ShouldPrompt(info, settings, today.AddDays(1)));
        var newer = info with { Version = ParseVersion("1.15.1"), Tag = "v1.15.1" };
        Assert.True(AutoUpdateService.ShouldPrompt(newer, settings, today.AddDays(1)), "跳过低版本不应屏蔽更高版本");
        settings.UpdateSkippedVersion = "";
        settings.UpdateSnoozeUntil = today.AddDays(-1);
        Assert.True(AutoUpdateService.ShouldPrompt(info, settings, today), "过期的提醒日期不应再阻止弹窗");
    }

    // =========================================================================
    // S2：完整备份恢复脚本
    // =========================================================================

    [ClassPilotTest]
    public static void 完整备份恢复脚本_带UTF8BOM且PS51语法正确()
    {
        var bytes = FullBackupService.BuildRestoreScriptBytes();
        Assert.True(bytes.Length > 3, "恢复脚本不应为空");
        Assert.True(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
            "恢复脚本必须以 UTF-8 BOM (EF BB BF) 开头，Windows PowerShell 5.1 才不会中文乱码");
        var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.True(text.Contains("ClassPilot 完整恢复", StringComparison.Ordinal), "BOM 后应为 UTF-8 中文脚本正文");

        // 精准结束目标安装目录下的 ClassPilot.exe：按可执行文件路径过滤，并有旧进程兜底
        Assert.True(text.Contains("Get-TargetProcesses", StringComparison.Ordinal), "应通过 Get-TargetProcesses 过滤目标进程");
        Assert.True(text.Contains("$proc.Path", StringComparison.Ordinal) && text.Contains("MainModule.FileName", StringComparison.Ordinal)
            && text.Contains("ExecutablePath", StringComparison.Ordinal),
            "进程过滤应优先用 Path，并为旧进程/权限受限场景保留 MainModule、WMI 兜底");
        Assert.True(text.Contains("$targetExeFull", StringComparison.Ordinal) && text.Contains("StartsWith($prefix", StringComparison.Ordinal),
            "只应结束目标安装目录下的 ClassPilot.exe");
        Assert.False(text.Contains("Get-Process ClassPilot -ErrorAction SilentlyContinue | ForEach-Object", StringComparison.Ordinal),
            "不应再按进程名无条件结束所有 ClassPilot");

        // 预校验 + 旧目录备份 + 失败回滚
        Assert.True(text.Contains("ConvertFrom-Json", StringComparison.Ordinal), "恢复前应校验数据文件可按 JSON 解析");
        Assert.True(text.Contains("旧数据", StringComparison.Ordinal) && text.Contains("旧程序", StringComparison.Ordinal),
            "应保留旧数据/旧程序目录改名备份");
        Assert.True(text.Contains("Restore-OldDirectories", StringComparison.Ordinal) && text.Contains("回滚", StringComparison.Ordinal),
            "失败时应回滚已改动目录并给出提示");
        Assert.True(text.Contains("ConvertFrom-Json", StringComparison.Ordinal) && text.Contains("空文件", StringComparison.Ordinal),
            "应校验关键数据文件非空");

        // 真实 Windows PowerShell 5.1 语法解析（只解析、不执行）
        var dir = NewTempDir("fullbackup-script");
        try
        {
            var path = Path.Combine(dir, "restore.ps1");
            File.WriteAllBytes(path, bytes);
            AssertPowerShell51Parses(path, "restore.ps1");
        }
        finally { TryDeleteDir(dir); }
    }

    [ClassPilotTest]
    public static void 完整备份恢复说明_文案准确()
    {
        var method = typeof(FullBackupService).GetMethod("BuildRestoreReadme",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method, "找不到 FullBackupService.BuildRestoreReadme");
        var readme = (string)method!.Invoke(null, null)!;
        Assert.True(readme.Contains("目标安装目录", StringComparison.Ordinal), "恢复说明应写明只会结束目标安装目录里的进程");
        Assert.True(readme.Contains("不会结束其他位置", StringComparison.Ordinal), "恢复说明应说明不会影响其他位置的 ClassPilot");
        Assert.True(readme.Contains("回滚", StringComparison.Ordinal), "恢复说明应说明失败会回滚");
        Assert.True(readme.Contains("改名备份", StringComparison.Ordinal), "恢复说明应说明旧目录会改名备份而不是删除");
    }

    // =========================================================================
    // S4：BackupService 导出/读取
    // =========================================================================

    [ClassPilotTest]
    public static void 备份导出_失败时保留旧备份且不残留临时文件()
    {
        var dir = NewTempDir("backup-atomic-fail");
        try
        {
            var dataDir = Path.Combine(dir, "data");
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(Path.Combine(dataDir, "settings.json"), "{\"version\":3}");
            var target = Path.Combine(dir, "旧备份.classpilot");
            var oldBytes = Encoding.UTF8.GetBytes("OLD-BACKUP-CONTENT");
            File.WriteAllBytes(target, oldBytes);
            var svc = new BackupService(dataDir, () => new DateTime(2026, 12, 26, 12, 0, 0));
            using (var hold = new FileStream(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Throws<InvalidOperationException>(() => svc.ExportTo(target));
            }
            Assert.True(svc.LastError is not null && svc.LastError.StartsWith("备份失败", StringComparison.Ordinal),
                "失败应给出中文 LastError：" + svc.LastError);
            Assert.True(File.ReadAllBytes(target).AsSpan().SequenceEqual(oldBytes), "导出失败时旧备份必须保持原样（不能被预先删除）");
            Assert.Equal(0, Directory.GetFiles(dir, "*.tmp-*").Length, "导出失败后不应残留 .tmp 临时文件");
        }
        finally { TryDeleteDir(dir); }
    }

    [ClassPilotTest]
    public static void 备份导出_成功后覆盖旧文件且manifest含版本()
    {
        var dir = NewTempDir("backup-atomic-ok");
        try
        {
            var dataDir = Path.Combine(dir, "data");
            Directory.CreateDirectory(dataDir);
            var settingsJson = "{\"version\":3,\"activeRosterId\":\"r1\"}";
            File.WriteAllText(Path.Combine(dataDir, "settings.json"), settingsJson);
            var target = Path.Combine(dir, "备份.classpilot");
            File.WriteAllBytes(target, Encoding.UTF8.GetBytes("OLD"));
            var svc = new BackupService(dataDir, () => new DateTime(2026, 12, 26, 12, 34, 56));

            var size = svc.ExportTo(target);
            Assert.True(size > 0, "导出应返回文件大小");
            Assert.Null(svc.LastWarning);
            Assert.Equal(0, Directory.GetFiles(dir, "*.tmp-*").Length, "导出成功后不应残留 .tmp 文件");

            using (var zip = ZipFile.OpenRead(target))
            {
                var manifest = zip.GetEntry("manifest.json");
                Assert.NotNull(manifest, "新备份应包含 manifest.json");
                using var reader = new StreamReader(manifest!.Open());
                using var doc = JsonDocument.Parse(reader.ReadToEnd());
                Assert.True(doc.RootElement.TryGetProperty("manifestVersion", out var ver), "manifest 应写入 manifestVersion");
                Assert.Equal(BackupService.CurrentManifestVersion, ver.GetInt32());
            }

            var info = svc.Inspect(target);
            Assert.True(info.Files.Contains("settings.json"));
            Assert.Null(svc.LastWarning, "当前版本清单不应有警告");

            // 恢复回写的 settings.json 应与导出时一致
            File.WriteAllText(Path.Combine(dataDir, "settings.json"), "{\"version\":3,\"activeRosterId\":\"changed\"}");
            svc.RestoreFrom(target);
            Assert.Equal(settingsJson, File.ReadAllText(Path.Combine(dataDir, "settings.json")));
        }
        finally { TryDeleteDir(dir); }
    }

    [ClassPilotTest]
    public static void 备份Inspect_过滤目录项并提示未知清单版本()
    {
        var dir = NewTempDir("backup-inspect");
        try
        {
            var dataDir = Path.Combine(dir, "data");
            Directory.CreateDirectory(dataDir);
            var svc = new BackupService(dataDir, () => new DateTime(2026, 12, 26, 12, 0, 0));

            // 1) 更高 manifestVersion 的备份：仍可读取/恢复，但 LastWarning 提示版本
            var newer = Path.Combine(dir, "更新版本备份.classpilot");
            using (var zip = ZipFile.Open(newer, ZipArchiveMode.Create))
            {
                var m = zip.CreateEntry("manifest.json");
                using (var w = new StreamWriter(m.Open(), new UTF8Encoding(false)))
                    w.Write("{\"manifestVersion\":99,\"createdAt\":\"2026-12-26T12:00:00\",\"appVersion\":\"9.9.9\",\"rosterCount\":0,\"studentCount\":0,\"hasTimetable\":false,\"hasSettings\":true,\"files\":[\"settings.json\"]}");
                var s = zip.CreateEntry("settings.json");
                using (var w = new StreamWriter(s.Open(), new UTF8Encoding(false)))
                    w.Write("{\"version\":3,\"source\":\"newer\"}");
                zip.CreateEntry("空目录/");
                var extra = zip.CreateEntry("sub/readme.txt");
                using (var w = new StreamWriter(extra.Open(), new UTF8Encoding(false))) w.Write("x");
            }
            var info = svc.Inspect(newer);
            Assert.Equal("9.9.9", info.AppVersion);
            Assert.False(info.Files.Any(f => f.EndsWith("/", StringComparison.Ordinal)), "Files 不应包含目录项：" + string.Join(",", info.Files));
            Assert.True(svc.LastWarning is not null && svc.LastWarning.Contains("99", StringComparison.Ordinal),
                "未知清单版本应给出提示：" + svc.LastWarning);
            svc.RestoreFrom(newer);
            Assert.Equal("{\"version\":3,\"source\":\"newer\"}", File.ReadAllText(Path.Combine(dataDir, "settings.json")));
            Assert.True(svc.LastWarning is not null && svc.LastWarning.Contains("99", StringComparison.Ordinal),
                "RestoreFrom 遇到未知清单版本也应提示但仍尝试恢复：" + svc.LastWarning);

            // 2) 无 manifest 的旧包：过滤目录项、不提示版本
            var oldZip = Path.Combine(dir, "无清单旧包.classpilot");
            using (var zip = ZipFile.Open(oldZip, ZipArchiveMode.Create))
            {
                zip.CreateEntry("logs/");
                var t = zip.CreateEntry("timetable.json");
                using (var w = new StreamWriter(t.Open(), new UTF8Encoding(false))) w.Write("{\"periods\":[]}");
            }
            var oldInfo = svc.Inspect(oldZip);
            Assert.False(oldInfo.Files.Any(f => f.EndsWith("/", StringComparison.Ordinal)), "旧包 Files 也应过滤目录项：" + string.Join(",", oldInfo.Files));
            Assert.True(oldInfo.Files.Contains("timetable.json"));
            Assert.Null(svc.LastWarning, "无 manifest 的旧包不应提示版本问题");
            Assert.Equal("未知", oldInfo.AppVersion);

            // 3) 旧格式 manifest（没有 manifestVersion 字段）：兼容读取且不提示
            var legacyManifest = Path.Combine(dir, "旧格式清单.classpilot");
            using (var zip = ZipFile.Open(legacyManifest, ZipArchiveMode.Create))
            {
                var m = zip.CreateEntry("manifest.json");
                using (var w = new StreamWriter(m.Open(), new UTF8Encoding(false)))
                    w.Write("{\"createdAt\":\"2026-11-06T12:34:56\",\"appVersion\":\"1.14.1\",\"files\":[\"settings.json\"]}");
            }
            var legacyInfo = svc.Inspect(legacyManifest);
            Assert.Equal("1.14.1", legacyInfo.AppVersion);
            Assert.Null(svc.LastWarning, "没有 manifestVersion 的旧清单按旧格式兼容，不应提示");
        }
        finally { TryDeleteDir(dir); }
    }

    // =========================================================================
    // S5：SafeJsonStore
    // =========================================================================

    [ClassPilotTest]
    public static void JSON存储_占用时不隔离原文件且可回退bak()
    {
        var dir = NewTempDir("json-lock-bak");
        try
        {
            var path = Path.Combine(dir, "settings.json");
            Assert.True(SafeJsonStore.TrySave(path, new AppSettings { UiScale = 1.25 }));
            Assert.True(SafeJsonStore.TrySave(path, new AppSettings { UiScale = 1.5 }));
            Assert.True(File.Exists(path + ".bak"), "第二次保存后应生成 .bak");

            using (var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var loaded = SafeJsonStore.Load(path, () => new AppSettings { UiScale = 9.0 });
                Assert.Equal(1.25, loaded.UiScale, "原文件被占用时应回退读取 .bak（上一次保存的内容）");
                Assert.True(File.Exists(path), "IO 占用不得把正常文件改名隔离");
                Assert.Equal(0, Directory.GetFiles(dir, "*.corrupt-*").Length, "IO 占用不得产生 .corrupt 文件");
            }
            Assert.True(File.Exists(path + ".bak"), "只读回退不应消耗 .bak");
        }
        finally { TryDeleteDir(dir); }
    }

    [ClassPilotTest]
    public static void JSON存储_占用且无bak时只回退默认值不隔离原文件()
    {
        var dir = NewTempDir("json-lock-nobak");
        try
        {
            var path = Path.Combine(dir, "rosters.json");
            Assert.True(SafeJsonStore.TrySave(path, new List<int> { 1, 2, 3 }));
            Assert.False(File.Exists(path + ".bak"), "首次保存不应有 .bak");
            using (var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var loaded = SafeJsonStore.Load(path, () => new List<int> { 42 });
                Assert.Equal(1, loaded.Count);
                Assert.Equal(42, loaded[0], "无 .bak 时返回默认值");
                Assert.True(File.Exists(path), "IO 占用时原文件必须保留");
                Assert.Equal(0, Directory.GetFiles(dir, "*.corrupt-*").Length);
            }
            Assert.Equal(3, SafeJsonStore.Load(path, () => new List<int>()).Count, "占用解除后原文件仍可正常读取");
        }
        finally { TryDeleteDir(dir); }
    }

    [ClassPilotTest]
    public static void JSON存储_损坏且bak可用时回退bak并恢复正式文件()
    {
        var dir = NewTempDir("json-corrupt-bak");
        try
        {
            var path = Path.Combine(dir, "settings.json");
            SafeJsonStore.Save(path, new AppSettings { UiScale = 1.25 });
            SafeJsonStore.Save(path, new AppSettings { UiScale = 1.5 });
            File.WriteAllText(path, "{ \"uiScale\": "); // 模拟写入中途损坏

            var loaded = SafeJsonStore.Load(path, () => new AppSettings { UiScale = 7.0 });
            Assert.Equal(1.25, loaded.UiScale, "损坏时应回退 .bak 的内容");
            Assert.True(File.Exists(path), "应从 .bak 恢复正式文件");
            var corrupt = Directory.GetFiles(dir, Path.GetFileName(path) + ".corrupt-*");
            Assert.Equal(1, corrupt.Length, "损坏原件应改名隔离保留");
            Assert.Equal("{ \"uiScale\": ", File.ReadAllText(corrupt[0]), "隔离文件应保留损坏原内容");

            // 正式文件已恢复为可读 JSON：再次 Load 直接成功，不再触发隔离
            var again = SafeJsonStore.Load(path, () => new AppSettings { UiScale = 7.0 });
            Assert.Equal(1.25, again.UiScale);
            Assert.Equal(1, Directory.GetFiles(dir, Path.GetFileName(path) + ".corrupt-*").Length);
            Assert.True(File.Exists(path + ".bak"), ".bak 保留作后续备份");
        }
        finally { TryDeleteDir(dir); }
    }

    [ClassPilotTest]
    public static void JSON存储_损坏且无bak时隔离并返回默认值()
    {
        var dir = NewTempDir("json-corrupt-nobak");
        try
        {
            var path = Path.Combine(dir, "timetable.json");
            File.WriteAllText(path, "{ 这不是 json");
            var loaded = SafeJsonStore.Load(path, () => new AppSettings { UiScale = 2.0 });
            Assert.Equal(2.0, loaded.UiScale);
            Assert.False(File.Exists(path), "无 .bak 可用时损坏文件应被隔离");
            Assert.Equal(1, Directory.GetFiles(dir, Path.GetFileName(path) + ".corrupt-*").Length);

            // 空文件同样按损坏处理
            File.WriteAllText(path, "   ");
            var loaded2 = SafeJsonStore.Load(path, () => new AppSettings { UiScale = 3.0 });
            Assert.Equal(3.0, loaded2.UiScale);
            Assert.False(File.Exists(path), "空内容也应隔离");
        }
        finally { TryDeleteDir(dir); }
    }

    [ClassPilotTest]
    public static void JSON存储_TrySave失败保留原文件并清理tmp()
    {
        var dir = NewTempDir("json-trysave");
        try
        {
            var path = Path.Combine(dir, "settings.json");
            Assert.True(SafeJsonStore.TrySave(path, new AppSettings { UiScale = 1.25 }), "正常保存应返回 true");
            var before = File.ReadAllBytes(path);

            using (var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.False(SafeJsonStore.TrySave(path, new AppSettings { UiScale = 3.0 }), "目标被占用时 TrySave 应返回 false");
            }
            Assert.True(File.ReadAllBytes(path).AsSpan().SequenceEqual(before), "保存失败时原文件必须保持不变");
            Assert.False(File.Exists(path + ".tmp"), "保存失败后不应残留 .tmp");

            // 成功保存后：返回值 true、更新生效、旧内容进入 .bak、无 .tmp 残留
            Assert.True(SafeJsonStore.TrySave(path, new AppSettings { UiScale = 1.75 }));
            Assert.Equal(1.75, SafeJsonStore.Load(path, () => new AppSettings()).UiScale);
            Assert.Equal(1.25, SafeJsonStore.Load(path + ".bak", () => new AppSettings()).UiScale, ".bak 应保留上一次成功保存的内容");
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally { TryDeleteDir(dir); }
    }

    [ClassPilotTest]
    public static void JSON存储_清理陈旧tmp且保留新tmp与正式文件()
    {
        var dir = NewTempDir("json-tmp-clean");
        try
        {
            var oldTmp = Path.Combine(dir, "old.json.tmp");
            var newTmp = Path.Combine(dir, "new.json.restore-abc.tmp");
            var keep = Path.Combine(dir, "keep.json");
            var bak = Path.Combine(dir, "keep.json.bak");
            File.WriteAllText(oldTmp, "old");
            File.WriteAllText(newTmp, "new");
            File.WriteAllText(keep, "{}");
            File.WriteAllText(bak, "{}");
            File.SetLastWriteTimeUtc(oldTmp, DateTime.UtcNow.AddHours(-3));
            File.SetLastWriteTimeUtc(newTmp, DateTime.UtcNow);

            var deleted = SafeJsonStore.CleanupStaleTempFiles(dir);
            Assert.Equal(1, deleted, "只应删除超过 1 小时的陈旧 .tmp");
            Assert.False(File.Exists(oldTmp), "陈旧 .tmp 应被清理");
            Assert.True(File.Exists(newTmp), "新的 .tmp（可能正在写入）不应被清理");
            Assert.True(File.Exists(keep) && File.Exists(bak), "正式文件与 .bak 不应被清理");

            // 自定义阈值：1 小时内的新 tmp 在阈值 5 分钟时才被清理
            File.SetLastWriteTimeUtc(newTmp, DateTime.UtcNow.AddMinutes(-10));
            Assert.Equal(0, SafeJsonStore.CleanupStaleTempFiles(dir, TimeSpan.FromHours(5)));
            Assert.Equal(1, SafeJsonStore.CleanupStaleTempFiles(dir, TimeSpan.FromMinutes(5)));
            Assert.False(File.Exists(newTmp));
        }
        finally { TryDeleteDir(dir); }
    }

    // =========================================================================
    // S7：SystemSpeech 一次性回调
    // =========================================================================

    [ClassPilotTest]
    public static void 语音_结束回调在所有路径恰好触发一次()
    {
        var onceMethod = typeof(SystemSpeech).GetMethod("Once",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(onceMethod, "找不到 SystemSpeech.Once");

        var count = 0;
        var done = (Action)onceMethod!.Invoke(null, new object?[] { (Action)(() => count++) })!;
        done(); done(); done();
        Assert.Equal(1, count, "Once 包装后重复调用只能触发一次回调");

        // 回调自身抛异常：只记日志，不向外冒泡，也不允许再次触发
        var throwingCount = 0;
        var throwing = (Action)onceMethod.Invoke(null, new object?[] { (Action)(() => { throwingCount++; throw new InvalidOperationException("boom"); }) })!;
        throwing();
        throwing();
        Assert.Equal(1, throwingCount);

        // 早退分支：空文本 / Piper 可执行文件或模型不存在，都恰好回调一次并返回 false
        var early = 0;
        Assert.False(SystemSpeech.SpeakAsync("   ", () => early++));
        Assert.Equal(1, early);
        early = 0;
        Assert.False(SystemSpeech.SpeakPiperAsync("你好", @"D:\不存在的目录\piper.exe", @"D:\不存在的目录\model.onnx", () => early++));
        Assert.Equal(1, early);

        // 回调抛异常时早退路径不应崩溃
        Assert.False(SystemSpeech.SpeakAsync("", () => throw new InvalidOperationException("boom")));
    }

    [ClassPilotTest]
    public static void 语音_超时后等待输出流有上限不会无限阻塞()
    {
        var method = typeof(SystemSpeech).GetMethod("WaitForOutputStreamsBounded",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method, "找不到 SystemSpeech.WaitForOutputStreamsBounded");

        // 永不完成的输出流（模拟子进程 Kill 后仍持有管道）：应在约 150ms 后返回，不会卡住 finally 的 done() 恢复音量
        var never1 = new TaskCompletionSource<string>().Task;
        var never2 = new TaskCompletionSource<string>().Task;
        var sw = Stopwatch.StartNew();
        method!.Invoke(null, new object[] { never1, never2, 150 });
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds >= 100, "应等待给定时限：" + sw.ElapsedMilliseconds + "ms");
        Assert.True(sw.ElapsedMilliseconds < 1500,
            "流任务永不完成时也必须在时限附近返回（不能无限阻塞 done()）：" + sw.ElapsedMilliseconds + "ms");

        // 输出流先完成：立即返回
        var sw2 = Stopwatch.StartNew();
        method.Invoke(null, new object[] { Task.FromResult("err"), Task.FromResult("out"), 5000 });
        sw2.Stop();
        Assert.True(sw2.ElapsedMilliseconds < 1000, "输出流已完成时应立即返回：" + sw2.ElapsedMilliseconds + "ms");

        // 流任务异常也不应向外抛出
        var faulted = Task.FromException<string>(new IOException("pipe closed"));
        method.Invoke(null, new object[] { faulted, never2, 50 });
    }

    // =========================================================================
    // S8：SystemVolume COM 接口
    // =========================================================================

    [ClassPilotTest]
    public static void 系统音量_COM接口全部PreserveSig且HRESULT失败会抛出()
    {
        var flags = System.Reflection.BindingFlags.NonPublic;
        var enumType = typeof(SystemVolume).GetNestedType("IMMDeviceEnumerator", flags);
        var deviceType = typeof(SystemVolume).GetNestedType("IMMDevice", flags);
        var volumeType = typeof(SystemVolume).GetNestedType("IAudioEndpointVolume", flags);
        Assert.NotNull(enumType, "找不到 IMMDeviceEnumerator");
        Assert.NotNull(deviceType, "找不到 IMMDevice");
        Assert.NotNull(volumeType, "找不到 IAudioEndpointVolume");
        foreach (var type in new[] { enumType!, deviceType!, volumeType! })
        {
            var methods = type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly);
            Assert.True(methods.Length > 0, type.Name + " 应有 COM 方法");
            foreach (var m in methods)
            {
                Assert.True(m.ReturnType == typeof(int), type.Name + "." + m.Name + " 带 [PreserveSig] 后应返回 int HRESULT");
                Assert.NotNull(m.GetCustomAttributes(typeof(PreserveSigAttribute), false).FirstOrDefault(),
                    type.Name + "." + m.Name + " 必须标注 [PreserveSig]");
            }
        }

        var checkHr = typeof(SystemVolume).GetMethod("CheckHr", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(checkHr, "找不到 SystemVolume.CheckHr");
        checkHr!.Invoke(null, new object[] { 0, "测试" }); // S_OK 不抛
        try
        {
            checkHr.Invoke(null, new object[] { unchecked((int)0x80004005), "设置音量" });
            Assert.True(false, "HRESULT 失败应抛出异常");
        }
        catch (System.Reflection.TargetInvocationException ex)
        {
            var com = ex.InnerException as System.Runtime.InteropServices.COMException;
            Assert.NotNull(com, "应抛出 COMException，实际：" + ex.InnerException?.GetType().Name);
            Assert.True(com!.Message.Contains("0x80004005", StringComparison.OrdinalIgnoreCase) && com.Message.Contains("设置音量", StringComparison.Ordinal),
                "错误信息应包含操作名与 HRESULT：" + com.Message);
        }
    }

    // =========================================================================
    // S16：第二实例 IPC 转发
    // =========================================================================

    [ClassPilotTest]
    public static void IPC转发_管道就绪时命令原样到达()
    {
        var original = IpcServer.PipeName;
        IpcServer.PipeName = "ClassPilot.Ipc.test-" + Guid.NewGuid().ToString("N");
        IpcServer? server = null;
        try
        {
            string[]? received = null;
            using var got = new ManualResetEventSlim(false);
            server = new IpcServer(args => { received = args; got.Set(); });
            server.Start();
            var ok = IpcServer.TrySendCommand(new[] { "--cmd", "quip", "你好 世界" }, 3000);
            Assert.True(ok, "管道已就绪时应转发成功");
            Assert.True(got.Wait(3000), "服务端应收到命令");
            Assert.True(received is not null && received.Length == 3 && received[0] == "--cmd" && received[1] == "quip" && received[2] == "你好 世界",
                "转发的参数应原样到达（含中文与空格）：" + string.Join('|', received ?? Array.Empty<string>()));
        }
        finally
        {
            server?.Dispose();
            IpcServer.PipeName = original;
        }
    }

    [ClassPilotTest]
    public static void IPC转发_主实例延迟启动时重试成功()
    {
        var original = IpcServer.PipeName;
        IpcServer.PipeName = "ClassPilot.Ipc.test-" + Guid.NewGuid().ToString("N");
        IpcServer? server = null;
        try
        {
            using var got = new ManualResetEventSlim(false);
            // 模拟主实例启动慢：600ms 后命名管道才创建
            var starter = Task.Run(async () =>
            {
                await Task.Delay(600);
                server = new IpcServer(_ => got.Set());
                server.Start();
            });
            var sw = Stopwatch.StartNew();
            var ok = IpcServer.TrySendCommand(new[] { "--cmd", "show" }, 5000);
            sw.Stop();
            starter.Wait(3000);
            Assert.True(ok, "主实例延迟启动时应在总超时内重试连接成功");
            Assert.True(sw.ElapsedMilliseconds >= 400, "应实际经历重试等待（不能只等 200ms 就放弃）：" + sw.ElapsedMilliseconds + "ms");
            Assert.True(got.Wait(3000), "重试成功后服务端应收到命令");
        }
        finally
        {
            server?.Dispose();
            IpcServer.PipeName = original;
        }
    }

    [ClassPilotTest]
    public static void IPC转发_管道不可用时按总超时返回失败()
    {
        var original = IpcServer.PipeName;
        IpcServer.PipeName = "ClassPilot.Ipc.test-" + Guid.NewGuid().ToString("N");
        try
        {
            var sw = Stopwatch.StartNew();
            var ok = IpcServer.TrySendCommand(new[] { "--cmd", "show" }, 450);
            sw.Stop();
            Assert.False(ok, "没有服务时转发应返回 false（不能静默成功）");
            Assert.True(sw.ElapsedMilliseconds >= 350, "应等待到总超时附近再失败：" + sw.ElapsedMilliseconds + "ms");
            Assert.True(sw.ElapsedMilliseconds < 3000, "总超时不应被无限拉长：" + sw.ElapsedMilliseconds + "ms");
        }
        finally
        {
            IpcServer.PipeName = original;
        }
    }

    // =========================================================================
    // S17：Log 滚动与清理
    // =========================================================================

    [ClassPilotTest]
    public static void 日志_超过20MB后滚动到编号文件()
    {
        var dir = NewTempDir("log-rotate");
        try
        {
            var now = new DateTime(2026, 12, 26, 15, 0, 0);
            var active = Path.Combine(dir, "app-20261226.log");
            using (var fs = new FileStream(active, FileMode.Create)) fs.SetLength(Log.MaxFileBytes); // 20MB
            Assert.Equal(Path.Combine(dir, "app-20261226.1.log"), Log.ResolveLogFile(dir, now),
                "当天主日志达到 20MB 后应滚动到 app-yyyyMMdd.1.log");

            using (var fs = new FileStream(Path.Combine(dir, "app-20261226.1.log"), FileMode.Create)) fs.SetLength(Log.MaxFileBytes);
            var next2 = Log.ResolveLogFile(dir, now);
            Assert.Equal(Path.Combine(dir, "app-20261226.2.log"), next2, ".1 也满后应滚动到 .2");

            using (var fs = new FileStream(next2, FileMode.Create)) fs.WriteByte(1);
            Assert.Equal(next2, Log.ResolveLogFile(dir, now), "未满的 .2 应继续复用，而不是每次新建编号");
            Assert.Equal(Path.Combine(dir, "app-20261227.log"), Log.ResolveLogFile(dir, now.AddDays(1)),
                "新的一天应从当天主日志重新开始");
            Assert.Equal(active, Log.ResolveLogFile(dir, now, 0), "maxBytes<=0 表示关闭滚动");
        }
        finally { TryDeleteDir(dir); }
    }

    [ClassPilotTest]
    public static void 日志_只清理超期app日志不碰其他文件()
    {
        var dir = NewTempDir("log-cleanup");
        try
        {
            var now = new DateTime(2026, 12, 26, 15, 0, 0);
            string Touch(string name, double daysOld)
            {
                var p = Path.Combine(dir, name);
                File.WriteAllText(p, "x");
                File.SetLastWriteTime(p, now.AddDays(-daysOld));
                return p;
            }
            var old1 = Touch("app-20261201.log", 25);
            var old2 = Touch("app-20261202.1.log", 24);
            var oldRotated = Touch("app-20261210.3.log", 15);
            var keepBoundary = Touch("app-20261213.log", 13);
            var keepToday = Touch("app-20261226.log", 0);
            var otherLog = Touch("other-20261201.log", 30);
            var remoteLog = Touch("remote.log", 30);
            var appNonMatch = Touch("app-20261201.log.bak", 30);
            var appBadN = Touch("app-20261201.abc.log", 30);
            var oldDir = Path.Combine(dir, "app-20250101.log");
            Directory.CreateDirectory(oldDir);

            var deleted = Log.CleanupOldLogs(dir, now, Log.RetentionDays);
            Assert.Equal(3, deleted, "只应删除 3 个超过 14 天的 app-yyyyMMdd[.N].log");
            Assert.False(File.Exists(old1) || File.Exists(old2) || File.Exists(oldRotated), "超期的按天日志与滚动日志都应清理");
            Assert.True(File.Exists(keepBoundary) && File.Exists(keepToday), "保留期内的日志不应清理");
            Assert.True(File.Exists(otherLog) && File.Exists(remoteLog), "不得删除其他命名日志");
            Assert.True(File.Exists(appNonMatch) && File.Exists(appBadN), "不匹配 app-yyyyMMdd[.N].log 的文件不得删除");
            Assert.True(Directory.Exists(oldDir), "同名目录不应被当作日志删除");

            Assert.Equal(0, Log.CleanupOldLogs(Path.Combine(dir, "not-exist"), now), "目录不存在时返回 0");
        }
        finally { TryDeleteDir(dir); }
    }

    private static SemVer ParseVersion(string text)
    {
        Assert.True(SemVer.TryParse(text, out var value), "版本号应可解析：" + text);
        return value;
    }
}
