#requires -version 5.1
<#
.SYNOPSIS
    生成桌面统一发布目录 `Desktop\ClassPilot-Releases\ClassPilot vX.Y.Z Release`（英文资产名：安装程序 / 便携版 / README / 发布说明 / LICENSE / SHA256SUMS / 截图）。

.DESCRIPTION
    先运行 build\build.ps1 生成 dist 产物，再运行本脚本。版本号自动从 src\ClassPilot\ClassPilot.csproj 读取；
    读取失败或格式无效会直接报错退出（不再回退到旧版本号），并校验 dist 安装程序/便携版内 exe 的版本与 csproj 一致。
    v1.4.0 起发布文件夹内的资产使用**英文文件名**（可直接传到 GitHub Release / 网盘），
    需要旧版中文文件名时加 -ChineseNames。

    输出目录安全（v1.15 起）：
      - 默认写到桌面 ClassPilot-Releases\ClassPilot vX.Y.Z Release；
      - 已存在的输出目录只有在“看起来是本项目 Release 输出”（含 VERSION.txt / SHA256SUMS.txt /
        ClassPilot-*.exe 等标记，且顶层只有发布文件与 assets）时才会被自动清空重建；否则拒绝并提示换目录或加 -Force；
      - 显式 -OutDir 不在默认发布父目录下时，交互式会二次确认；非交互模式必须显式加 -Force。

    用法：
      powershell -ExecutionPolicy Bypass -File build\make-desktop-release.ps1
      powershell -ExecutionPolicy Bypass -File build\make-desktop-release.ps1 -OutDir "D:\发布\ClassPilot"
      powershell -ExecutionPolicy Bypass -File build\make-desktop-release.ps1 -NoScreenshots
      powershell -ExecutionPolicy Bypass -File build\make-desktop-release.ps1 -ChineseNames
      powershell -ExecutionPolicy Bypass -File build\make-desktop-release.ps1 -OutDir "D:\发布\ClassPilot" -Force

    输出目录（默认桌面）：
      ClassPilot-Releases\ClassPilot vX.Y.Z Release\
      ├─ ClassPilot-Setup-X.Y.Z.exe
      ├─ ClassPilot-Portable-X.Y.Z.zip
      ├─ README.md
      ├─ RELEASE_NOTES-vX.Y.Z.md
      ├─ LICENSE.txt
      ├─ SHA256SUMS.txt
      ├─ VERSION.txt
      └─ assets\screenshots\*.png
