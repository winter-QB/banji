param(
    [Parameter(Mandatory = $true)][string]$Title,
    [Parameter(Mandatory = $true)][string]$Out,
    [int]$Padding = 0,
    [int]$Inset = 10,
    [string]$ProcessName = "ClassPilot",
    [switch]$Contains,
    [switch]$ScreenCapture
)

# 只截取指定应用窗口，不拍桌面全屏。
# 默认走 capture-window2.ps1 的 PrintWindow 思路：直接抓窗口自身内容，
# 不抢前台、不临时置顶、不会拍到桌面或其它窗口（隐私安全）；Inset 会裁掉窗口圆角/阴影边缘。
# 仅当 PrintWindow 失败（或显式传 -ScreenCapture）时，才回退到屏幕截图：
# 回退路径会临时置顶/激活目标窗，并在 finally 中恢复原前台窗口与原来的置顶状态。
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class WinCap {
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr lp);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll", EntryPoint="GetWindowLongPtrW", SetLastError=true)] public static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    public struct RECT { public int Left, Top, Right, Bottom; }
    public static bool IsTopmost(IntPtr h) { return (GetWindowLongPtr(h, -20).ToInt64() & 0x8) != 0; }
    public static IntPtr Find(string title, bool contains, string processName) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, l) => {
            if (!IsWindowVisible(h)) return true;
            var sb = new StringBuilder(512);
            GetWindowText(h, sb, 512);
            var t = sb.ToString();
            bool match = contains ? (t.IndexOf(title, StringComparison.OrdinalIgnoreCase) >= 0) : t == title;
            if (!match) return true;
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (pid != 0) {
                try {
                    var p = System.Diagnostics.Process.GetProcessById((int)pid);
                    if (!string.Equals(p.ProcessName, processName, StringComparison.OrdinalIgnoreCase)) return true;
                } catch { return true; }
            }
            found = h; return false;
        }, IntPtr.Zero);
        return found;
    }
}
"@
[WinCap]::SetProcessDpiAwarenessContext([IntPtr]::new(-4)) | Out-Null

$hwnd = [WinCap]::Find($Title, [bool]$Contains, $ProcessName)
if ($hwnd -eq [IntPtr]::Zero) { throw "找不到窗口: $Title" }

