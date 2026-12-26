#requires -version 5.1
<#
.SYNOPSIS
    《ClassPilot》安装器端到端自测：静默安装 → 校验文件/注册表/快捷方式/字体 → 启动 → 覆盖安装 → 静默卸载 → 校验清理。

.DESCRIPTION
    用法（先运行 build\build.ps1 生成 dist\ClassPilot安装程序.exe）：
      powershell -ExecutionPolicy Bypass -File build\selftest-installer.ps1
      powershell -ExecutionPolicy Bypass -File build\selftest-installer.ps1 -InstallDir D:\temp\classpilot-test
      powershell -ExecutionPolicy Bypass -File build\selftest-installer.ps1 -KeepInstalled   # 测完不卸载（留着看）

    安全守卫（v1.15 起）：
      - 检测到本机存在真实安装（%LOCALAPPDATA%\Programs\ClassPilot\ClassPilot.exe 或
        HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\ClassPilot）时，默认拒绝运行；
      - 确需在这台机器上自测，必须显式加 -Force；脚本会先把 HKCU 相关键、字体注册表值与字体列表、
        快捷方式、用户字体文件，以及 HKCU\...\Run 的 ClassPilot / Banji 两个值备份到
        logs\selftest-backup-<时间>\，结束后（含失败清理后）自动恢复测试前状态；
      - 测试安装目录不能是真实安装目录、不能是仓库根目录或其上级，避免误删真实数据；
      - 只管理自己启动的进程和测试目录里的 ClassPilot 进程，不再按进程名批量结束安装器；
      - try/finally：自测失败时自动静默卸载/清理测试安装，并恢复测试前的快捷方式、字体和注册表。

    退出码 0 = 全部通过，1 = 有失败项。
