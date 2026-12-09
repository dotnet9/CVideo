param([string]$OutPath = "C:\Users\Administrator\AppData\Local\Temp\cvideo-live3.png")
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public struct RECT { public int L, T, R, B; }
public static class U32 {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
}
"@
$proc = Get-Process CVideo -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $proc -or $proc.MainWindowHandle -eq 0) { Write-Output "no window"; exit 1 }
[U32]::SetForegroundWindow($proc.MainWindowHandle) | Out-Null
Start-Sleep -Milliseconds 900
$r = New-Object RECT
[U32]::GetWindowRect($proc.MainWindowHandle, [ref]$r) | Out-Null
$w = $r.R - $r.L
$h = $r.B - $r.T
$bmp = New-Object System.Drawing.Bitmap($w, $h)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($r.L, $r.T, 0, 0, $bmp.Size) | Out-Null
$fs = [System.IO.File]::Create($OutPath)
$bmp.Save($fs, [System.Drawing.Imaging.ImageFormat]::Png)
$fs.Flush()
$fs.Close()
$g.Dispose()
$bmp.Dispose()
Write-Output ("saved $w x $h -> $OutPath exists=" + (Test-Path $OutPath))
