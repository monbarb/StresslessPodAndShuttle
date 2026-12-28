# 自動発射 MOD の場面テスト：テスト版 DLL を入れて -quicktest で起動、終わったら本番 DLL と ModsConfig を必ず戻す
param([string]$Name = "lsauto1", [string]$Dll = "", [string]$Only = "", [string[]]$Disable = @(), [switch]$Minimal, [string[]]$Dlc = @("royalty","ideology","biotech","anomaly","odyssey"), [string]$SavePath = "", [int]$TimeoutSec = 900)
# -SavePath: クイックテストの代わりにセーブのコピーを開いて試す（テスト版はオートセーブ・手動セーブを止める）。元のセーブは渡さないこと
$sp = "$env:TEMP\ls_autotest"; New-Item -ItemType Directory -Force $sp | Out-Null
if($Dll -eq "") { $Dll = "$sp\ls_autotest.dll" }
$rw = "C:\Program Files (x86)\Steam\steamapps\common\RimWorld"
$target = "$rw\Mods\StresslessPodAndShuttle\Assemblies\LaunchScheduler.dll"
$release = "$sp\ls_release_current.dll"
$mc = "$env:USERPROFILE\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Config\ModsConfig.xml"
if(Get-Process RimWorld -ErrorAction SilentlyContinue) { "RimWorld is running - abort"; exit 1 }
$orig = (Get-FileHash $mc -Algorithm MD5).Hash
Copy-Item $mc "$sp\ModsConfig.lsauto_backup.xml" -Force
if($Disable.Count -gt 0) {
  $txt = [IO.File]::ReadAllText($mc)
  foreach($id in $Disable) { $txt = [Text.RegularExpressions.Regex]::Replace($txt, "\s*<li>" + [Text.RegularExpressions.Regex]::Escape($id) + "</li>", "") ; "disabled for this run: $id" }
  [IO.File]::WriteAllText($mc, $txt, (New-Object Text.UTF8Encoding($false)))
}
if($Minimal) {
  # Harmony・本体・DLC・このMODだけにする（他のMODの影響を除く）。終わったら上の退避から戻る
  $txt = [IO.File]::ReadAllText($mc)
  $ver = [regex]::Match($txt, "<version>.*?</version>").Value
  $known = [regex]::Match($txt, "(?s)<knownExpansions>.*?</knownExpansions>").Value
  # -Dlc で入れるDLCを選べる（none = 本体だけ）
  $ids = @("brrainz.harmony","ludeon.rimworld") + @($Dlc | Where-Object { $_ -and $_ -ne "none" } | ForEach-Object { "ludeon.rimworld.$_" }) + @("barbedwire.launchscheduler")
  $li = ($ids | ForEach-Object { "    <li>$_</li>" }) -join "`r`n"
  [IO.File]::WriteAllText($mc, "<?xml version=`"1.0`" encoding=`"utf-8`"?>`r`n<ModsConfigData>`r`n  $ver`r`n  <activeMods>`r`n$li`r`n  </activeMods>`r`n  $known`r`n</ModsConfigData>", (New-Object Text.UTF8Encoding($false)))
  "minimal mods for this run: " + ($ids -join ", ")
}
Copy-Item $target $release -Force
Copy-Item $Dll $target -Force
$dir = "$sp\$Name"
New-Item -ItemType Directory -Force $dir | Out-Null
foreach($f in "result.txt","done.txt","shot_now.txt") { if(Test-Path "$dir\$f") { Clear-Content "$dir\$f" } }
foreach($v in "PT_PERFTEST","PT_FORGETEST","LS_PODTEST","PT_DUNGEONPRISONERTEST","PT_DUELTEST","CNL_TEST","LN_BIRTHTEST","PT_MANATEST") { Remove-Item "Env:$v" -ErrorAction SilentlyContinue }
$env:LS_AUTOTEST = $dir
$env:LS_AUTOTEST_ONLY = $Only
$env:LS_AUTOTEST_SAVE = $SavePath
# ユーザーのプレイ中のログを退避（起動のたびに回されて消える）
$logs = "$env:USERPROFILE\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Logs"
$logBak = "$sp\userlog_" + (Get-Date -Format "yyyyMMdd_HHmmss"); New-Item -ItemType Directory -Force $logBak | Out-Null
foreach($f in "Player.log","Player-prev.log") { if(Test-Path "$logs\$f") { Copy-Item "$logs\$f" $logBak -Force } }
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class W6 { [DllImport("user32.dll")] public static extern bool SetProcessDPIAware(); [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r); [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f); public struct RECT { public int L, T, R, B; } }
"@
[W6]::SetProcessDPIAware() | Out-Null
if($SavePath -ne "") { $p = Start-Process -FilePath "$rw\RimWorld.exe" -WorkingDirectory $rw -PassThru }
else { $p = Start-Process -FilePath "$rw\RimWorld.exe" -ArgumentList "-quicktest" -WorkingDirectory $rw -PassThru }
$p.Id | Out-File "$sp\$Name.pid"
"pid=" + $p.Id
$last = ""
$sw = [Diagnostics.Stopwatch]::StartNew()
try {
while(-not $p.HasExited -and $sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
  Start-Sleep -Milliseconds 500
  if(Test-Path "$dir\shot_now.txt") {
    $tag = (Get-Content "$dir\shot_now.txt" -Raw)
    if($tag -and $tag.Trim() -ne $last) {
      $last = $tag.Trim(); Start-Sleep -Milliseconds 300
      $p.Refresh(); $h = $p.MainWindowHandle
      $r = New-Object W6+RECT; [W6]::GetWindowRect($h, [ref]$r) | Out-Null
      $bmp = New-Object System.Drawing.Bitmap ($r.R - $r.L), ($r.B - $r.T)
      $g = [System.Drawing.Graphics]::FromImage($bmp); $hdc = $g.GetHdc(); [W6]::PrintWindow($h, $hdc, 2) | Out-Null; $g.ReleaseHdc($hdc)
      $bmp.Save("$sp\${Name}_$last.png"); "shot $last"
    }
  }
  if(Test-Path "$dir\done.txt") { if((Get-Content "$dir\done.txt" -Raw) -match "done") { Start-Sleep -Seconds 2; break } }
}
} finally {
if(-not $p.HasExited) { Stop-Process -Id $p.Id -Confirm:$false }
Start-Sleep -Seconds 3
Copy-Item $release $target -Force
Copy-Item "$sp\ModsConfig.lsauto_backup.xml" $mc -Force
}
"elapsed " + [int]$sw.Elapsed.TotalSeconds + "s"
Get-Content -Encoding UTF8 "$dir\result.txt"
# 起動から終了までのログ全体の ERROR（場面の外、MOD の読み込み時なども含む）
$plog = "$env:USERPROFILE\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Logs\Player.log"
$errs = @(Select-String -Path $plog -Pattern " ERROR " -Encoding UTF8)
"Player.log の ERROR: " + $errs.Count
$errs | Select-Object -First 5 | ForEach-Object { "  " + $_.Line.Substring(0, [Math]::Min(300, $_.Line.Length)) }
"modsconfig restored: " + ((Get-FileHash $mc -Algorithm MD5).Hash -eq $orig) + " / release dll restored: " + ((Get-FileHash $target -Algorithm MD5).Hash -eq (Get-FileHash $release -Algorithm MD5).Hash)
