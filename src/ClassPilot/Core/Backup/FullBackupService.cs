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

        var scriptBytes = Encoding.UTF8.GetBytes(BuildRestoreScript());
        var batBytes = Encoding.UTF8.GetBytes(BuildRestoreBat());
        var readmeBytes = Encoding.UTF8.GetBytes(BuildRestoreReadme());
        var total = files.Sum(f => f.Length) + scriptBytes.Length + batBytes.Length + readmeBytes.Length;

        var parent = Path.GetDirectoryName(zipFull);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        if (File.Exists(zipFull)) File.Delete(zipFull);

        using (var archive = ZipFile.Open(zipFull, ZipArchiveMode.Create))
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

    /// <summary>一键恢复脚本（PowerShell 5 可运行）：复制程序/数据、装字体、建快捷方式、写卸载信息、恢复自启、启动。</summary>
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

Write-Host "==============================================" -ForegroundColor Cyan
Write-Host "  ClassPilot 完整恢复（换电脑/重装系统用）" -ForegroundColor Cyan
Write-Host "==============================================" -ForegroundColor Cyan
Write-Host "程序将复制到：$TargetInstallDir"
Write-Host "数据将复制到：$TargetDataDir"
Write-Host ""

# 1. 结束正在运行的ClassPilot
Get-Process ClassPilot -ErrorAction SilentlyContinue | ForEach-Object {
    Write-Host "结束正在运行的ClassPilot进程 $($_.Id)…"
    try { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue } catch { }
}
Start-Sleep -Milliseconds 800

# 2. 备份现有数据（如果有）
if (Test-Path $TargetDataDir) {
    $stamp = Get-Date -Format "yyyyMMdd-HHmmss"
    $oldData = "$TargetDataDir-旧数据-$stamp"
    Write-Host "发现已有数据，先备份到：$oldData"
    Move-Item -LiteralPath $TargetDataDir -Destination $oldData -Force
}

# 3. 复制数据
$dataSrc = Join-Path $root "Data"
if (Test-Path $dataSrc) {
    New-Item -ItemType Directory -Path $TargetDataDir -Force | Out-Null
    Copy-Item -Path (Join-Path $dataSrc "*") -Destination $TargetDataDir -Recurse -Force
    Write-Host "数据已恢复。" -ForegroundColor Green
} else {
    Write-Host "备份里没有数据目录，跳过。" -ForegroundColor Yellow
}

# 4. 复制程序
$programSrc = Join-Path $root "Program"
if (-not (Test-Path $programSrc)) { throw "备份里找不到 Program 目录：$programSrc" }
if (Test-Path $TargetInstallDir) {
    $oldProg = "$TargetInstallDir-旧程序-" + (Get-Date -Format "yyyyMMdd-HHmmss")
    Write-Host "发现已安装的程序，先备份到：$oldProg"
    Move-Item -LiteralPath $TargetInstallDir -Destination $oldProg -Force
}
New-Item -ItemType Directory -Path $TargetInstallDir -Force | Out-Null
Copy-Item -Path (Join-Path $programSrc "*") -Destination $TargetInstallDir -Recurse -Force
Write-Host "程序已恢复。" -ForegroundColor Green

$exe = Join-Path $TargetInstallDir "ClassPilot.exe"
$uninstaller = Join-Path $TargetInstallDir "卸载ClassPilot.exe"
if (-not (Test-Path $exe)) { throw "程序恢复失败，找不到：$exe" }

# 5. 安装字体（当前用户，无需管理员）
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
    if (Test-Path $src) {
        $dst = Join-Path $fontDir $name
        Copy-Item -LiteralPath $src -Destination $dst -Force
        Set-ItemProperty -Path $fontKey -Name $fontMap[$name] -Value $dst -Type String -Force
    }
}
Write-Host "鸿蒙字体已安装。" -ForegroundColor Green

# 6. 快捷方式
$shell = New-Object -ComObject WScript.Shell
function New-Lnk($Path, $Target, $Description, $Arguments = "") {
    $folder = Split-Path -Parent $Path
    if (-not (Test-Path $folder)) { New-Item -ItemType Directory -Path $folder -Force | Out-Null }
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
if (Test-Path $uninstaller) {
    New-Lnk (Join-Path $menuDir "卸载ClassPilot.lnk") $uninstaller "卸载ClassPilot" "/uninstall"
}
Write-Host "快捷方式已创建。" -ForegroundColor Green

# 7. 卸载信息（控制面板/设置里可卸载）
$version = "1.7.1"
$infoFile = Join-Path $TargetInstallDir "安装信息.txt"
if (Test-Path $infoFile) {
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
if (Test-Path $uninstaller) {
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

# 8. 开机自启（跟随备份里的设置）
$autoStart = $false
$settingsFile = Join-Path $TargetDataDir "settings.json"
if (Test-Path $settingsFile) {
    try {
        $cfg = Get-Content -LiteralPath $settingsFile -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($null -ne $cfg.AutoStartWithWindows) { $autoStart = [bool]$cfg.AutoStartWithWindows }
    } catch { Write-Host "读取设置失败（不影响使用）：$($_.Exception.Message)" -ForegroundColor Yellow }
}
$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
if ($autoStart) {
    Set-ItemProperty -Path $runKey -Name "ClassPilot" -Value "`"$exe`""
} else {
    Remove-ItemProperty -Path $runKey -Name "ClassPilot" -ErrorAction SilentlyContinue
}

Write-Host ""
Write-Host "恢复完成！" -ForegroundColor Green
Write-Host " 程序：$exe"
Write-Host " 数据：$TargetDataDir"
if (-not $NoLaunch) {
    Start-Sleep -Seconds 1
    Start-Process -FilePath $exe
    Write-Host "ClassPilot已启动。" -ForegroundColor Green
}
Write-Host ""
""";

    private static string BuildRestoreBat() => """
@echo off
chcp 65001 >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0restore.ps1"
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
- 恢复脚本会把程序安装到 %LOCALAPPDATA%\Programs\ClassPilot，数据放到 %APPDATA%\ClassPilot；
  如果本机已有ClassPilot/数据，会先把旧内容改名备份（带时间戳），不会直接删除。
- 字体、快捷方式、卸载信息、开机自启都会自动重建。
- 默认不包含 AI 模型（约 1.5GB）；如需一起迁移，导出备份时勾选「包含 AI 模型」。
- 备份版本：v{CurrentVersion()}
- 同机恢复也可以运行（会先备份当前数据/程序）。
""";
}
