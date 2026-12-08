# LiteWebAppMaker

輕量級 Windows 網頁應用程式製作器（**WinUI 3 Studio ＋ 純 Win32 WebView2 單實例共用核心**），輸入網址即可一鍵建立出現在 Windows 開始選單的獨立網頁應用程式，並針對低功耗／低端設備（如 Intel Pentium 4425Y、8GB RAM）進行順暢度與省電調校。

---

## 核心特色

* **WinUI 3 現代化製作器（`LiteWebApp.Studio`）**
  * 輸入網址自動擷取網站標題、Manifest 與高畫質 Favicon 並轉為多尺寸 `.ico`。
  * 支援建立前「自訂圖示」與建立後隨時「更改應用程式圖示」（自動更新開始選單捷徑並刷新 Windows 圖示快取）。
  * 可逐一勾選每個 App 要啟用的右鍵選單與側邊滑出面板項目、滑鼠左緣暫留延遲（預設 0.5 秒）及是否停用左右滑動翻頁手勢。
* **超輕量純 Win32 單實例核心（`LiteWebApp.Runner`）**
  * 不載入 WinUI / WPF / WinForms，所有網頁 App 透過 Named Pipe 共用**同一個 `CoreWebView2Environment`**（永遠只起一套 Browser / GPU / Network 程序），關閉最後一個視窗後徹底退場（0% 背景殘留）。
  * **動態前景／背景記憶體調校**：前景維持 `Normal` 確保捲動與影片順暢，切至背景改為 `Low`，最小化超過設定時間自動 `TrySuspendAsync()`（0% CPU）＋ 回收實體記憶體工作集。
  * **免擴充套件原生層廣告與追蹤器攔截**：在進入 V8 引擎前直接攔截常見廣告與追蹤腳本，大幅減輕低功耗 CPU 負擔。
  * **共用登入與 Windows SSO**：預設在各 LiteWebApp 間共用登入狀態（登入一次 Google 即可通用），亦支援單獨開啟獨立 Profile 隔離帳號。
* **半透明毛玻璃右鍵選單與左側邊緣滑出面板**
  * 完整相容 YouTube / Google Docs 等 Trusted Types 嚴格安全政策網站。
  * 右鍵選單具備平滑淡入淡出動畫，包含上下頁／重整、複製貼上、連結操作、**複製當前頁面網址**、**全螢幕 (F11)**、**手機版網頁**、**縮放網頁（記憶比例）**。
  * 支援 HTML5 影片全螢幕（YouTube 等影片網站按下全螢幕自動切換無邊框全螢幕）。
  * 視窗最大化或全螢幕時，從螢幕左側邊緣觸控右滑或滑鼠暫留（預設 0.5 秒）可平滑滑出半透明面板，內含常用操作與**本次瀏覽紀錄**（點選即可跳回）。

---

## 快速使用（免安裝綠色版）

直接從本專案的 **[Releases](../../releases)** 下載 `LiteWebAppMaker-Portable-win-x64.zip`：

1. 解壓縮到一個固定不會再移動的位置（例如 `C:\Apps\LiteWebAppMaker`）。
2. 雙擊 `LiteWebApp.Studio.exe` 即可開始建立開始選單網頁應用程式。
3. 目標電腦僅需 Windows 10 (2004 / 19041 以上) 或 Windows 11 64 位元與系統內建 WebView2 Runtime（**無需額外安裝 .NET 8 或 Windows App Runtime**）。

---

## 從原始碼建置

需求：`.NET 8 SDK`（Windows x64）

```powershell
# 一般建置
dotnet build LiteWebAppMaker.sln -c Release -p:Platform=x64

# 一鍵打包免安裝綠色版（輸出至 dist\LiteWebAppMaker-Portable-win-x64.zip）
powershell -ExecutionPolicy Bypass -File .\publish-portable.ps1
```

## 專案結構

```text
LiteWebAppMaker/
├── LiteWebAppMaker.sln
├── publish-portable.ps1            # 一鍵打包自包含免安裝綠色版與 ZIP
└── src/
    ├── LiteWebApp.Shared/          # 設定檔模型、網站資訊擷取、ICO 生成、開始選單 COM 捷徑、原生攔截清單
    ├── LiteWebApp.Runner/          # 純 Win32 + WebView2 單實例共用核心、半透明浮層與左側滑出面板
    └── LiteWebApp.Studio/          # WinUI 3 應用程式製作與管理介面
```
---

## 協作者與致謝

* **專案發起與需求規劃**：[@ziHuanTzeng](https://github.com/ziHuanTzeng)
* **AI 協作開發（架構設計、WinUI 3 / Win32 WebView2 實作與除錯）**：Antigravity (Google DeepMind)