#>
param(
    [string]$OutDir = "",
    [switch]$NoScreenshots,
    [switch]$ChineseNames,
    [switch]$Force
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

# ---- 版本号：以主工程 csproj 为准（失败即报错，不再回退 1.7.0）-----------------------
$projectPath = Join-Path $root "src\ClassPilot\ClassPilot.csproj"
if (-not (Test-Path -LiteralPath $projectPath)) {
    throw "找不到主工程文件：$projectPath，无法读取版本号。"
}
try {
    [xml]$mainProjectXml = Get-Content -LiteralPath $projectPath -Raw
    $versionNode = $mainProjectXml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1
} catch {
    throw "读取 src\ClassPilot\ClassPilot.csproj 失败：$($_.Exception.Message)"
}
if (-not $versionNode -or [string]::IsNullOrWhiteSpace([string]$versionNode.Version)) {
    throw "无法从 src\ClassPilot\ClassPilot.csproj 读取 <Version>，已中止（不会使用回退版本号）。"
}
$version = ([string]$versionNode.Version).Trim()
if ($version -notmatch '^\d+\.\d+\.\d+([\-+][0-9A-Za-z\.\-]+)?$') {
    throw "src\ClassPilot\ClassPilot.csproj 的版本号格式无效：$version（期望 SemVer，如 1.14.1）"
}
$baseVersion = ([regex]::Match($version, '^\d+\.\d+\.\d+')).Value

# ---- 输出目录：默认父目录 / 显式 -OutDir 的二次确认 --------------------------------
$desktop = [Environment]::GetFolderPath("Desktop")
$defaultParent = $null
if (-not [string]::IsNullOrWhiteSpace($desktop)) { $defaultParent = Join-Path $desktop "ClassPilot-Releases" }

if ([string]::IsNullOrWhiteSpace($OutDir)) {
    if (-not $defaultParent) { throw "无法定位桌面目录，请用 -OutDir 指定输出目录。" }
    $OutDir = Join-Path $defaultParent ("ClassPilot v{0} Release" -f $version)
} else {
    $OutDir = [System.IO.Path]::GetFullPath($OutDir)
    $insideDefaultParent = $false
    if ($defaultParent) {
        $parentFull = [System.IO.Path]::GetFullPath($defaultParent).TrimEnd('\') + '\'
        $outFull = $OutDir.TrimEnd('\') + '\'
        if ($outFull.StartsWith($parentFull, [StringComparison]::OrdinalIgnoreCase)) { $insideDefaultParent = $true }
    }
    if (-not $insideDefaultParent) {
        if (-not $Force) {
            $interactive = $false
            try { $interactive = [Environment]::UserInteractive -and -not [Console]::IsInputRedirected } catch { $interactive = $false }
            if (-not $interactive) {
                throw "输出目录不在默认发布父目录（$defaultParent）下：$OutDir。非交互模式下必须显式加 -Force 才能写入该目录。"
            }
            Write-Host ""
            Write-Host ("输出目录不在默认发布目录（{0}）下：" -f $defaultParent) -ForegroundColor Yellow
            Write-Host ("   {0}" -f $OutDir) -ForegroundColor Yellow
            $answer = Read-Host "确认把发布文件写入这个目录吗？(y/N)"
            if ($answer -notmatch '^(y|yes)$') { throw "已取消：未确认自定义输出目录 $OutDir" }
        } else {
            Write-Host ("   自定义输出目录（-Force 已确认）：{0}" -f $OutDir) -ForegroundColor Yellow
        }
    }
}
$OutDir = [System.IO.Path]::GetFullPath($OutDir)

# ---- 资产文件名（英文；-ChineseNames 保留旧命名）----------------------------------
if ($ChineseNames) {
    $installerName = "ClassPilot安装程序.exe"
    $portableName  = "ClassPilot-便携版.zip"
    $licenseName   = "HarmonyOS_Sans_LICENSE.txt"
    $infoName      = "版本信息.txt"
} else {
    $installerName = "ClassPilot-Setup-{0}.exe" -f $version
    $portableName  = "ClassPilot-Portable-{0}.zip" -f $version
    $licenseName   = "LICENSE.txt"
    $infoName      = "VERSION.txt"
}
$releaseName = "RELEASE_NOTES-v{0}.md" -f $version

function Write-Step([string]$Text) { Write-Host ""; Write-Host ("== " + $Text) -ForegroundColor Cyan }
function Write-Ok([string]$Text) { Write-Host ("   OK  " + $Text) -ForegroundColor Green }
function Format-Size([long]$Bytes) {
    if ($Bytes -ge 1GB) { return ("{0:N2} GB" -f ($Bytes / 1GB)) }
    if ($Bytes -ge 1MB) { return ("{0:N1} MB" -f ($Bytes / 1MB)) }
    if ($Bytes -ge 1KB) { return ("{0:N0} KB" -f ($Bytes / 1KB)) }
    return "$Bytes B"
}
function Get-NormalizedProductVersion([string]$ExePath) {
    $info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($ExePath)
    foreach ($raw in @($info.ProductVersion, $info.FileVersion)) {
        if ([string]::IsNullOrWhiteSpace($raw)) { continue }
        $m = [regex]::Match([string]$raw, '^\d+\.\d+\.\d+')
        if ($m.Success) { return $m.Value }
    }
    return $null
}
function Test-IsProjectReleaseOutput([string]$Dir) {
    if (-not (Test-Path -LiteralPath $Dir -PathType Container)) { return $false }
    $entries = @(Get-ChildItem -LiteralPath $Dir -Force -ErrorAction SilentlyContinue)
    if ($entries.Count -eq 0) { return $false }
    $markers = @($entries | Where-Object {
        -not $_.PSIsContainer -and (
            $_.Name -in @("VERSION.txt", "版本信息.txt", "SHA256SUMS.txt") -or
            $_.Name -like "ClassPilot-*.exe" -or $_.Name -eq "ClassPilot安装程序.exe" -or
            $_.Name -like "RELEASE_NOTES-v*.md"
        )
    })
    if ($markers.Count -eq 0) { return $false }
    $allowedFile = '^(VERSION\.txt|版本信息\.txt|SHA256SUMS\.txt|README\.md|LICENSE\.txt|HarmonyOS_Sans_LICENSE\.txt|RELEASE_NOTES-v.+\.md|ClassPilot-.+\.(exe|zip)|ClassPilot安装程序\.exe|ClassPilot-便携版\.zip)$'
    foreach ($e in $entries) {
        if ($e.PSIsContainer) {
            if ($e.Name -ne "assets") { return $false }
        } elseif ($e.Name -notmatch $allowedFile) {
            return $false
        }
    }
    return $true
}

# ---- 输入文件检查 ----------------------------------------------------------------
$installer = Join-Path $root "dist\ClassPilot安装程序.exe"
$portable  = Join-Path $root "dist\ClassPilot-便携版.zip"
$readme    = Join-Path $root "README.md"
$release   = Join-Path $root $releaseName
$license   = Join-Path $root "src\ClassPilot\Assets\Docs\HarmonyOS_Sans_LICENSE.txt"
$shotsDir  = Join-Path $root "assets\screenshots"

Write-Step "检查发布素材（v$version）"
$required = @(
    @{ Path = $installer; Name = "安装程序 dist\ClassPilot安装程序.exe" },
    @{ Path = $portable;  Name = "便携版 dist\ClassPilot-便携版.zip" },
    @{ Path = $readme;    Name = "README.md" },
    @{ Path = $release;   Name = $releaseName },
    @{ Path = $license;   Name = "字体许可证 HarmonyOS_Sans_LICENSE.txt" }
)
foreach ($item in $required) {
    if (-not (Test-Path -LiteralPath $item.Path)) {
        throw "缺少发布素材：$($item.Name)（$($item.Path)）。请先运行 build\build.ps1。"
    }
    Write-Ok ("{0}（{1}）" -f $item.Name, (Format-Size (Get-Item -LiteralPath $item.Path).Length))
}
if ($NoScreenshots -eq $false -and -not (Test-Path -LiteralPath $shotsDir)) {
    throw "缺少截图目录 assets\screenshots（README 需要）。如确实不需要可用 -NoScreenshots。"
}

# ---- 校验 dist 产物版本与 csproj 一致 ---------------------------------------------
Write-Step "校验 dist 产物版本（csproj：$baseVersion）"
$installerVersion = Get-NormalizedProductVersion $installer
if ($installerVersion -ne $baseVersion) {
    throw "dist\ClassPilot安装程序.exe 的版本（$installerVersion）与 csproj 版本（$baseVersion）不一致，请重新运行 build\build.ps1。"
}
Write-Ok ("安装程序 ProductVersion = {0}" -f $installerVersion)

Add-Type -AssemblyName System.IO.Compression.FileSystem
$portableVersion = $null
$tmpExe = Join-Path ([System.IO.Path]::GetTempPath()) ("classpilot-vercheck-" + [guid]::NewGuid().ToString("N").Substring(0, 8) + ".exe")
try {
    $zip = [System.IO.Compression.ZipFile]::OpenRead($portable)
    try {
        $entry = $zip.Entries | Where-Object { $_.FullName -eq "ClassPilot.exe" } | Select-Object -First 1
        if (-not $entry) { throw "dist\ClassPilot-便携版.zip 里没有找到 ClassPilot.exe，无法校验版本。" }
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $tmpExe, $true)
    } finally {
        $zip.Dispose()
    }
    $portableVersion = Get-NormalizedProductVersion $tmpExe
} finally {
    if (Test-Path -LiteralPath $tmpExe) { Remove-Item -LiteralPath $tmpExe -Force -ErrorAction SilentlyContinue }
}
if ($portableVersion -ne $baseVersion) {
    throw "dist\ClassPilot-便携版.zip 内 ClassPilot.exe 的版本（$portableVersion）与 csproj 版本（$baseVersion）不一致，请重新运行 build\build.ps1。"
}
Write-Ok ("便携版 ClassPilot.exe ProductVersion = {0}" -f $portableVersion)

# ---- 准备输出目录（只清空确认属于本项目的 Release 输出，否则需 -Force）--------------
Write-Step "准备输出目录"
if (Test-Path -LiteralPath $OutDir) {
    if (-not (Test-Path -LiteralPath $OutDir -PathType Container)) {
        throw "输出路径已存在且不是目录：$OutDir"
    }
    $existing = @(Get-ChildItem -LiteralPath $OutDir -Force -ErrorAction SilentlyContinue)
    if ($existing.Count -eq 0) {
        Write-Host "   输出目录已存在且为空，直接使用。" -ForegroundColor DarkGray
    } elseif (Test-IsProjectReleaseOutput $OutDir) {
        Write-Host ("   已存在且确认是 ClassPilot 发布输出目录，清空重建：" + $OutDir) -ForegroundColor Yellow
        Remove-Item -LiteralPath $OutDir -Recurse -Force
    } elseif ($Force) {
        Write-Host ("   [警告] 已存在且不像 ClassPilot 发布输出目录，但指定了 -Force，将递归删除：" + $OutDir) -ForegroundColor Yellow
        Remove-Item -LiteralPath $OutDir -Recurse -Force
    } else {
        throw "输出目录已存在且不像 ClassPilot 发布输出（缺少 VERSION.txt / SHA256SUMS.txt / ClassPilot-*.exe 等标记，或含有其它文件）：$OutDir。为避免误删已中止；请换一个目录，或在确认后显式加 -Force。"
    }
}
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
$shotsOut = Join-Path $OutDir "assets\screenshots"
if (-not $NoScreenshots) { New-Item -ItemType Directory -Path $shotsOut -Force | Out-Null }
Write-Ok $OutDir

# ---- 复制文件 --------------------------------------------------------------------
Write-Step "复制发布文件"
Copy-Item -LiteralPath $installer -Destination (Join-Path $OutDir $installerName) -Force
Copy-Item -LiteralPath $portable  -Destination (Join-Path $OutDir $portableName) -Force
Copy-Item -LiteralPath $readme    -Destination (Join-Path $OutDir "README.md") -Force
Copy-Item -LiteralPath $release   -Destination (Join-Path $OutDir $releaseName) -Force
Copy-Item -LiteralPath $license   -Destination (Join-Path $OutDir $licenseName) -Force
if (-not $NoScreenshots) {
    Copy-Item -Path (Join-Path $shotsDir "*.png") -Destination $shotsOut -Force
    Write-Ok ("截图 {0} 张 → assets\screenshots" -f @(Get-ChildItem $shotsOut -File).Count)
}
Write-Ok ("{0} / {1} / README.md / {2} / {3}" -f $installerName, $portableName, $releaseName, $licenseName)

# ---- SHA256SUMS ------------------------------------------------------------------
Write-Step "生成 SHA256SUMS.txt"
$sumLines = @()
$hashTargets = @($installerName, $portableName, "README.md", $releaseName, $licenseName)
foreach ($name in $hashTargets) {
    $path = Join-Path $OutDir $name
    if (-not (Test-Path -LiteralPath $path)) { continue }
    $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    $sumLines += ("{0}  {1}" -f $hash, $name)
}
if (-not $NoScreenshots) {
    Get-ChildItem $shotsOut -File | Sort-Object Name | ForEach-Object {
        $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $sumLines += ("{0}  assets/screenshots/{1}" -f $hash, $_.Name)
    }
}
$sumFile = Join-Path $OutDir "SHA256SUMS.txt"
Set-Content -LiteralPath $sumFile -Value $sumLines -Encoding UTF8
Write-Ok ("SHA256SUMS.txt（{0} 个文件）" -f $sumLines.Count)

# ---- 版本信息 --------------------------------------------------------------------
$installerSize = (Get-Item -LiteralPath $installer).Length
$portableSize = (Get-Item -LiteralPath $portable).Length
$info = @(
    "ClassPilot v$version 发布文件夹",
    "",
    ("生成时间：{0}" -f (Get-Date -Format "yyyy-MM-dd HH:mm:ss")),
    ("版本号：v{0}" -f $version),
    ("安装程序：{0}（{1}）" -f $installerName, (Format-Size $installerSize)),
    ("便携版：{0}（{1}）" -f $portableName, (Format-Size $portableSize)),
    "数据目录：%APPDATA%\ClassPilot（升级/卸载不会删除）",
    ("字体许可证：{0}" -f $licenseName),
    "校验：SHA256SUMS.txt",
    "",
    ("安装：双击 {0}，按提示下一步即可（无需管理员权限）。" -f $installerName),
    "SmartScreen 提示：点「更多信息」→「仍要运行」。",
    "升级：直接运行新安装程序覆盖安装，数据保留。"
)
Set-Content -LiteralPath (Join-Path $OutDir $infoName) -Value $info -Encoding UTF8
Write-Ok $infoName

# ---- 完成 ------------------------------------------------------------------------
Write-Step "发布文件夹已生成"
$files = @(Get-ChildItem -LiteralPath $OutDir -Recurse -File)
$total = ($files | Measure-Object Length -Sum).Sum
Write-Host ("   路径：" + $OutDir) -ForegroundColor White
Write-Host ("   文件：{0} 个，合计 {1}" -f $files.Count, (Format-Size $total)) -ForegroundColor White
Write-Host ""
Write-Host "   文件夹结构：" -ForegroundColor DarkGray
Get-ChildItem -LiteralPath $OutDir | ForEach-Object {
    if ($_.PSIsContainer) { Write-Host ("     " + $_.Name + "\") -ForegroundColor DarkGray }
    else { Write-Host ("     " + $_.Name + "  (" + (Format-Size $_.Length) + ")") -ForegroundColor DarkGray }
}
Write-Host ""

exit 0
