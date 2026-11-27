# Repository Guidelines

## 專案結構

- `YTDownloader/` 是 .NET 8 WinForms 應用程式。`UI/` 放置表單、Designer 檔及 `.resx` 資源，`Startup/` 負責啟動與 Autofac 註冊。隨附的 `yt-dlp.exe` 和 `ffmpeg.exe` 位於此專案根目錄。
- `YTDownloader.Core/` 存放下載、播放清單、設定、歷史紀錄及資料存取邏輯。將可獨立測試的業務規則放在 Core，表單負責互動與顯示。
- `YTDownloaderTest/` 依服務、控制器、工具及 UI 分類測試。`installer/` 存放 Inno Setup 相關檔案。變更安裝或發行流程時參閱 [發行文件](docs/RELEASE.md)。

## 建置、測試與本機執行

使用 Windows x64 與 .NET 8 SDK，在儲存庫根目錄執行。還原 JJNET 套件時，請先設定 GitHub Packages 來源及具備 `read:packages` 權限的憑證。

- `dotnet restore YTDownloader.sln` 還原 NuGet 相依套件。
- `dotnet build YTDownloader.sln -c Release --no-restore` 建置整個方案。
- `dotnet test YTDownloaderTest/YTDownloaderTest.csproj -c Release --no-build` 執行已建置的測試。
- `dotnet run --project YTDownloader/YTDownloader.csproj` 啟動桌面應用程式。

## 程式碼風格與命名

C# 使用四個空格縮排及檔案範圍命名空間。型別和方法使用 `PascalCase`，參數和區域變數使用 `camelCase`，私有欄位使用 `_camelCase`。新增型別時各自使用獨立檔案。文件、註解及 XML 文件註解使用繁體中文。介面或依賴變更應維持既有呼叫相容性。新增或替換相依套件時，確認授權允許免費商用，排除 GPL、AGPL、LGPL 等可能要求開放原始碼的授權。

## 測試指引

使用 NUnit。測試類別命名為 `被測型別Test`，案例可採 `方法_情境_預期結果`，例如 `UpdateLimit_IncreaseLimit_ReleasesWaitingTask`。修改行為時，驗證主要路徑、邊界與失敗情境。可用 `--collect "XPlat Code Coverage"` 收集覆蓋率，目前 CI 未設定最低門檻。

## 提交與 Pull Request

Git 歷史採簡短主旨，曾混用中英文。新提交使用繁體中文，例如「修正取消下載後的暫存檔清理」。功能與修正的 PR 以 `develop` 為目標，讓 Windows CI 執行建置與測試。PR 說明變更原因、影響範圍及驗證結果，有相關議題時附上連結。變更畫面時附上截圖。
