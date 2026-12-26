param(
    [string]$Mode = "light",
    [string]$Placement = "TopLeftHorizontal",
    [Parameter(Mandatory = $true)][string]$Out,
    [string]$ProcessPathLike = "",
    [string]$PreviewTime = "2026-11-10 10:35"
)

# 专注态便签截图：先用局部中性背景盖住那块区域，再把便签窗口置顶，最后只截该区域。
# 不拍全屏桌面；仅用于开发/更新文档。
# v1.15：不再写死 2520x1680 和开发机路径——屏幕范围取 PrimaryScreen.WorkingArea，
# 开发实例匹配路径从本脚本所在仓库推导（tools\ 的上一级就是仓库根，默认匹配其 src\ClassPilot\bin）。
$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot
$binRoot = Join-Path $repoRoot "src\ClassPilot\bin"
if ([string]::IsNullOrWhiteSpace($ProcessPathLike)) { $ProcessPathLike = $binRoot }

$envNames = @("CLASSPILOT_INSTANCE_SUFFIX", "CLASSPILOT_PET_PREVIEW_TIME", "CLASSPILOT_FOCUS_NOTE_QA")
$savedEnv = @{}
foreach ($n in $envNames) { $savedEnv[$n] = [Environment]::GetEnvironmentVariable($n, "Process") }

$dataDir = Join-Path $env:APPDATA "ClassPilot-qa-focusnote-shot"
$bd = $null
try {
    $env:CLASSPILOT_INSTANCE_SUFFIX = "focusnote-shot"
    $env:CLASSPILOT_PET_PREVIEW_TIME = $PreviewTime
    $env:CLASSPILOT_FOCUS_NOTE_QA = $Placement
    if (Test-Path -LiteralPath $dataDir) { Remove-Item -LiteralPath $dataDir -Recurse -Force -ErrorAction SilentlyContinue }
    # 只结束本仓库 bin 下的开发实例（不碰用户安装版或其它目录里的实例）
    Get-Process ClassPilot -ErrorAction SilentlyContinue | Where-Object {
        $_.Path -and $_.Path.StartsWith($ProcessPathLike, [StringComparison]::OrdinalIgnoreCase)
    } | Stop-Process -Force -ErrorAction SilentlyContinue
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "qa.ps1") restart | Out-Null
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "qa.ps1") cmd --cmd seed-demo | Out-Null
    Start-Sleep -Seconds 3

    Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    Add-Type @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class FocusNoteWin {
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr lp);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  public struct RECT { public int L, T, R, B; }
  public static IntPtr Find(string title, string pathLike) {
    IntPtr found = IntPtr.Zero;
    EnumWindows((h, l) => {
      var sb = new StringBuilder(256);
      GetWindowText(h, sb, 256);
      if (!IsWindowVisible(h) || sb.ToString() != title) return true;
      if (!string.IsNullOrEmpty(pathLike)) {
        uint pid; GetWindowThreadProcessId(h, out pid);
        if (pid == 0) return true;
        try {
          var p = System.Diagnostics.Process.GetProcessById((int)pid);
          if (p.MainModule.FileName.IndexOf(pathLike, StringComparison.OrdinalIgnoreCase) < 0) return true;
        } catch { return true; }
      }
      found = h; return false;
    }, IntPtr.Zero);
    return found;
  }
}
"@
    [FocusNoteWin]::SetProcessDpiAwarenessContext([IntPtr]::new(-4)) | Out-Null
    $hwnd = [FocusNoteWin]::Find("ClassPilotTimetable", $ProcessPathLike)
    if ($hwnd -eq [IntPtr]::Zero) { throw "找不到开发实例的 ClassPilotTimetable 窗口（匹配路径：$ProcessPathLike）" }
    $r = New-Object FocusNoteWin+RECT
    [FocusNoteWin]::GetWindowRect($hwnd, [ref]$r) | Out-Null
    Write-Host "note rect: $($r.L),$($r.T) - $($r.R),$($r.B)"

    # 按主屏实际工作区裁剪（适配任意分辨率/缩放，不再写死 2520x1680）
    $work = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    $topFlags = 0x0001 -bor 0x0002 -bor 0x0010 -bor 0x0040
    $bx = [Math]::Max($work.Left, $r.L - 120); $by = [Math]::Max($work.Top, $r.T - 120)
    $bw = [Math]::Max(1, [Math]::Min($work.Right - $bx, ($r.R - $r.L) + 240))
    $bh = [Math]::Max(1, [Math]::Min($work.Bottom - $by, ($r.B - $r.T) + 240))
    $bd = Start-Process -FilePath "powershell" -ArgumentList @(
        "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $PSScriptRoot "backdrop.ps1"),
        "-Mode", $Mode, "-X", "$bx", "-Y", "$by", "-Width", "$bw", "-Height", "$bh"
    ) -PassThru -WindowStyle Hidden
    # 只认本脚本启动的背景窗（MainWindowHandle），不按标题命中别人的窗口
    $bdHwnd = [IntPtr]::Zero
    for ($i = 0; $i -lt 80 -and $bdHwnd -eq [IntPtr]::Zero; $i++) {
        Start-Sleep -Milliseconds 100
        if ($bd.HasExited) { break }
        try { $bd.Refresh(); $bdHwnd = $bd.MainWindowHandle } catch { $bdHwnd = [IntPtr]::Zero }
    }
    if ($bdHwnd -eq [IntPtr]::Zero) { throw "中性背景窗口未启动（为避免截到桌面，已中止）" }
    # 背景窗是 Topmost：把便签窗口再压回最上层
    [FocusNoteWin]::SetWindowPos($hwnd, [IntPtr]::new(-1), 0, 0, 0, 0, $topFlags) | Out-Null
    Start-Sleep -Milliseconds 700

    $x = [Math]::Max($work.Left, $r.L - 50); $y = [Math]::Max($work.Top, $r.T - 50)
    $cw = [Math]::Max(1, [Math]::Min($work.Right - $x, ($r.R - $r.L) + 100))
    $ch = [Math]::Max(1, [Math]::Min($work.Bottom - $y, ($r.B - $r.T) + 100))
    $bmp = New-Object System.Drawing.Bitmap $cw, $ch
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($x, $y, 0, 0, (New-Object System.Drawing.Size($cw, $ch)))
    $full = if ([System.IO.Path]::IsPathRooted($Out)) { [System.IO.Path]::GetFullPath($Out) } else { [System.IO.Path]::GetFullPath((Join-Path $repoRoot $Out)) }
    $dir = [System.IO.Path]::GetDirectoryName($full)
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $bmp.Save($full, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    Write-Host "saved $full (${cw}x${ch})"
} finally {
    if ($bd -and -not $bd.HasExited) { try { Stop-Process -Id $bd.Id -Force -ErrorAction SilentlyContinue } catch { } }
    try { & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "qa.ps1") stop | Out-Null } catch { }
    foreach ($n in $envNames) {
        if ($null -eq $savedEnv[$n]) { [Environment]::SetEnvironmentVariable($n, $null, "Process") }
        else { [Environment]::SetEnvironmentVariable($n, $savedEnv[$n], "Process") }
    }
    Start-Sleep -Milliseconds 400
    if (Test-Path -LiteralPath $dataDir) { Remove-Item -LiteralPath $dataDir -Recurse -Force -ErrorAction SilentlyContinue }
}