function Get-WindowRectOf([IntPtr]$H) {
    $r = New-Object WinCap+RECT
    [WinCap]::GetWindowRect($H, [ref]$r) | Out-Null
    return $r
}
function Test-Usable([int]$W, [int]$H) {
    return ($W -gt [int]$Inset * 2 -and $H -gt [int]$Inset * 2)
}
function Save-CroppedBitmap([System.Drawing.Bitmap]$Source, [int]$CropInset, [string]$Target) {
    $bmp = $Source
    if ($CropInset -gt 0 -and $bmp.Width -gt $CropInset * 2 -and $bmp.Height -gt $CropInset * 2) {
        $crop = New-Object System.Drawing.Rectangle($CropInset, $CropInset, [int]($bmp.Width - $CropInset * 2), [int]($bmp.Height - $CropInset * 2))
        $old = $bmp
        $bmp = $old.Clone($crop, $old.PixelFormat)
        $old.Dispose()
    }
    if ([System.IO.Path]::IsPathRooted($Target)) { $full = [System.IO.Path]::GetFullPath($Target) } else { $full = [System.IO.Path]::GetFullPath((Join-Path (Get-Location) $Target)) }
    $dir = [System.IO.Path]::GetDirectoryName($full)
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $bw = $bmp.Width; $bh = $bmp.Height
    $bmp.Save($full, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return @{ Path = $full; Width = $bw; Height = $bh }
}

# ============================================================================
# 首选：PrintWindow 离屏抓取（不抢前台、不改窗口层级）
# ============================================================================
$printOk = $false
if (-not $ScreenCapture) {
    $rect0 = Get-WindowRectOf $hwnd
    $w0 = [int]$rect0.Right - [int]$rect0.Left
    $h0 = [int]$rect0.Bottom - [int]$rect0.Top
    if ($w0 -gt 0 -and $h0 -gt 0) {
        $bmp0 = New-Object System.Drawing.Bitmap $w0, $h0
        $g0 = [System.Drawing.Graphics]::FromImage($bmp0)
        $hdc0 = $g0.GetHdc()
        try {
            $printOk = [WinCap]::PrintWindow($hwnd, $hdc0, 2)   # PW_RENDERFULLCONTENT
        } finally {
            $g0.ReleaseHdc($hdc0)
            $g0.Dispose()
        }
        if ($printOk) {
            $saved = Save-CroppedBitmap $bmp0 $Inset $Out
            Write-Host ("saved PrintWindow [{0}] -> {1} ({2}x{3})" -f $Title, $saved.Path, $saved.Width, $saved.Height)
            return
        }
        $bmp0.Dispose()
    }
    Write-Warning "PrintWindow 未能抓取窗口 [$Title]，回退到屏幕截图（将临时置顶并在结束后恢复）。"
}

# ============================================================================
# 回退：屏幕截图（只在必要时使用；finally 恢复原前台窗口与置顶状态）
# ============================================================================
$prevForeground = [WinCap]::GetForegroundWindow()
$wasTopmost = [WinCap]::IsTopmost($hwnd)
$restoreFlags = 0x0001 -bor 0x0002 -bor 0x0010 -bor 0x0040  # NOSIZE|NOMOVE|NOACTIVATE|SHOWWINDOW
$topmost = [IntPtr]::new(-1)
$notTopmost = [IntPtr]::new(-2)
$bmp = $null
$g = $null
try {
    [WinCap]::ShowWindow($hwnd, 9) | Out-Null   # SW_RESTORE
    if (-not $wasTopmost) {
        # 临时置顶目标窗口：避免用户其它窗口遮挡导致截到用户内容；finally 恢复
        [WinCap]::SetWindowPos($hwnd, $topmost, 0, 0, 0, 0, $restoreFlags) | Out-Null
    }
    [WinCap]::SetForegroundWindow($hwnd) | Out-Null
    Start-Sleep -Milliseconds 550
    $rect = Get-WindowRectOf $hwnd
    Write-Host ("diag: hwnd={0} title={1} rect={2},{3},{4},{5}" -f $hwnd, $Title, $rect.Left, $rect.Top, $rect.Right, $rect.Bottom)
    $w = [int]$rect.Right - [int]$rect.Left
    $h = [int]$rect.Bottom - [int]$rect.Top
    if ($w -le 0 -or $h -le 0) { throw "窗口尺寸异常: ${w}x${h}" }

    $work = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    $x = [Math]::Max($work.Left, $rect.Left - $Padding + $Inset)
    $y = [Math]::Max($work.Top, $rect.Top - $Padding + $Inset)
    $cw = [Math]::Min($work.Right - $x, $w + $Padding * 2 - $Inset * 2)
    $ch = [Math]::Min($work.Bottom - $y, $h + $Padding * 2 - $Inset * 2)
    if ($cw -le 0 -or $ch -le 0) { throw "截取区域尺寸异常: ${cw}x${ch}" }

    $bmp = New-Object System.Drawing.Bitmap $cw, $ch
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($x, $y, 0, 0, (New-Object System.Drawing.Size($cw, $ch)))
    if ([System.IO.Path]::IsPathRooted($Out)) { $full = [System.IO.Path]::GetFullPath($Out) } else { $full = [System.IO.Path]::GetFullPath((Join-Path (Get-Location) $Out)) }
    $dir = [System.IO.Path]::GetDirectoryName($full)
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $bmp.Save($full, [System.Drawing.Imaging.ImageFormat]::Png)
    Write-Host "saved window [$Title] -> $full (${cw}x${ch})"
} finally {
    # 恢复原置顶状态（原本置顶的不要降级；原本不置顶的才取消置顶）
    if (-not $wasTopmost) {
        try { [WinCap]::SetWindowPos($hwnd, $notTopmost, 0, 0, 0, 0, $restoreFlags) | Out-Null } catch { }
    }
    # 恢复原前台窗口（不抢走用户焦点）
    if ($prevForeground -ne [IntPtr]::Zero -and $prevForeground -ne $hwnd) {
        try { [WinCap]::SetForegroundWindow($prevForeground) | Out-Null } catch { }
    }
    if ($g) { $g.Dispose() }
    if ($bmp) { $bmp.Dispose() }
}
