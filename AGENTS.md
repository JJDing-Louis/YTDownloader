# Repository Guidelines

## 專案結構與責任

- `YTDownloader.Core/` 管理下載、播放清單、設定與 SQLite 歷史紀錄。共用業務邏輯放在 Core，介面負責互動與呈現。
- `YTDownloader/` 是現有的 .NET 8 WinForms 應用程式。`UI/` 存放表單及 `.resx` 資源，`Startup/` 負責組裝服務。此專案也包含 Windows 版 `yt-dlp.exe` 和 `ffmpeg.exe`。
- `YTDownloader.Avalonia/` 是開發中的跨平台介面。`Views/` 存放 `.axaml`、`ViewModels/` 存放畫面狀態、`Assets/` 存放圖示等資源。主視窗目前只顯示歡迎文字，下載流程尚未接入。
- 測試分為 `YTDownloaderTest/` 和 `YTDownloader.AvaloniaTest/`。修改 Inno Setup 安裝程式或發行流程時，參閱 [發行指南](docs/RELEASE.md)。

## 建置與本機執行

在儲存庫根目錄使用 .NET 8 SDK。還原 JJNET 私有套件前，設定 GitHub Packages 來源及具備 `read:packages` 權限的憑證。憑證請存放於本機安全設定或 CI Secrets。

- macOS 使用 `dotnet build YTDownloader.Mac.slnf -c Release` 建置 Core、Avalonia 與 MSTest 專案。
- Windows 使用 `dotnet build YTDownloader.sln -c Release` 建置完整方案。
- 使用 `dotnet run --project YTDownloader.Avalonia/YTDownloader.Avalonia.csproj` 啟動 Avalonia。要在 Windows 啟動 WinForms，改用 `dotnet run --project YTDownloader/YTDownloader.csproj`。

## 程式碼風格與命名

C# 使用四個空格縮排及檔案範圍命名空間。型別與方法採 `PascalCase`，區域變數與參數採 `camelCase`，私有欄位採 `_camelCase`。每個新型別使用獨立檔案，文件與註解使用繁體中文。新增相依套件須確認可免費商用，排除 GPL、AGPL、LGPL 等可能要求開放原始碼的授權。

## 測試指引

- Windows 執行 `dotnet test YTDownloaderTest/YTDownloaderTest.csproj -c Release`。此專案使用 NUnit 和 NUnit.Analyzers，可加上 `--collect "XPlat Code Coverage"` 收集覆蓋率。現有 CI 未設最低門檻。
- Avalonia 測試使用 `dotnet test YTDownloader.AvaloniaTest/YTDownloader.AvaloniaTest.csproj -c Release`。目前只有空白 MSTest 範例，Windows CI 只執行 NUnit 專案。
- 測試類別採 `被測型別Test`，案例採 `方法_情境_預期結果`。行為變更應驗證正常、邊界與失敗情境。

## 提交與 Pull Request

既有提交主旨簡短，曾混用中英文。新提交使用繁體中文，例如「接入 Avalonia 下載進度」。功能與修正的 PR 以 `develop` 為目標，說明影響範圍、驗證平台及結果。有相關議題時附上連結，畫面變更附上截圖。
