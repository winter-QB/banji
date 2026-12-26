using System.IO.Compression;
using System.Text;
using ClassPilot.Core.Infrastructure;

namespace ClassPilot.Core.Backup;

/// <summary>
/// v1.7.1：完整迁移备份（不是只备份数据）——把当前安装的程序（含字体）与
/// %APPDATA%\ClassPilot 数据、配置一起打成一个 zip，并附带「一键恢复」脚本。
/// 换电脑时解压 zip、双击「一键恢复ClassPilot.bat」，即可免配置直接使用。
/// </summary>
public sealed class FullBackupService
{
    public const string Extension = ".zip";

    private const string RestoreScriptFileName = "restore.ps1";
    private const string RestoreBatFileName = "一键恢复ClassPilot.bat";
    private const string RestoreReadmeFileName = "恢复说明.txt";

    public static string CurrentVersion()
    {
        try
        {
            var v = typeof(FullBackupService).Assembly.GetName().Version;
            return v is null ? "1.7.1" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
        catch
        {
            return "1.7.1";
        }
    }

    public static string SuggestFileName() =>
        $"ClassPilot完整备份-v{CurrentVersion()}-{DateTime.Now:yyyyMMdd-HHmm}{Extension}";

    /// <summary>
    /// 导出完整备份。包含：程序目录（ClassPilot.exe、卸载程序、字体、运行库）+ 数据目录 +
    /// 一键恢复脚本；默认排除 AI 模型（约 1.5GB）与日志，可分别通过参数包含。
    /// v1.15：先写同目录临时 zip，全部成功后再覆盖目标，避免导出失败把旧备份删掉。
    /// </summary>
    public long Export(string zipPath, bool includeAiModels, bool includeLogs, IProgress<double>? progress = null)
    {
        if (string.IsNullOrWhiteSpace(zipPath)) throw new ArgumentException("备份路径不能为空", nameof(zipPath));

        var programDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        var dataDir = AppPaths.Root;
        if (!Directory.Exists(programDir)) throw new DirectoryNotFoundException($"找不到程序目录：{programDir}");
        if (!Directory.Exists(dataDir)) throw new DirectoryNotFoundException($"找不到数据目录：{dataDir}");

        var zipFull = Path.GetFullPath(zipPath);
        var files = new List<(string Source, string Entry, long Length)>();
        Collect(programDir, "Program", files, zipFull, includeModels: true, includeLogs: true);
        Collect(dataDir, "Data", files, zipFull, includeModels: includeAiModels, includeLogs: includeLogs);

        // 脚本含中文，必须带 UTF-8 BOM，Windows PowerShell 5.1 才不会乱码；bat/readme 保持无 BOM。
        var scriptBytes = BuildRestoreScriptBytes();
        var batBytes = Encoding.UTF8.GetBytes(BuildRestoreBat());
        var readmeBytes = Encoding.UTF8.GetBytes(BuildRestoreReadme());
        var total = files.Sum(f => f.Length) + scriptBytes.Length + batBytes.Length + readmeBytes.Length;

        var parent = Path.GetDirectoryName(zipFull);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        var tmpZip = zipFull + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var archive = ZipFile.Open(tmpZip, ZipArchiveMode.Create))
            {
                long done = 0;
                var lastReport = DateTime.MinValue;
                progress?.Report(0);
                var buffer = new byte[1024 * 1024];
                foreach (var (source, entry, length) in files)
                {
                    var e = archive.CreateEntry(entry, CompressionLevel.Optimal);
                    using (var output = e.Open())
                    using (var input = File.OpenRead(source))
                    {
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            output.Write(buffer, 0, read);
                            done += read;
                            var now = DateTime.UtcNow;
                            if (now - lastReport >= TimeSpan.FromMilliseconds(120) && total > 0)
                            {
                                lastReport = now;
                                progress?.Report(Math.Min(0.98, done * 1.0 / total));
                            }
                        }
                    }
                }

                WriteTextEntry(archive, $"Restore/{RestoreScriptFileName}", scriptBytes);
                WriteTextEntry(archive, $"Restore/{RestoreBatFileName}", batBytes);
                WriteTextEntry(archive, $"Restore/{RestoreReadmeFileName}", readmeBytes);
            }
            File.Move(tmpZip, zipFull, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { /* ignore */ }
            throw;
        }