#>
param(
    [string]$Installer = "dist\ClassPilot安装程序.exe",
    [string]$InstallDir = ".tmp-install",
    [switch]$KeepInstalled,
    [switch]$SkipLaunchTest,
    [switch]$Force
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$installerFull = [System.IO.Path]::GetFullPath((Join-Path $root $Installer))
$installFull = [System.IO.Path]::GetFullPath((Join-Path $root $InstallDir))
if (-not (Test-Path -LiteralPath $installerFull)) {
    throw "找不到安装程序：$installerFull（请先运行 build\build.ps1）"
}

# 期望版本号以主工程 csproj 为准（构建脚本会把它同步到安装器）
$appVersion = "1.0.0"
try {
    [xml]$mainProjectXml = Get-Content -LiteralPath (Join-Path $root "src\ClassPilot\ClassPilot.csproj") -Raw
    $versionNode = $mainProjectXml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1
    if ($versionNode -and $versionNode.Version) { $appVersion = [string]$versionNode.Version }
} catch { }
Write-Host "  期望程序版本：$appVersion" -ForegroundColor DarkGray

$script:PassCount = 0
$script:FailCount = 0
$script:FailedItems = @()
$script:InstallerPids = @()
$script:BackupDir = $null
$script:TestStillInstalled = $false
$script:RunClassPilotBefore = $null
$script:RunBanjiBefore = $null

function Write-Title([string]$Text) {
    Write-Host ""
    Write-Host "== $Text" -ForegroundColor Cyan
    Write-Host ("   " + ("-" * 58)) -ForegroundColor DarkGray
}

function Assert-True([bool]$Condition, [string]$Message) {
    if ($Condition) {
        $script:PassCount++
        Write-Host ("   [PASS] " + $Message) -ForegroundColor Green
    } else {
        $script:FailCount++
        $script:FailedItems += $Message
        Write-Host ("   [FAIL] " + $Message) -ForegroundColor Red
    }
}

function Assert-Exists([string]$Path, [string]$Message) {
    Assert-True (Test-Path -LiteralPath $Path) $Message
}

function Assert-Missing([string]$Path, [string]$Message) {
    Assert-True (-not (Test-Path -LiteralPath $Path)) $Message
}

function Get-RegValue([string]$Path, [string]$Name) {
    try {
        $item = Get-ItemProperty -Path $Path -Name $Name -ErrorAction Stop
        return $item.$Name
    } catch {
        return $null
    }
}

function Assert-RegValue([string]$Path, [string]$Name, [string]$Expected, [string]$Message) {
    $actual = Get-RegValue $Path $Name
    Assert-True (($null -ne $actual) -and ($actual -eq $Expected)) "$Message（期望：$Expected，实际：$actual）"
}

function Test-IsSameOrChild([string]$Path, [string]$Dir) {
    if ([string]::IsNullOrWhiteSpace($Path) -or [string]::IsNullOrWhiteSpace($Dir)) { return $false }
    $p = [System.IO.Path]::GetFullPath($Path).TrimEnd('\') + '\'
    $d = [System.IO.Path]::GetFullPath($Dir).TrimEnd('\') + '\'
    return $p.StartsWith($d, [StringComparison]::OrdinalIgnoreCase)
}

$UninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ClassPilot"
$AppKey = "HKCU:\Software\ClassPilot"
$RunKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
$FontKey = "HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Fonts"
$UserFontsDir = Join-Path $env:LOCALAPPDATA "Microsoft\Windows\Fonts"
$DesktopLnk = Join-Path ([Environment]::GetFolderPath("Desktop")) "ClassPilot.lnk"
$StartMenuFolder = Join-Path ([Environment]::GetFolderPath("Programs")) "ClassPilot"
$FontFiles = @(
    "HarmonyOS_Sans_SC_Thin.ttf", "HarmonyOS_Sans_SC_Light.ttf", "HarmonyOS_Sans_SC_Regular.ttf",
    "HarmonyOS_Sans_SC_Medium.ttf", "HarmonyOS_Sans_SC_Bold.ttf", "HarmonyOS_Sans_SC_Black.ttf"
)
$FontDisplayNames = @(
    "HarmonyOS Sans SC Thin (TrueType)", "HarmonyOS Sans SC Light (TrueType)", "HarmonyOS Sans SC (TrueType)",
    "HarmonyOS Sans SC Medium (TrueType)", "HarmonyOS Sans SC Bold (TrueType)", "HarmonyOS Sans SC Black (TrueType)"
)

# ============================================================================
# 环境守卫：真实安装检测 / 测试目录范围校验
# ============================================================================
$realInstallDir = Join-Path $env:LOCALAPPDATA "Programs\ClassPilot"
$realExe = Join-Path $realInstallDir "ClassPilot.exe"
$hasUninstallKey = Test-Path -LiteralPath $UninstallKey
$installedLocation = Get-RegValue $UninstallKey "InstallLocation"
$realInstallDetected = (Test-Path -LiteralPath $realExe) -or $hasUninstallKey

$protectedDirs = @($realInstallDir, $root)
if ($installedLocation -and -not [string]::IsNullOrWhiteSpace([string]$installedLocation)) { $protectedDirs += [string]$installedLocation }

if ($installFull -eq [System.IO.Path]::GetPathRoot($installFull)) {
    throw "拒绝运行：测试安装目录不能是磁盘根目录（$installFull）。"
}
foreach ($protected in $protectedDirs) {
    if (-not $protected) { continue }
    if (Test-IsSameOrChild $installFull $protected) {
        throw "拒绝运行：测试安装目录（$installFull）位于受保护目录（$protected）内，自测会覆盖真实安装或仓库文件，请换一个独立目录（如 D:\temp\classpilot-test）。"
    }
    if (Test-IsSameOrChild $protected $installFull) {
        throw "拒绝运行：测试安装目录（$installFull）包含受保护目录（$protected），清理测试安装会误删真实安装或仓库文件，请换一个独立目录。"
    }
}

if ($realInstallDetected -and -not $Force) {
    Write-Host ""
    Write-Host "  ============================================================" -ForegroundColor Red
    Write-Host "     [拒绝运行] 检测到本机已有真实安装的 ClassPilot" -ForegroundColor Red
    Write-Host "  ============================================================" -ForegroundColor Red
    Write-Host ("   真实安装位置：{0}" -f $realInstallDir) -ForegroundColor Yellow
    Write-Host ("   卸载注册表项：{0}" -f $hasUninstallKey) -ForegroundColor Yellow
    Write-Host "   本脚本会临时改写 HKCU 卸载项、快捷方式与用户字体，为避免破坏你的真实安装，默认不运行。" -ForegroundColor Yellow
    Write-Host "   如确需在这台机器上自测，请显式加 -Force：脚本会先备份 HKCU 相关键、字体注册表、快捷方式与字体文件，" -ForegroundColor Yellow
    Write-Host "   测试结束后自动恢复；测试安装目录仍会使用独立目录，不会覆盖真实安装。" -ForegroundColor Yellow
    Write-Host ""
    exit 1
}

# ============================================================================
# 备份 / 恢复 / 清理（只针对测试安装）
# ============================================================================
function Backup-PreTestState {
    $stamp = Get-Date -Format "yyyyMMdd-HHmmss"
    $dir = Join-Path $root ("logs\selftest-backup-" + $stamp)
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $script:BackupDir = $dir
    New-Item -ItemType Directory -Path (Join-Path $dir "shortcuts") -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $dir "fonts") -Force | Out-Null

    # HKCU 相关注册表键（reg.exe 导出，恢复时对“原本存在”的键 reg import）
    $regExports = @(
        @{ Key = "HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\ClassPilot"; File = "uninstall-classpilot.reg"; Existed = $hasUninstallKey },
        @{ Key = "HKCU\Software\ClassPilot"; File = "app-classpilot.reg"; Existed = (Test-Path -LiteralPath $AppKey) },
        @{ Key = "HKCU\Software\Microsoft\Windows NT\CurrentVersion\Fonts"; File = "fonts.reg"; Existed = $true }
    )
    foreach ($item in $regExports) {
        if (-not $item.Existed) { continue }
        $regPath = Join-Path $dir $item.File
        $null = & reg.exe export $item.Key $regPath /y 2>$null
        if ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $regPath)) {
            Write-Host ("   已备份注册表：{0} → {1}" -f $item.Key, $item.File) -ForegroundColor DarkGray
        }
    }

    # 字体注册表值（逐值 JSON，便于精确恢复：原本没有的值恢复时删除）与字体列表
    $fontRegistry = @{}
    $fontList = @()
    foreach ($name in $FontDisplayNames) {
        $v = Get-RegValue $FontKey $name
        $fontRegistry[$name] = if ($null -eq $v) { $null } else { [string]$v }
        $fontList += ("{0} = {1}" -f $name, $v)
    }
    $fontFilesExisted = @{}
    foreach ($f in $FontFiles) {
        $src = Join-Path $UserFontsDir $f
        $exists = Test-Path -LiteralPath $src
        $fontFilesExisted[$f] = [bool]$exists
        if ($exists) { Copy-Item -LiteralPath $src -Destination (Join-Path $dir ("fonts\" + $f)) -Force }
    }
    Set-Content -LiteralPath (Join-Path $dir "fonts-list.txt") -Value $fontList -Encoding UTF8

    # 快捷方式
    if (Test-Path -LiteralPath $DesktopLnk) {
        Copy-Item -LiteralPath $DesktopLnk -Destination (Join-Path $dir "shortcuts\ClassPilot.lnk") -Force
    }
    if (Test-Path -LiteralPath $StartMenuFolder) {
        Copy-Item -LiteralPath $StartMenuFolder -Destination (Join-Path $dir "shortcuts\ClassPilot") -Recurse -Force
    }

    # HKCU Run 的 ClassPilot / Banji 值（只备份这两个值名，不动其它程序的 Run 值）
    $runClassPilot = Get-RegValue $RunKey "ClassPilot"
    $runBanji = Get-RegValue $RunKey "Banji"
    $script:RunClassPilotBefore = if ($null -eq $runClassPilot) { $null } else { [string]$runClassPilot }
    $script:RunBanjiBefore = if ($null -eq $runBanji) { $null } else { [string]$runBanji }
    Set-Content -LiteralPath (Join-Path $dir "run-values.txt") -Value @(
        ("Run\ClassPilot = " + $(if ($null -eq $runClassPilot) { "<不存在>" } else { [string]$runClassPilot })),
        ("Run\Banji = " + $(if ($null -eq $runBanji) { "<不存在>" } else { [string]$runBanji }))
    ) -Encoding UTF8

    $state = @{
        createdAt = (Get-Date).ToString("o")
        testInstallDir = $installFull
        realInstallDetected = [bool]$realInstallDetected
        uninstallKeyExisted = [bool]$hasUninstallKey
        appKeyExisted = [bool](Test-Path -LiteralPath $AppKey)
        fontRegistry = $fontRegistry
        fontFilesExisted = $fontFilesExisted
        runClassPilot = $script:RunClassPilotBefore
        runBanji = $script:RunBanjiBefore
    }
    $state | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $dir "state.json") -Encoding UTF8
    Write-Host ("   已备份测试前状态 → {0}" -f $dir) -ForegroundColor Yellow
}

function Restore-PreTestState {
    if (-not $script:BackupDir -or -not (Test-Path -LiteralPath $script:BackupDir)) { return }
    $dir = $script:BackupDir
    $state = $null
    $statePath = Join-Path $dir "state.json"
    if (Test-Path -LiteralPath $statePath) {
        try { $state = Get-Content -LiteralPath $statePath -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $state = $null }
    }
    Write-Host ("   正在恢复测试前状态（快捷方式 / 字体 / HKCU 键）…") -ForegroundColor Yellow

    # 1) 快捷方式
    $backupDesktop = Join-Path $dir "shortcuts\ClassPilot.lnk"
    if (Test-Path -LiteralPath $backupDesktop) {
        Copy-Item -LiteralPath $backupDesktop -Destination $DesktopLnk -Force -ErrorAction SilentlyContinue
    }
    $backupStart = Join-Path $dir "shortcuts\ClassPilot"
    if (Test-Path -LiteralPath $backupStart) {
        if (Test-Path -LiteralPath $StartMenuFolder) { Remove-Item -LiteralPath $StartMenuFolder -Recurse -Force -ErrorAction SilentlyContinue }
        Copy-Item -LiteralPath $backupStart -Destination $StartMenuFolder -Recurse -Force -ErrorAction SilentlyContinue
    }

    # 2) 用户字体文件：原来有就放回，原来没有就清掉测试安装可能留下的
    foreach ($f in $FontFiles) {
        $bf = Join-Path $dir ("fonts\" + $f)
        $dst = Join-Path $UserFontsDir $f
        if (Test-Path -LiteralPath $bf) {
            if (-not (Test-Path -LiteralPath $dst)) { Copy-Item -LiteralPath $bf -Destination $dst -Force -ErrorAction SilentlyContinue }
        } elseif (Test-Path -LiteralPath $dst) {
            Remove-Item -LiteralPath $dst -Force -ErrorAction SilentlyContinue
        }
    }

    # 3) 字体注册表值
    if ($state -and $state.fontRegistry) {
        foreach ($prop in $state.fontRegistry.PSObject.Properties) {
            $name = $prop.Name
            $value = $prop.Value
            if ($null -ne $value -and ([string]$value).Length -gt 0) {
                Set-ItemProperty -Path $FontKey -Name $name -Value ([string]$value) -ErrorAction SilentlyContinue
            } else {
                Remove-ItemProperty -Path $FontKey -Name $name -ErrorAction SilentlyContinue
            }
        }
    }

    # 4) 卸载信息 / 应用注册表键：原本存在则导回备份；原本不存在则删除
    $keyChecks = @(
        @{ Key = $UninstallKey; File = "uninstall-classpilot.reg"; Existed = ($state -and $state.uninstallKeyExisted) },
        @{ Key = $AppKey; File = "app-classpilot.reg"; Existed = ($state -and $state.appKeyExisted) }
    )
    foreach ($item in $keyChecks) {
        $regFile = Join-Path $dir $item.File
        if ($item.Existed -and (Test-Path -LiteralPath $regFile)) {
            $null = & reg.exe import $regFile 2>$null
        } elseif (-not $item.Existed -and (Test-Path -LiteralPath $item.Key)) {
            Remove-Item -Path $item.Key -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    # 5) HKCU Run 的 ClassPilot / Banji 值：测试前有就写回原值，测试前没有就删除测试期间产生的值。
    #    只处理这两个值名，不触碰 Run 下其它程序；旧版备份（state.json 没有这两个字段）时跳过，避免误删。
    if ($state) {
        $stateProps = @($state.PSObject.Properties | ForEach-Object { $_.Name })
        if ($stateProps -contains "runClassPilot") {
            $v = $state.runClassPilot
            if ($null -ne $v -and ([string]$v).Length -gt 0) {
                if (-not (Test-Path -LiteralPath $RunKey)) { New-Item -Path $RunKey -Force | Out-Null }
                Set-ItemProperty -Path $RunKey -Name "ClassPilot" -Value ([string]$v) -ErrorAction SilentlyContinue
            } else {
                Remove-ItemProperty -Path $RunKey -Name "ClassPilot" -ErrorAction SilentlyContinue
            }
        }
        if ($stateProps -contains "runBanji") {
            $v = $state.runBanji
            if ($null -ne $v -and ([string]$v).Length -gt 0) {
                if (-not (Test-Path -LiteralPath $RunKey)) { New-Item -Path $RunKey -Force | Out-Null }
                Set-ItemProperty -Path $RunKey -Name "Banji" -Value ([string]$v) -ErrorAction SilentlyContinue
            } else {
                Remove-ItemProperty -Path $RunKey -Name "Banji" -ErrorAction SilentlyContinue
            }
        }
    }
}

function Stop-ClassPilotFromDir([string]$Dir) {
    Get-Process -Name "ClassPilot" -ErrorAction SilentlyContinue | ForEach-Object {
        try {
            $path = $_.Path
            if ($path -and (Test-IsSameOrChild $path $Dir)) {
                Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
            }
        } catch { }
    }
}

function Remove-TestShortcutIfOwned([string]$LnkPath) {
    if (-not (Test-Path -LiteralPath $LnkPath)) { return }
    $target = $null
    $wsh = $null
    $sc = $null
    try {
        $wsh = New-Object -ComObject WScript.Shell
        $sc = $wsh.CreateShortcut($LnkPath)
        $target = $sc.TargetPath
    } catch { $target = $null }
    finally {
        if ($sc) { try { [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($sc) } catch { } }
        if ($wsh) { try { [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($wsh) } catch { } }
    }
    if ($target -and (Test-IsSameOrChild $target $installFull)) {
        Remove-Item -LiteralPath $LnkPath -Force -ErrorAction SilentlyContinue
    }
}

function Clear-TestEnvironment {
    # 只结束测试安装目录里的 ClassPilot，以及本次脚本启动且仍存活的安装器进程；不碰真实安装/开发调试实例
    Stop-ClassPilotFromDir $installFull
    foreach ($id in @($script:InstallerPids)) {
        $proc = Get-Process -Id $id -ErrorAction SilentlyContinue
        if (-not $proc) { continue }
        $procPath = $null
        try { $procPath = $proc.Path } catch { $procPath = $null }
        # 防止 PID 被系统复用后误杀无关进程：只结束来自测试安装目录或本次安装程序 exe 的进程
        if ($procPath -and ((Test-IsSameOrChild $procPath $installFull) -or $procPath -eq $installerFull)) {
            Stop-Process -Id $id -Force -ErrorAction SilentlyContinue
        }
    }
    Start-Sleep -Milliseconds 600
    if (Test-Path -LiteralPath $installFull) {
        Remove-Item -LiteralPath $installFull -Recurse -Force -ErrorAction SilentlyContinue
    }

    # 只删指向测试安装目录的快捷方式
    Remove-TestShortcutIfOwned $DesktopLnk
    foreach ($name in @("ClassPilot.lnk", "卸载ClassPilot.lnk")) {
        Remove-TestShortcutIfOwned (Join-Path $StartMenuFolder $name)
    }
    if (Test-Path -LiteralPath $StartMenuFolder) {
        $left = @(Get-ChildItem -LiteralPath $StartMenuFolder -Force -ErrorAction SilentlyContinue)
        if ($left.Count -eq 0) { Remove-Item -LiteralPath $StartMenuFolder -Force -ErrorAction SilentlyContinue }
    }

    # 只删“指向测试目录”的注册表键；指向真实安装的键留给 Restore-PreTestState 处理
    $loc = Get-RegValue $UninstallKey "InstallLocation"
    if ($null -ne $loc -and (Test-IsSameOrChild ([string]$loc) $installFull)) {
        Remove-Item -Path $UninstallKey -Recurse -Force -ErrorAction SilentlyContinue
    }
    $appPath = Get-RegValue $AppKey "InstallPath"
    if ($null -ne $appPath -and (Test-IsSameOrChild ([string]$appPath) $installFull)) {
        Remove-Item -Path $AppKey -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Invoke-InstallerProcess([string]$FilePath, [string[]]$Arguments, [int]$TimeoutMs, [string]$What) {
    $p = Start-Process -FilePath $FilePath -ArgumentList $Arguments -PassThru
    $script:InstallerPids += $p.Id
    if (-not $p.WaitForExit($TimeoutMs)) {
        try { $p.Kill() } catch { }
        try { [void]$p.WaitForExit(5000) } catch { }
        throw ("{0}超时（{1} 秒），已结束进程 PID={2}" -f $What, [int]($TimeoutMs / 1000), $p.Id)
    }
    return $p.ExitCode
}

function Run-SilentInstaller([string]$TargetDir) {
    return (Invoke-InstallerProcess $installerFull @("/S", "/D=$TargetDir") 180000 "静默安装")
}

function Run-SilentUninstaller([string]$Dir) {
    $uninstaller = Join-Path $Dir "卸载ClassPilot.exe"
    if (-not (Test-Path -LiteralPath $uninstaller)) { throw "找不到卸载程序：$uninstaller" }
    return (Invoke-InstallerProcess $uninstaller @("/uninstall", "/S") 120000 "静默卸载")
}

function Wait-DirectoryGone([string]$Dir, [int]$TimeoutSeconds = 25) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        if (-not (Test-Path -LiteralPath $Dir)) { return $true }
        Start-Sleep -Milliseconds 500
    }
    return (-not (Test-Path -LiteralPath $Dir))
}

Write-Host ""
Write-Host "  ============================================================" -ForegroundColor DarkYellow
Write-Host "     [ClassPilot] 安装器端到端自测" -ForegroundColor Yellow
Write-Host "     安装程序：$installerFull" -ForegroundColor DarkGray
Write-Host "     临时安装目录：$installFull" -ForegroundColor DarkGray
if ($realInstallDetected) { Write-Host "     真实安装检测：存在（已加 -Force，将先备份并在结束时恢复）" -ForegroundColor Yellow }
Write-Host "  ============================================================" -ForegroundColor DarkYellow

$exitCode = 0
try {
    Write-Title "0. 备份测试前状态并清理测试环境"
    Backup-PreTestState
    Clear-TestEnvironment
    Assert-Missing $installFull "测试目录已清空"

    # -----------------------------------------------------------------------
    Write-Title "1. 静默安装（/S /D=…）"
    $installExit = Run-SilentInstaller $installFull
    Assert-True ($installExit -eq 0) "静默安装退出码为 0（实际：$installExit）"
    Assert-Exists $installFull "安装目录已创建"

    if (-not (Test-Path -LiteralPath $installFull)) {
        throw "安装没有成功，后续检查无法进行。请查看日志：$env:TEMP\ClassPilotInstaller.log"
    }

    # -----------------------------------------------------------------------
    Write-Title "2. 校验安装内容"
    Assert-Exists (Join-Path $installFull "ClassPilot.exe") "主程序 ClassPilot.exe 已安装"
    Assert-Exists (Join-Path $installFull "msvcp140.dll") "安装目录已随包附带 VC++ 运行库 msvcp140.dll（v1.4 AI 依赖）"
    Assert-Exists (Join-Path $installFull "卸载ClassPilot.exe") "卸载程序 卸载ClassPilot.exe 已生成"
    Assert-Exists (Join-Path $installFull "README.md") "README.md 已复制"
    Assert-Exists (Join-Path $installFull "HarmonyOS_Sans_LICENSE.txt") "字体许可证已复制"
    Assert-Exists (Join-Path $installFull "安装信息.txt") "安装信息.txt 已生成"
    Assert-Exists (Join-Path $installFull "Assets\Templates\花名册示例.xlsx") "样例模板（花名册）已复制到安装目录"
    Assert-Exists (Join-Path $installFull "Assets\Templates\课程表示例.xlsx") "样例模板（课程表）已复制到安装目录"
    foreach ($f in $FontFiles) {
        Assert-Exists (Join-Path $installFull "Fonts\$f") "安装目录字体：$f"
    }

    # -----------------------------------------------------------------------
    Write-Title "3. 校验卸载信息注册表"
    Assert-RegValue $UninstallKey "DisplayName" "ClassPilot" "卸载信息 DisplayName"
    Assert-RegValue $UninstallKey "DisplayVersion" $appVersion "卸载信息 DisplayVersion"
    Assert-RegValue $UninstallKey "Publisher" "ClassPilot" "卸载信息 Publisher"
    Assert-RegValue $UninstallKey "InstallLocation" $installFull "卸载信息 InstallLocation"
    $displayIcon = Get-RegValue $UninstallKey "DisplayIcon"
    Assert-True ($displayIcon -eq (Join-Path $installFull "ClassPilot.exe")) "卸载信息 DisplayIcon（实际：$displayIcon）"
    $uninstallString = Get-RegValue $UninstallKey "UninstallString"
    Assert-True ($uninstallString -like "*卸载ClassPilot.exe*") "卸载信息 UninstallString（实际：$uninstallString）"
    Assert-RegValue $AppKey "InstallPath" $installFull "HKCU\Software\ClassPilot 记录安装路径"

    # v1.15.0：Run\ClassPilot 校正语义
    # - 测试前已有 Run\ClassPilot（任意值，包括断路径）→ 安装后应改写为测试安装的 exe（带引号完整路径）；
    # - 测试前没有 Run\ClassPilot 但有指向 Banji.exe 的旧 Run\Banji → 迁移后应存在并指向测试安装；
    # - 两者都没有 → 不应新建 Run\ClassPilot（保持默认不开启）。
    Write-Title "3b. 校验开机自启 Run 值（安装校正）"
    $legacyBanjiMigrated = ($null -ne $script:RunBanjiBefore) -and ([string]$script:RunBanjiBefore).IndexOf("Banji.exe", [StringComparison]::OrdinalIgnoreCase) -ge 0
    $expectRunValue = $null
    if ($null -ne $script:RunClassPilotBefore) {
        $expectRunValue = '"' + (Join-Path $installFull "ClassPilot.exe") + '"'
    } elseif ($legacyBanjiMigrated) {
        $expectRunValue = '"' + (Join-Path $installFull "ClassPilot.exe") + '"'
    }
    $actualRunValue = Get-RegValue $RunKey "ClassPilot"
    if ($null -eq $expectRunValue) {
        Assert-True ($null -eq $actualRunValue) "测试前没有开机自启项时，安装不新建 Run\ClassPilot（实际：$actualRunValue）"
    } else {
        Assert-True ($actualRunValue -eq $expectRunValue) "Run\ClassPilot 已校正为测试安装的 exe（期望：$expectRunValue，实际：$actualRunValue）"
    }
    if ($legacyBanjiMigrated) {
        Assert-True ($null -eq (Get-RegValue $RunKey "Banji")) "旧 Run\Banji 已迁移到 ClassPilot 并删除"
    } else {
        Assert-True ((Get-RegValue $RunKey "Banji") -eq $script:RunBanjiBefore) "不改写无关的 Run\Banji（实际：$(Get-RegValue $RunKey "Banji")）"
    }

    # -----------------------------------------------------------------------
    Write-Title "4. 校验快捷方式"
    Assert-Exists $DesktopLnk "桌面快捷方式 ClassPilot.lnk"
    Assert-Exists (Join-Path $StartMenuFolder "ClassPilot.lnk") "开始菜单 ClassPilot.lnk"
    Assert-Exists (Join-Path $StartMenuFolder "卸载ClassPilot.lnk") "开始菜单 卸载ClassPilot.lnk"

    # -----------------------------------------------------------------------
    Write-Title "5. 校验字体安装（当前用户）"
    foreach ($f in $FontFiles) {
        Assert-Exists (Join-Path $UserFontsDir $f) "用户字体目录：$f"
    }
    foreach ($name in $FontDisplayNames) {
        $value = Get-RegValue $FontKey $name
        Assert-True ((-not [string]::IsNullOrEmpty($value)) -and (Test-Path -LiteralPath $value)) "字体注册项：$name"
    }

    # -----------------------------------------------------------------------
    Write-Title "6. 启动安装后的程序"
    if ($SkipLaunchTest) {
        Write-Host "   （已跳过 -SkipLaunchTest）" -ForegroundColor Yellow
    } else {
        # 用 CLASSPILOT_INSTANCE_SUFFIX 隔离出独立实例：机器上即使还有别的ClassPilot实例（开发调试/无法结束的旧实例），
        # 也不会被单实例机制拦下，可以干净地验证“安装后的 exe 能正常启动”。
        # v1.6 起使用随机后缀，避免与其它并行 QA 的隔离实例撞名（撞名会导致 --cmd exit 被别的实例吃掉、自测卡住）。
        Stop-ClassPilotFromDir $installFull
        Start-Sleep -Milliseconds 400
        $oldSuffix = $env:CLASSPILOT_INSTANCE_SUFFIX
        $testSuffix = "selftest-" + [guid]::NewGuid().ToString("N").Substring(0, 6)
        $env:CLASSPILOT_INSTANCE_SUFFIX = $testSuffix
        try {
            $appProcess = Start-Process -FilePath (Join-Path $installFull "ClassPilot.exe") -PassThru
            Start-Sleep -Seconds 5
            $appProcess.Refresh()
            Assert-True (-not $appProcess.HasExited) "安装后的 ClassPilot.exe 能正常启动并保持运行（隔离实例 $testSuffix）"
            if (-not $appProcess.HasExited) {
                # 用隔离管道让它正常退出；加超时防止并行 QA/单实例干扰导致 -Wait 卡死
                $exitProc = Start-Process -FilePath (Join-Path $installFull "ClassPilot.exe") -ArgumentList "--cmd", "exit" -PassThru -ErrorAction SilentlyContinue
                if ($exitProc -and -not $exitProc.WaitForExit(10000)) {
                    try { $exitProc.Kill() } catch { /* ignore */ }
                }
                Start-Sleep -Milliseconds 1200
                $appProcess.Refresh()
                if (-not $appProcess.HasExited) { Stop-Process -Id $appProcess.Id -Force -ErrorAction SilentlyContinue }
                Start-Sleep -Milliseconds 600
            }
        } finally {
            if ($null -eq $oldSuffix) { Remove-Item Env:\CLASSPILOT_INSTANCE_SUFFIX -ErrorAction SilentlyContinue }
            else { $env:CLASSPILOT_INSTANCE_SUFFIX = $oldSuffix }
        }
    }

    # -----------------------------------------------------------------------
    Write-Title "7. 覆盖安装（幂等性）"
    $reinstallExit = Run-SilentInstaller $installFull
    Assert-True ($reinstallExit -eq 0) "重复安装退出码为 0（实际：$reinstallExit）"
    Assert-Exists (Join-Path $installFull "ClassPilot.exe") "覆盖安装后主程序仍在"
    Assert-Exists $DesktopLnk "覆盖安装后桌面快捷方式仍在"

    # -----------------------------------------------------------------------
    Write-Title "8. 静默卸载"
    if ($KeepInstalled -and $script:FailCount -eq 0) {
        $script:TestStillInstalled = $true
        Write-Host "   （-KeepInstalled：跳过卸载，保留测试安装）" -ForegroundColor Yellow
    } else {
        if ($KeepInstalled) { Write-Host "   自测已有失败项：-KeepInstalled 不保留失败的测试安装，继续卸载并清理…" -ForegroundColor Yellow }
        $uninstallExit = Run-SilentUninstaller $installFull
        Assert-True ($uninstallExit -eq 0) "静默卸载退出码为 0（实际：$uninstallExit）"
        Assert-True (Wait-DirectoryGone $installFull) "安装目录已被清理（含延迟自删除）"

        Write-Title "9. 校验卸载是否清理干净"
        Assert-Missing $installFull "安装目录已删除"
        Assert-Missing $DesktopLnk "桌面快捷方式已删除"
        Assert-Missing $StartMenuFolder "开始菜单文件夹已删除"
        Assert-True ($null -eq (Get-RegValue $UninstallKey "DisplayName")) "卸载信息注册表已删除"
        Assert-True ($null -eq (Get-RegValue $AppKey "InstallPath")) "应用注册表已删除"
        Assert-True ($null -eq (Get-RegValue $RunKey "ClassPilot")) "卸载后 Run\ClassPilot 已清理（测试安装目录）"
        foreach ($f in $FontFiles) {
            Assert-Missing (Join-Path $UserFontsDir $f) "用户字体文件已删除：$f"
        }
        foreach ($name in $FontDisplayNames) {
            Assert-True ($null -eq (Get-RegValue $FontKey $name)) "字体注册项已删除：$name"
        }
        $dataDir = Join-Path $env:APPDATA "ClassPilot"
        Assert-Exists $dataDir "用户数据目录 %APPDATA%\ClassPilot 被保留（卸载不删数据）"
    }
} catch {
    $script:FailCount++
    $script:FailedItems += ("自测中断：" + $_.Exception.Message)
    Write-Host ""
    Write-Host ("   [FAIL] 自测中断：" + $_.Exception.Message) -ForegroundColor Red
} finally {
    if (-not $script:TestStillInstalled) {
        try {
            # 失败时自动卸载测试安装：只有测试目录里确实有卸载程序才调用
            $uninstaller = Join-Path $installFull "卸载ClassPilot.exe"
            if (Test-Path -LiteralPath $uninstaller) {
                try {
                    Write-Host "   清理：静默卸载测试安装…" -ForegroundColor DarkGray
                    $code = Run-SilentUninstaller $installFull
                    [void](Wait-DirectoryGone $installFull 15)
                } catch {
                    Write-Host ("   清理：静默卸载未成功（{0}），改为直接清理测试目录" -f $_.Exception.Message) -ForegroundColor DarkYellow
                }
            }
            Clear-TestEnvironment
            try { Restore-PreTestState } catch { Write-Host ("   恢复测试前状态失败：" + $_.Exception.Message) -ForegroundColor Yellow }
        } catch {
            Write-Host ("   [警告] 清理测试环境失败：" + $_.Exception.Message) -ForegroundColor Yellow
        }
    }
}

# ---------------------------------------------------------------------------
Write-Host ""
Write-Host "  ============================================================" -ForegroundColor DarkYellow
if ($script:FailCount -eq 0) {
    Write-Host ("     自测通过：{0} 项全部 PASS" -f $script:PassCount) -ForegroundColor Green
    $exitCode = 0
} else {
    Write-Host ("     自测失败：PASS {0} 项，FAIL {1} 项" -f $script:PassCount, $script:FailCount) -ForegroundColor Red
    foreach ($item in $script:FailedItems) { Write-Host ("       - " + $item) -ForegroundColor Red }
    $exitCode = 1
}
if ($script:BackupDir) { Write-Host ("     测试前状态备份：{0}" -f $script:BackupDir) -ForegroundColor DarkGray }
Write-Host "  ============================================================" -ForegroundColor DarkYellow
Write-Host ""
exit $exitCode
