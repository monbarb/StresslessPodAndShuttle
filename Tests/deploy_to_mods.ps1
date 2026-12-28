# 開発リポジトリから RimWorld の Mods\StresslessPodAndShuttle へ配布ファイルだけをクリーン同期するスクリプト
# 使い方: powershell -ExecutionPolicy Bypass -File Tests\deploy_to_mods.ps1
# - .git / .gitignore / Tests はコピーしない（Mods 側に残っていたら削除する）
# - Steam Workshop 初回公開後に作成される About\PublishedFileId.txt は消さずに保持する
param(
    [string]$TargetDir = "C:\Program Files (x86)\Steam\steamapps\common\RimWorld\Mods\StresslessPodAndShuttle"
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot

if (-not (Test-Path "$RepoRoot\About\About.xml")) {
    throw "Repo root not found: $RepoRoot"
}

if (Get-Process RimWorld -ErrorAction SilentlyContinue) {
    throw "RimWorld is running. Close RimWorld before deploying."
}

New-Item -ItemType Directory -Force -Path $TargetDir | Out-Null

# 配布対象フォルダをミラー同期（About の PublishedFileId.txt だけ除外して保護）
$releaseDirs = @("About", "Assemblies", "Defs", "Languages", "Source", "Textures")
foreach ($dir in $releaseDirs) {
    $src = Join-Path $RepoRoot $dir
    $dst = Join-Path $TargetDir $dir
    if (-not (Test-Path $src)) {
        continue
    }
    $roboArgs = @($src, $dst, "/MIR", "/NFL", "/NDL", "/NJH", "/NJS", "/NC", "/NS")
    if ($dir -eq "About") {
        $roboArgs += @("/XF", "PublishedFileId.txt")
    }
    & robocopy @roboArgs | Out-Null
    if ($LASTEXITCODE -ge 8) {
        throw "robocopy failed for $dir (exit code $LASTEXITCODE)"
    }
}

# 配布対象ルートファイル
$releaseFiles = @("README.md")
foreach ($file in $releaseFiles) {
    $srcFile = Join-Path $RepoRoot $file
    if (Test-Path $srcFile) {
        Copy-Item -Path $srcFile -Destination (Join-Path $TargetDir $file) -Force
    }
}

# 配布不要物（.git / .gitignore / Tests 等）が Mods 側に残っていれば削除
$removePaths = @(".git", ".gitignore", "Tests")
foreach ($rel in $removePaths) {
    $p = Join-Path $TargetDir $rel
    if (Test-Path -LiteralPath $p) {
        Remove-Item -LiteralPath $p -Recurse -Force
    }
}

Write-Output "Deployed clean mod files to: $TargetDir"
Get-ChildItem -Force $TargetDir | Select-Object Name, PSIsContainer | Format-Table -AutoSize
