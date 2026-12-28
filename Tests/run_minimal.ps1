# 自動発射 MOD だけ（＋Harmony・DLC）で -quicktest 起動する。ゲームを閉じたら ModsConfig を元に戻す。
# 使い方: powershell -File run_minimal.ps1 [-Keep id1,id2]   （-Keep で一緒に入れたい MOD の packageId を足せる）
param([string[]]$Keep = @())
$rw  = "C:\Program Files (x86)\Steam\steamapps\common\RimWorld"
$cfg = "$env:USERPROFILE\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Config"
$logs = "$env:USERPROFILE\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Logs"
$mc  = "$cfg\ModsConfig.xml"
if(Get-Process RimWorld -ErrorAction SilentlyContinue) { "RimWorld が起動中なので中止"; exit 1 }

$stamp = Get-Date -Format "yyyyMMdd_HHmmss"
$backup = "$cfg\ModsConfig.xml.bak_${stamp}_before_minimal"
Copy-Item $mc $backup -Force
$orig = (Get-FileHash $mc -Algorithm MD5).Hash
"ModsConfig を退避: $backup"

# ユーザーのプレイ中のログを退避（起動のたびに回されて消えるため）
$logBak = "$env:TEMP\rw_log_backup_$stamp"; New-Item -ItemType Directory -Force $logBak | Out-Null
foreach($f in "Player.log","Player-prev.log") { if(Test-Path "$logs\$f") { Copy-Item "$logs\$f" $logBak -Force } }
"Player.log を退避: $logBak"

$txt = [IO.File]::ReadAllText($mc)
$version = [regex]::Match($txt, "<version>.*?</version>").Value
$known = [regex]::Match($txt, "(?s)<knownExpansions>.*?</knownExpansions>").Value
$Keep = @($Keep | Where-Object { $_ })
$ids = @("brrainz.harmony","ludeon.rimworld","ludeon.rimworld.royalty","ludeon.rimworld.ideology","ludeon.rimworld.biotech","ludeon.rimworld.anomaly","ludeon.rimworld.odyssey") + $Keep + @("barbedwire.launchscheduler")
$li = ($ids | ForEach-Object { "    <li>$($_.ToLower())</li>" }) -join "`r`n"
$new = "<?xml version=`"1.0`" encoding=`"utf-8`"?>`r`n<ModsConfigData>`r`n  $version`r`n  <activeMods>`r`n$li`r`n  </activeMods>`r`n  $known`r`n</ModsConfigData>"
[IO.File]::WriteAllText($mc, $new, (New-Object Text.UTF8Encoding($false)))
"このテストで有効な MOD: " + ($ids -join ", ")

$p = Start-Process -FilePath "$rw\RimWorld.exe" -ArgumentList "-quicktest" -WorkingDirectory $rw -PassThru
"pid=" + $p.Id
try { $p.WaitForExit() }
finally {
  Start-Sleep -Seconds 3
  Copy-Item $backup $mc -Force
  "ゲーム終了。ModsConfig を元に戻した: " + ((Get-FileHash $mc -Algorithm MD5).Hash -eq $orig)
}
