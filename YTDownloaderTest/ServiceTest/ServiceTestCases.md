# Service Test Cases

## MainService

| Case | 驗證重點 |
| --- | --- |
| 下載併發數限制 | `Thread.MaxCount` 小於 1 時回傳 1，大於 32 時回傳 32。 |
| 下載目錄解析 | `Save.DownloadPath` 會解析為完整路徑並建立資料夾。 |
| 外部工具路徑驗證 | `yt-dlp` / `ffmpeg` 不存在時回傳 UI 可顯示的錯誤訊息。 |
| 狀態顯示轉換 | `Fail：reason` 轉為 `失敗：reason`，保留詳細原因。 |
| 進度更新節流 | 相同任務、相同百分比、相同狀態的連續回報不重複套用。 |
| 終態進度更新 | `Complete` 等終態不被節流擋下。 |
| 失敗摘要 | 年齡驗證錯誤轉成中文提示。 |
| 下載任務準備 | 產生唯一檔名並寫入 `Waiting` DownloadHistory。 |
| 取消任務 | 寫入 `Cancel` 狀態與四捨五入後進度。 |

## PlaylistHandlerService

| Case | 驗證重點 |
| --- | --- |
| 建立播放清單下載請求 | UI 顯示文字可轉回媒體類型 Name，並套用下載目錄。 |
| 過濾無 URL 項目 | 不建立缺少 `WebpageUrl` 的下載請求。 |
| 媒體類型顯示 fallback | 未帶入顯示文字時由媒體類型 Name 回推 Description。 |
| 無效播放清單網址 | service 捕捉例外並回傳失敗結果，不讓 UI 直接承接例外。 |
