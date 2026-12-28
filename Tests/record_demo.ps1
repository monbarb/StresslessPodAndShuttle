param(
    [Parameter(Mandatory = $true)]
    [ValidateSet("pod_board", "shuttle_return", "shuttle_launch")]
    [string]$Mode,
    [int]$TimeoutSec = 180,
    [int]$Fps = 15,
    [string]$OutDir = "D:\@@Main_Archive\10_My-Data\rimworld_mods\StresslessPodAndShuttle\docs\videos"
)

$ErrorActionPreference = "Stop"
$rw = "C:\Program Files (x86)\Steam\steamapps\common\RimWorld"
$target = "$rw\Mods\StresslessPodAndShuttle\Assemblies\LaunchScheduler.dll"
$mc = "$env:USERPROFILE\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Config\ModsConfig.xml"
$root = Split-Path -Parent $PSScriptRoot
$sp = "$env:TEMP\ls_demo"
$demoDll = "$sp\ls_demo.dll"
$releaseBak = "$sp\ls_release_bak.dll"
$mcBak = "$sp\ModsConfig_bak.xml"
$runDir = "$sp\run_$Mode"
$framesDir = "$sp\frames_$Mode"

if (Get-Process RimWorldWin64,RimWorld -ErrorAction SilentlyContinue) {
    throw "RimWorld is running - abort"
}

New-Item -ItemType Directory -Force $sp, $runDir, $OutDir | Out-Null
if (Test-Path $framesDir) { Remove-Item -Recurse -Force $framesDir }
New-Item -ItemType Directory -Force $framesDir | Out-Null
foreach ($f in "record_start.txt", "done.txt") {
    $fp = Join-Path $runDir $f
    if (Test-Path $fp) { Remove-Item -Force $fp }
}

# Build demo DLL (Source + Tests\LSDemoTest.cs)
$harmony = "C:\Program Files (x86)\Steam\steamapps\workshop\content\294100\2009463077\1.7\Assemblies\0Harmony.dll"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$refs = @()
foreach ($d in "System.Runtime","netstandard","System.Private.CoreLib","System.Collections","System.Collections.NonGeneric","System.Linq","System.Core","mscorlib","System.Reflection","System.Reflection.Primitives","System.Diagnostics.Process","System.Runtime.Extensions","UnityStubs","Waylith","Waylith.UnityCompat","Assembly-CSharp") {
    $p = Join-Path $rw "$d.dll"
    if (Test-Path $p) { $refs += "-r:$p" }
}
$refs += "-r:$harmony"
$src = @(Get-ChildItem "$root\Source" -Filter *.cs | ForEach-Object FullName)
& $csc -nologo -target:library -optimize -nostdlib -noconfig -warn:2 "-out:$demoDll" @refs @src "$root\Tests\LSDemoTest.cs"
if ($LASTEXITCODE -ne 0) { throw "Demo DLL build failed" }

# Backup release DLL and ModsConfig
$origMcHash = (Get-FileHash $mc -Algorithm MD5).Hash
$origDllHash = (Get-FileHash $target -Algorithm MD5).Hash
Copy-Item $target $releaseBak -Force
Copy-Item $mc $mcBak -Force

