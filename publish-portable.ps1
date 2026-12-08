$ErrorActionPreference = "Stop"
$env:PATH = "C:\Program Files\dotnet;" + $env:PATH

$root = $PSScriptRoot
$distRoot = Join-Path $root "dist"
$portableDir = Join-Path $distRoot "LiteWebAppMaker"
$stageRoot = Join-Path $distRoot "_stage"
$stageDir = Join-Path $stageRoot "LiteWebAppMaker"
$runnerTempDir = Join-Path $distRoot "_runner_publish_tmp"
$studioBuildTempDir = Join-Path $distRoot "_studio_build_tmp"
$zipPath = Join-Path $distRoot "LiteWebAppMaker-Portable-win-x64.zip"

Write-Host "Preparing staging directories..."
if (Test-Path $stageRoot) { Remove-Item $stageRoot -Recurse -Force }
if (Test-Path $runnerTempDir) { Remove-Item $runnerTempDir -Recurse -Force }
if (Test-Path $studioBuildTempDir) { Remove-Item $studioBuildTempDir -Recurse -Force }
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

Write-Host "1/3 Publishing LiteWebApp.Runner (self-contained win-x64)..."
dotnet publish (Join-Path $root "src\LiteWebApp.Runner\LiteWebApp.Runner.csproj") `
    -c Release -r win-x64 --self-contained true `
    -p:Platform=x64 -p:DebugType=None -p:DebugSymbols=false `
    -o $runnerTempDir
if ($LASTEXITCODE -ne 0) { throw "Runner publish failed." }

Write-Host "2/3 Publishing LiteWebApp.Studio (self-contained win-x64 + Windows App SDK self-contained)..."
dotnet publish (Join-Path $root "src\LiteWebApp.Studio\LiteWebApp.Studio.csproj") `
    -c Release -r win-x64 --self-contained true `
    -p:Platform=x64 -p:DebugType=None -p:DebugSymbols=false `
    -p:OutputPath="$studioBuildTempDir\" `
    -o $stageDir
if ($LASTEXITCODE -ne 0) { throw "Studio publish failed." }

Write-Host "3/3 Merging Runner into Studio folder to share one .NET 8 runtime..."
$staleRunnerSubdir = Join-Path $stageDir "Runner"
if (Test-Path $staleRunnerSubdir) { Remove-Item $staleRunnerSubdir -Recurse -Force }

$runnerFilesToMerge = @(
    "LiteWebApp.Runner.exe",
    "LiteWebApp.Runner.dll",
    "LiteWebApp.Runner.deps.json",
    "LiteWebApp.Runner.runtimeconfig.json",
    "Microsoft.Web.WebView2.Core.dll",
    "WebView2Loader.dll"
)
foreach ($f in $runnerFilesToMerge) {
    $src = Join-Path $runnerTempDir $f
    if (Test-Path $src) {
        Copy-Item $src -Destination (Join-Path $stageDir $f) -Force
    }
}

$runnerNativeLoader = Join-Path $runnerTempDir "runtimes\win-x64\native\WebView2Loader.dll"
if (Test-Path $runnerNativeLoader) {
    $destNativeDir = Join-Path $stageDir "runtimes\win-x64\native"
    New-Item -ItemType Directory -Path $destNativeDir -Force | Out-Null
    Copy-Item $runnerNativeLoader -Destination (Join-Path $destNativeDir "WebView2Loader.dll") -Force
}

Get-ChildItem $stageDir -Recurse -Include *.pdb, *.xml | Remove-Item -Force -ErrorAction SilentlyContinue
Remove-Item $runnerTempDir -Recurse -Force
if (Test-Path $studioBuildTempDir) { Remove-Item $studioBuildTempDir -Recurse -Force }

$readme = @"
============================================================
LiteWebApp Studio — 輕量網頁應用程式製作器（免安裝綠色版）
============================================================

【系統需求】
- Windows 10 (2004 / 19041 以上) 或 Windows 11（64 位元）
- Microsoft Edge WebView2 Runtime（Windows 11 與已更新的 Windows 10 均已內建）
- 不需要安裝 .NET 8 或 Windows App Runtime（已全部內建於本資料夾）

【首次使用步驟】
1. 請先將整個 LiteWebAppMaker 資料夾解壓縮並放到「固定不會移動」的位置
   （例如：C:\Apps\LiteWebAppMaker 或 D:\Tools\LiteWebAppMaker）。
2. 雙擊執行 LiteWebApp.Studio.exe。
3. 輸入任意網站網址（可選「自訂圖示」或建立後隨時點「更改圖示」）-> 點擊「建立開始選單應用程式」。
4. 之後即可直接從 Windows 開始選單搜尋並啟動該網頁應用程式！

【網頁 App 快捷鍵、半透明右鍵與左側滑出選單】
- 半透明右鍵選單：可在 Studio 自訂每個 App 要顯示的項目（上下頁／重整、複製貼上、連結操作、複製當前頁面網址、全螢幕、手機版網頁、縮放網頁）
- 左側邊緣滑出面板（最大化或全螢幕時生效）：觸控從左緣往右滑，或滑鼠游標停留在螢幕最左緣約 0.5 秒（可在 Studio 調整）即可平滑滑出半透明面板，內含常用功能與「本次瀏覽紀錄」
- 手勢設定：可在 Studio 針對每個 App 切換「停用左滑／右滑觸發上一頁／下一頁」
- F5 / Ctrl+R ：重新整理
- Alt + 左 / 右鍵 ：上一頁 / 下一頁
- F11 ：切換全螢幕

【如何將已建立的 App 清單搬到另一台電腦】
1. 複製舊電腦的資料夾：%LOCALAPPDATA%\LiteWebAppMaker\Icons
   以及檔案：%LOCALAPPDATA%\LiteWebAppMaker\apps.json
2. 貼到新電腦的 %LOCALAPPDATA%\LiteWebAppMaker\ 下。
3. 在新電腦打開 LiteWebApp.Studio.exe，點擊各 App 右側的「重建開始選單捷徑」按鈕即可。
"@
Set-Content -Path (Join-Path $stageDir "使用說明.txt") -Value $readme -Encoding UTF8

Write-Host "Creating portable ZIP archive..."
Compress-Archive -Path $stageDir -DestinationPath $zipPath -CompressionLevel Optimal -Force

$dirMB = [math]::Round(((Get-ChildItem $stageDir -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), 1)
$zipMB = [math]::Round(((Get-Item $zipPath).Length / 1MB), 1)

# Try to update unpacked dist\LiteWebAppMaker if not locked by a running instance
$syncedUnpacked = $false
try {
    if (Test-Path $portableDir) { Remove-Item $portableDir -Recurse -Force -ErrorAction Stop }
    Move-Item -Path $stageDir -Destination $portableDir -Force -ErrorAction Stop
    Remove-Item $stageRoot -Recurse -Force -ErrorAction SilentlyContinue
    $syncedUnpacked = $true
}
catch {
    Write-Host "NOTE: dist\LiteWebAppMaker is currently in use by a running LiteWebApp instance."
    Write-Host "      Fresh ZIP has been created and latest unpacked files are ready at: $stageDir"
}

Write-Host "DONE! Portable folder: $dirMB MB | ZIP archive: $zipMB MB | Unpacked synced: $syncedUnpacked"
Write-Host "ZIP: $zipPath"