        progress?.Report(1.0);
        Log.Info($"完整备份已导出：{zipFull}（{new FileInfo(zipFull).Length / 1024 / 1024}MB，程序 {programDir}，数据 {dataDir}，模型={includeAiModels}，日志={includeLogs}）");
        return new FileInfo(zipFull).Length;
    }

    private static void Collect(string rootDir, string entryRoot, List<(string, string, long)> files,
        string excludeFullPath, bool includeModels, bool includeLogs)
    {
        var root = Path.GetFullPath(rootDir);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var full = Path.GetFullPath(file);
            if (string.Equals(full, excludeFullPath, StringComparison.OrdinalIgnoreCase)) continue;
            var rel = Path.GetRelativePath(root, full).Replace('\\', '/');
            var lower = rel.ToLowerInvariant();
            if (!includeModels && (lower.StartsWith("models/") || lower.Contains("/models/"))) continue;
            if (!includeLogs && (lower.StartsWith("logs/") || lower.Contains("/logs/"))) continue;
            if (lower.EndsWith(".part") || lower.EndsWith(".tmp")) continue;
            // 不把正在写入的备份临时文件/测试残留打进包里。
            if (lower.Contains(".zip.tmp-") || lower.EndsWith(".zip.tmp")) continue;
            var len = new FileInfo(full).Length;
            files.Add((full, $"{entryRoot}/{rel}", len));
        }
    }

    private static void WriteTextEntry(ZipArchive archive, string entryName, byte[] bytes)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        stream.Write(bytes, 0, bytes.Length);
    }

    /// <summary>恢复脚本字节：带 UTF-8 BOM（EF BB BF），Windows PowerShell 5.1 读取中文才不会乱码。</summary>
    public static byte[] BuildRestoreScriptBytes()
    {
        var bom = Encoding.UTF8.GetPreamble();
        var body = Encoding.UTF8.GetBytes(BuildRestoreScript());
        var bytes = new byte[bom.Length + body.Length];
        Buffer.BlockCopy(bom, 0, bytes, 0, bom.Length);
        Buffer.BlockCopy(body, 0, bytes, bom.Length, body.Length);
        return bytes;
    }

    /// <summary>
    /// 一键恢复脚本（PowerShell 5 可运行）：复制程序/数据、装字体、建快捷方式、写卸载信息、恢复自启、启动。
    /// v1.15：预校验备份内容；只结束目标安装目录下的 ClassPilot.exe；旧目录改名备份，
    /// 任一步失败会回滚已改动的目录并给出清晰中文原因，避免中途半恢复。
    /// </summary>
    public static string BuildRestoreScript() => """
param(
    [string]$TargetInstallDir = "",
    [string]$TargetDataDir = "",
    [switch]$NoLaunch
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if (-not $TargetInstallDir) { $TargetInstallDir = Join-Path $env:LOCALAPPDATA "Programs\ClassPilot" }
if (-not $TargetDataDir) { $TargetDataDir = Join-Path $env:APPDATA "ClassPilot" }

function Write-Step([string]$text) { Write-Host $text -ForegroundColor Cyan }
function Write-Ok([string]$text) { Write-Host $text -ForegroundColor Green }
function Write-Warn([string]$text) { Write-Host $text -ForegroundColor Yellow }

# 规范化目标路径，去掉末尾反斜杠，便于后续比较与改名。
$TargetInstallDir = [System.IO.Path]::GetFullPath($TargetInstallDir).TrimEnd('\')
$TargetDataDir = [System.IO.Path]::GetFullPath($TargetDataDir).TrimEnd('\')
$dataSrc = Join-Path $root "Data"
$programSrc = Join-Path $root "Program"
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$oldData = $null
$oldProg = $null
$dataCopied = $false
$programCopied = $false
$jsonDataFiles = @("settings.json", "rosters.json", "timetable.json", "overrides.json", "pick-history.json", "pet-growth.json", "duty.json", "remote-keys.json")

Write-Host "==============================================" -ForegroundColor Cyan
Write-Host "  ClassPilot 完整恢复（换电脑/重装系统用）" -ForegroundColor Cyan
Write-Host "==============================================" -ForegroundColor Cyan
Write-Host "程序将复制到：$TargetInstallDir"
Write-Host "数据将复制到：$TargetDataDir"
Write-Host ""

# 只结束“目标安装目录下”的 ClassPilot.exe；其他位置（QA 实例/其他安装）运行的 ClassPilot 一律不动。
function Get-TargetProcesses {
    $list = @()
    $targetExeFull = [System.IO.Path]::GetFullPath((Join-Path $TargetInstallDir "ClassPilot.exe"))
    $prefix = [System.IO.Path]::GetFullPath($TargetInstallDir).TrimEnd('\') + '\'
    foreach ($proc in @(Get-Process -Name 'ClassPilot' -ErrorAction SilentlyContinue)) {
        $procPath = $null
        # 旧版 PowerShell/.NET 或权限受限时 Path 可能读不到：依次用 MainModule、WMI 兜底。
        try { $procPath = $proc.Path } catch { }
        if (-not $procPath) { try { $procPath = $proc.MainModule.FileName } catch { } }
        if (-not $procPath) {
            try { $procPath = (Get-CimInstance Win32_Process -Filter ("ProcessId=" + $proc.Id) -ErrorAction SilentlyContinue).ExecutablePath } catch { }
        }
        if (-not $procPath) { continue } # 读不到路径时无法确认归属，绝不误杀
        $full = $null
        try { $full = [System.IO.Path]::GetFullPath($procPath) } catch { continue }
        if ($full.Equals($targetExeFull, [System.StringComparison]::OrdinalIgnoreCase) -or
            ($full.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase) -and [System.IO.Path]::GetFileName($full) -ieq 'ClassPilot.exe')) {
            $list += $proc
        }
    }
    return $list
}

function Move-DirOrFail([string]$src, [string]$dst, [string]$what) {
    try {
        Move-Item -LiteralPath $src -Destination $dst -Force -ErrorAction Stop
    } catch {
        throw ("旧" + $what + "目录无法改名（可能被资源管理器、杀毒软件或其他程序占用，或权限不足）：" + $src + " → " + $dst + "。原因：" + $_.Exception.Message)
    }
}

function Restore-OldDirectories {
    if ($programCopied) {
        try {
            if (Test-Path -LiteralPath $TargetInstallDir) { Remove-Item -LiteralPath $TargetInstallDir -Recurse -Force -ErrorAction SilentlyContinue }
            if (Test-Path -LiteralPath $TargetInstallDir) { throw "目标程序目录仍被占用，无法移回旧目录" }
            if ($oldProg -and (Test-Path -LiteralPath $oldProg)) {
                Move-Item -LiteralPath $oldProg -Destination $TargetInstallDir -Force -ErrorAction Stop
                Write-Warn "已回滚程序目录：$oldProg → $TargetInstallDir"
            }
        } catch {
            Write-Host ("回滚程序目录失败：" + $_.Exception.Message + "；原程序保存在：" + $oldProg + "，请手动改回：" + $TargetInstallDir) -ForegroundColor Red
        }
    }
    if ($dataCopied) {
        try {
            if (Test-Path -LiteralPath $TargetDataDir) { Remove-Item -LiteralPath $TargetDataDir -Recurse -Force -ErrorAction SilentlyContinue }
            if (Test-Path -LiteralPath $TargetDataDir) { throw "目标数据目录仍被占用，无法移回旧目录" }
            if ($oldData -and (Test-Path -LiteralPath $oldData)) {
                Move-Item -LiteralPath $oldData -Destination $TargetDataDir -Force -ErrorAction Stop
                Write-Warn "已回滚数据目录：$oldData → $TargetDataDir"
            }
        } catch {
            Write-Host ("回滚数据目录失败：" + $_.Exception.Message + "；原数据保存在：" + $oldData + "，请手动改回：" + $TargetDataDir) -ForegroundColor Red
        }
    }
}

try {
    # 0. 预校验：在动任何现有目录之前，先确认备份内容完整、关键数据可解析、目标路径合法。
    if ($TargetInstallDir -eq $TargetDataDir) { throw "目标程序目录与数据目录不能相同：$TargetInstallDir" }
    if ($TargetInstallDir -eq [System.IO.Path]::GetPathRoot($TargetInstallDir).TrimEnd('\')) { throw "目标程序目录不能是磁盘根目录：$TargetInstallDir" }
    if ($TargetDataDir -eq [System.IO.Path]::GetPathRoot($TargetDataDir).TrimEnd('\')) { throw "目标数据目录不能是磁盘根目录：$TargetDataDir" }

    if (-not (Test-Path -LiteralPath $programSrc -PathType Container)) { throw "备份不完整：找不到 Program 目录（$programSrc）。请重新解压完整备份后再试。" }
    if (-not (Test-Path -LiteralPath (Join-Path $programSrc "ClassPilot.exe") -PathType Leaf)) { throw "备份不完整：Program 目录里没有 ClassPilot.exe，已取消恢复，未修改任何现有文件。" }

    if (Test-Path -LiteralPath $dataSrc -PathType Container) {
        $dataFileCount = 0
        foreach ($name in $jsonDataFiles) {
            $f = Join-Path $dataSrc $name
            if (-not (Test-Path -LiteralPath $f -PathType Leaf)) { continue }
            $dataFileCount++
            if ((Get-Item -LiteralPath $f).Length -le 0) { throw "备份里的数据文件 $name 是空文件（备份可能损坏），已取消恢复，未修改任何现有文件。" }
            $text = Get-Content -LiteralPath $f -Raw -Encoding UTF8
            if ($null -eq $text -or $text.Trim().Length -eq 0) { throw "备份里的数据文件 $name 内容为空（备份可能损坏），已取消恢复，未修改任何现有文件。" }
            try { $null = $text | ConvertFrom-Json } catch { throw "备份里的数据文件 $name 不是有效的 JSON（备份可能损坏），已取消恢复，未修改任何现有文件。详情：$($_.Exception.Message)" }
        }
        if ($dataFileCount -eq 0) { Write-Warn "提示：备份的 Data 目录里没有设置/课表等数据文件，将按空数据恢复。" }
        if (-not (Test-Path -LiteralPath (Join-Path $dataSrc "settings.json") -PathType Leaf)) { Write-Warn "提示：备份数据里没有 settings.json，恢复后使用默认设置。" }
    }
    Write-Step "备份内容预校验通过。"

    # 1. 结束正在运行的目标程序
    foreach ($proc in @(Get-TargetProcesses)) {
        Write-Host "结束目标目录下正在运行的 ClassPilot 进程 $($proc.Id)…"
        try { Stop-Process -Id $proc.Id -Force -ErrorAction Stop } catch { Write-Warn "无法结束进程 $($proc.Id)：$($_.Exception.Message)" }
    }
    Start-Sleep -Milliseconds 800
    $still = @(Get-TargetProcesses)
    if ($still.Count -gt 0) {
        $pids = (@($still | ForEach-Object { $_.Id })) -join ', '
        throw "目标安装目录下仍有 ClassPilot 正在运行（PID：$pids），无法安全覆盖。请先手动退出后再恢复；本次未修改任何现有数据或程序。"
    }

    # 2. 先把旧程序目录改名备份（最容易被占用；失败时尚未碰数据，可直接退出）
    if (Test-Path -LiteralPath $TargetInstallDir) {
        $oldProg = "$TargetInstallDir-旧程序-$stamp"
        Write-Host "发现已安装的程序，先备份到：$oldProg"
        Move-DirOrFail $TargetInstallDir $oldProg "程序"
        $programCopied = $true
    }

    # 3. 再把旧数据目录改名备份（失败则回滚程序目录）
    if (Test-Path -LiteralPath $TargetDataDir) {
        $oldData = "$TargetDataDir-旧数据-$stamp"
        Write-Host "发现已有数据，先备份到：$oldData"
        Move-DirOrFail $TargetDataDir $oldData "数据"
        $dataCopied = $true
    }

    # 4. 复制数据
    if (Test-Path -LiteralPath $dataSrc -PathType Container) {
        $dataCopied = $true
        New-Item -ItemType Directory -Path $TargetDataDir -Force | Out-Null
        Copy-Item -Path (Join-Path $dataSrc "*") -Destination $TargetDataDir -Recurse -Force -ErrorAction Stop
        Write-Ok "数据已恢复。"
    } else {
        Write-Warn "备份里没有数据目录，跳过。"
    }

    # 5. 复制程序
    $programCopied = $true
    New-Item -ItemType Directory -Path $TargetInstallDir -Force | Out-Null
    Copy-Item -Path (Join-Path $programSrc "*") -Destination $TargetInstallDir -Recurse -Force -ErrorAction Stop
    Write-Ok "程序已恢复。"

    $exe = Join-Path $TargetInstallDir "ClassPilot.exe"
    $uninstaller = Join-Path $TargetInstallDir "卸载ClassPilot.exe"
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "程序恢复失败：目标目录里找不到 ClassPilot.exe（$exe）" }

    # 6. 安装字体（当前用户，无需管理员）。以下附加步骤失败只提示，不影响已恢复的数据与程序。
    try {
        $fontDir = Join-Path $env:LOCALAPPDATA "Microsoft\Windows\Fonts"
        New-Item -ItemType Directory -Path $fontDir -Force | Out-Null
        $fontKey = "HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Fonts"
        New-Item -Path $fontKey -Force | Out-Null
        $fontMap = [ordered]@{
            "HarmonyOS_Sans_SC_Thin.ttf"    = "HarmonyOS Sans SC Thin (TrueType)"
            "HarmonyOS_Sans_SC_Light.ttf"   = "HarmonyOS Sans SC Light (TrueType)"
            "HarmonyOS_Sans_SC_Regular.ttf" = "HarmonyOS Sans SC (TrueType)"
            "HarmonyOS_Sans_SC_Medium.ttf"  = "HarmonyOS Sans SC Medium (TrueType)"
            "HarmonyOS_Sans_SC_Bold.ttf"    = "HarmonyOS Sans SC Bold (TrueType)"
            "HarmonyOS_Sans_SC_Black.ttf"   = "HarmonyOS Sans SC Black (TrueType)"
        }
        $fontSrcDir = Join-Path $TargetInstallDir "Fonts"
        foreach ($name in $fontMap.Keys) {
            $src = Join-Path $fontSrcDir $name
            if (Test-Path -LiteralPath $src) {
                $dst = Join-Path $fontDir $name
                Copy-Item -LiteralPath $src -Destination $dst -Force
                Set-ItemProperty -Path $fontKey -Name $fontMap[$name] -Value $dst -Type String -Force
            }
        }
        Write-Ok "鸿蒙字体已安装。"
    } catch { Write-Warn "提示：字体安装失败（不影响使用）：$($_.Exception.Message)" }

    # 7. 快捷方式
    try {
        $shell = New-Object -ComObject WScript.Shell
        function New-Lnk($Path, $Target, $Description, $Arguments = "") {
            $folder = Split-Path -Parent $Path
            if (-not (Test-Path -LiteralPath $folder)) { New-Item -ItemType Directory -Path $folder -Force | Out-Null }
            $shortcut = $shell.CreateShortcut($Path)
            $shortcut.TargetPath = $Target
            $shortcut.WorkingDirectory = $TargetInstallDir
            $shortcut.Description = $Description
            if ($Arguments) { $shortcut.Arguments = $Arguments }
            $shortcut.IconLocation = "$Target,0"
            $shortcut.Save()
        }
        New-Lnk (Join-Path ([Environment]::GetFolderPath("Desktop")) "ClassPilot.lnk") $exe "ClassPilot — 永远置顶的班级管理"
        $menuDir = Join-Path ([Environment]::GetFolderPath("Programs")) "ClassPilot"
        New-Lnk (Join-Path $menuDir "ClassPilot.lnk") $exe "ClassPilot — 永远置顶的班级管理"
        if (Test-Path -LiteralPath $uninstaller) {
            New-Lnk (Join-Path $menuDir "卸载ClassPilot.lnk") $uninstaller "卸载ClassPilot" "/uninstall"
        }
        Write-Ok "快捷方式已创建。"
    } catch { Write-Warn "提示：创建快捷方式失败（不影响使用）：$($_.Exception.Message)" }

    # 8. 卸载信息（控制面板/设置里可卸载）
    try {
        $version = "1.7.1"
        $infoFile = Join-Path $TargetInstallDir "安装信息.txt"
        if (Test-Path -LiteralPath $infoFile) {
            $m = Select-String -Path $infoFile -Pattern "版本：(\S+)" | Select-Object -First 1
            if ($m -and $m.Matches.Count -gt 0) { $version = $m.Matches[0].Groups[1].Value }
        }
        $sizeKb = [int]((Get-ChildItem -LiteralPath $TargetInstallDir -Recurse -File | Measure-Object -Property Length -Sum).Sum / 1KB)
        $uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ClassPilot"
        New-Item -Path $uninstallKey -Force | Out-Null
        Set-ItemProperty -Path $uninstallKey -Name "DisplayName" -Value "ClassPilot"
        Set-ItemProperty -Path $uninstallKey -Name "DisplayVersion" -Value $version
        Set-ItemProperty -Path $uninstallKey -Name "Publisher" -Value "ClassPilot"
        Set-ItemProperty -Path $uninstallKey -Name "DisplayIcon" -Value $exe
        Set-ItemProperty -Path $uninstallKey -Name "InstallLocation" -Value $TargetInstallDir
        if (Test-Path -LiteralPath $uninstaller) {
            Set-ItemProperty -Path $uninstallKey -Name "UninstallString" -Value "`"$uninstaller`" /uninstall"
            Set-ItemProperty -Path $uninstallKey -Name "QuietUninstallString" -Value "`"$uninstaller`" /uninstall /S"
        }
        Set-ItemProperty -Path $uninstallKey -Name "InstallDate" -Value (Get-Date -Format "yyyyMMdd")
        Set-ItemProperty -Path $uninstallKey -Name "EstimatedSize" -Value $sizeKb -Type DWord
        Set-ItemProperty -Path $uninstallKey -Name "NoModify" -Value 1 -Type DWord
        Set-ItemProperty -Path $uninstallKey -Name "NoRepair" -Value 1 -Type DWord
        Set-ItemProperty -Path $uninstallKey -Name "Comments" -Value "永远置顶的班级管理：课表提醒 / 公平抽签 / 计时器 / 清醒一下"

        $appKey = "HKCU:\Software\ClassPilot"
        New-Item -Path $appKey -Force | Out-Null
        Set-ItemProperty -Path $appKey -Name "InstallPath" -Value $TargetInstallDir
        Set-ItemProperty -Path $appKey -Name "Version" -Value $version
        Set-ItemProperty -Path $appKey -Name "LastInstallDate" -Value (Get-Date -Format "yyyy-MM-dd HH:mm:ss")
    } catch { Write-Warn "提示：写入卸载信息失败（不影响使用）：$($_.Exception.Message)" }

    # 9. 开机自启（跟随备份里的设置）
    try {
        $autoStart = $false
        $settingsFile = Join-Path $TargetDataDir "settings.json"
        if (Test-Path -LiteralPath $settingsFile) {
            try {
                $cfg = Get-Content -LiteralPath $settingsFile -Raw -Encoding UTF8 | ConvertFrom-Json
                if ($null -ne $cfg.AutoStartWithWindows) { $autoStart = [bool]$cfg.AutoStartWithWindows }
            } catch { Write-Warn "读取设置失败（不影响使用）：$($_.Exception.Message)" }
        }
        $runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
        if ($autoStart) {
            Set-ItemProperty -Path $runKey -Name "ClassPilot" -Value "`"$exe`""
        } else {
            Remove-ItemProperty -Path $runKey -Name "ClassPilot" -ErrorAction SilentlyContinue
        }
    } catch { Write-Warn "提示：设置开机自启失败（不影响使用）：$($_.Exception.Message)" }

    Write-Host ""
    Write-Ok "恢复完成！"
    Write-Host " 程序：$exe"
    Write-Host " 数据：$TargetDataDir"
    if ($oldProg) { Write-Host " 旧程序备份：$oldProg" }
    if ($oldData) { Write-Host " 旧数据备份：$oldData" }
    if (-not $NoLaunch) {
        try {
            Start-Sleep -Seconds 1
            Start-Process -FilePath $exe
            Write-Ok "ClassPilot已启动。"
        } catch { Write-Warn "程序与数据已恢复，但自动启动失败：$($_.Exception.Message)。请手动运行：$exe" }
    }
    Write-Host ""
    exit 0
}
catch {
    $msg = $_.Exception.Message
    Write-Host ""
    Write-Host "恢复失败：$msg" -ForegroundColor Red
    if ($dataCopied -or $programCopied) {
        Write-Warn "正在回滚：把改过名的旧程序/旧数据改回原目录，并移除本次复制的新目录…"
        Restore-OldDirectories
        Write-Warn "回滚结束。若上面提示回滚失败，请手动关闭占用程序，并把带“旧数据/旧程序”时间戳的目录改回原名。"
    } else {
        Write-Warn "未修改任何现有数据或程序。"
    }
    Write-Warn "处理完占用/权限问题后，可重新双击「一键恢复ClassPilot.bat」再试一次。"
    exit 1
}
""";

    private static string BuildRestoreBat() => """
@echo off
chcp 65001 >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0restore.ps1"
if errorlevel 1 (
  echo.
  echo 恢复失败：请查看上面的红色/黄色提示，按提示处理后再重试。
)
pause
""";

    private static string BuildRestoreReadme() => $"""
ClassPilot完整备份 · 换电脑 / 重装系统恢复说明
================================================

本备份包含整个ClassPilot程序（字体、运行库、卸载程序）和你的全部数据/配置。

恢复步骤（新电脑）：
1. 把整个 zip 解压到任意目录（例如桌面）。
2. 双击打开解压出来的 Restore 文件夹。
3. 双击「一键恢复ClassPilot.bat」，按提示等待完成即可（不需要管理员权限）。
4. 恢复完成后ClassPilot会自动启动，花名册、课表、值日、设置、窗口位置、AI 设置等全部保留。

说明：
- 恢复脚本只会结束“目标安装目录”里的 ClassPilot.exe（默认 %LOCALAPPDATA%\Programs\ClassPilot），不会结束其他位置正在运行的 ClassPilot（例如 QA 测试实例或其他安装位置）。
- 恢复脚本会先把本机已有的程序与数据目录改名备份（带时间戳），不会直接删除；默认程序安装到 %LOCALAPPDATA%\Programs\ClassPilot，数据放到 %APPDATA%\ClassPilot。
- 恢复前会检查备份里的程序与关键数据文件（settings.json 等须非空且能按 JSON 解析）；若目录被占用导致无法改名/复制，会回滚已改动的目录并在窗口里显示原因，关闭占用程序后重试即可。
- 字体、快捷方式、卸载信息、开机自启都会自动重建；这些附加步骤失败只提示，不影响数据与程序恢复。
- 默认不包含 AI 模型（约 1.5GB）；如需一起迁移，导出备份时勾选「包含 AI 模型」。
- 备份版本：v{CurrentVersion()}
- 同机恢复也可以运行（会先备份当前数据/程序）。
""";
}