# Minimal ModsConfig (Harmony + DLC + LaunchScheduler)
$txt = [IO.File]::ReadAllText($mc)
$ver = [regex]::Match($txt, "<version>.*?</version>").Value
$known = [regex]::Match($txt, "(?s)<knownExpansions>.*?</knownExpansions>").Value
$ids = @("brrainz.harmony","ludeon.rimworld","ludeon.rimworld.royalty","ludeon.rimworld.ideology","ludeon.rimworld.biotech","ludeon.rimworld.anomaly","ludeon.rimworld.odyssey","barbedwire.launchscheduler")
$li = ($ids | ForEach-Object { "    <li>$_</li>" }) -join "`r`n"
[IO.File]::WriteAllText($mc, "<?xml version=`"1.0`" encoding=`"utf-8`"?>`r`n<ModsConfigData>`r`n  $ver`r`n  <activeMods>`r`n$li`r`n  </activeMods>`r`n  $known`r`n</ModsConfigData>", (New-Object Text.UTF8Encoding($false)))

Copy-Item $demoDll $target -Force
$env:LS_DEMO_DIR = $runDir
$env:LS_DEMO_MODE = $Mode
$env:LS_DEMO_CLEAN = "1"

Add-Type -AssemblyName System.Drawing
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class WinCap {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
    public struct RECT { public int L, T, R, B; }
}
"@
[WinCap]::SetProcessDPIAware() | Out-Null

$p = Start-Process -FilePath "$rw\RimWorld.exe" -ArgumentList "-quicktest" -WorkingDirectory $rw -PassThru
Write-Host "[$Mode] started pid=$($p.Id)"
$recording = $false
$frame = 0
$sw = [Diagnostics.Stopwatch]::StartNew()
$frameMs = [int](1000 / $Fps)

try {
    while (-not $p.HasExited -and $sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
        if (-not $recording -and (Test-Path "$runDir\record_start.txt")) {
            $recording = $true
            Write-Host "[$Mode] recording started at $([int]$sw.Elapsed.TotalSeconds)s"
        }
        if ($recording) {
            $t0 = $sw.ElapsedMilliseconds
            $p.Refresh()
            $h = $p.MainWindowHandle
            if ($h -ne [IntPtr]::Zero) {
                $r = New-Object WinCap+RECT
                if ([WinCap]::GetWindowRect($h, [ref]$r)) {
                    $w = $r.R - $r.L
                    $hh = $r.B - $r.T
                    if ($w -gt 100 -and $hh -gt 100) {
                        $bmp = New-Object System.Drawing.Bitmap $w, $hh
                        $g = [System.Drawing.Graphics]::FromImage($bmp)
                        $hdc = $g.GetHdc()
                        [WinCap]::PrintWindow($h, $hdc, 2) | Out-Null
                        $g.ReleaseHdc($hdc)
                        $g.Dispose()
                        # Scale down to 1280x720 for much faster capture & silky smooth MP4
                        $small = New-Object System.Drawing.Bitmap 1280, 720
                        $sg = [System.Drawing.Graphics]::FromImage($small)
                        $sg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBilinear
                        $sg.DrawImage($bmp, 0, 0, 1280, 720)
                        $sg.Dispose()
                        $bmp.Dispose()
                        $small.Save((Join-Path $framesDir ("f_{0:D5}.png" -f $frame)), [System.Drawing.Imaging.ImageFormat]::Png)
                        $small.Dispose()
                        $frame++
                    }
                }
            }
            if (Test-Path "$runDir\done.txt") {
                Write-Host "[$Mode] done marker seen ($frame frames)"
                break
            }
            $spent = $sw.ElapsedMilliseconds - $t0
            if ($spent -lt $frameMs) { Start-Sleep -Milliseconds ($frameMs - $spent) }
        } else {
            Start-Sleep -Milliseconds 300
        }
    }
} finally {
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Confirm:$false }
    Start-Sleep -Seconds 2
    Copy-Item $releaseBak $target -Force
    Copy-Item $mcBak $mc -Force
    Remove-Item Env:LS_DEMO_DIR, Env:LS_DEMO_MODE, Env:LS_DEMO_CLEAN -ErrorAction SilentlyContinue
}

$mcOk = ((Get-FileHash $mc -Algorithm MD5).Hash -eq $origMcHash)
$dllOk = ((Get-FileHash $target -Algorithm MD5).Hash -eq $origDllHash)
Write-Host "[$Mode] frames=$frame | mcRestored=$mcOk | dllRestored=$dllOk"

if ($frame -gt 5) {
    $mp4 = Join-Path $OutDir "$Mode.mp4"
    $ffmpeg = (Get-Command ffmpeg).Source
    & $ffmpeg -y -framerate $Fps -i (Join-Path $framesDir "f_%05d.png") -vf "pad=ceil(iw/2)*2:ceil(ih/2)*2" -c:v libx264 -pix_fmt yuv420p -crf 20 -movflags +faststart $mp4
    if ($LASTEXITCODE -ne 0) { throw "ffmpeg failed" }
    $mb = [math]::Round((Get-Item $mp4).Length / 1MB, 2)
    Write-Host "[$Mode] saved MP4: $mp4 ($mb MB)"
} else {
    throw "Not enough frames captured ($frame)"
}
