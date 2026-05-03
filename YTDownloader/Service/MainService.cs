using JJNET.Utility.Tools;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using YTDownloader.Controller;
using YTDownloader.Model;
using YTDownloader.Tool;

namespace YTDownloader.Service;

public class MainService : IService
{
    private const string OptionListMediaType = "ListMediaType";
    private const string OptionListDownloadStatus = "ListDownloadStatus";
    private static readonly TimeSpan ProgressUpdateInterval = TimeSpan.FromMilliseconds(250);

    private readonly HashSet<long> _canceledDownloadTaskIds = new();
    private readonly object _canceledDownloadTaskIdsLock = new();
    private readonly IConfiguration _config;
    private readonly YtDlpDownloadService _downloadService;
    private readonly ILogger<MainService> _logger;

    private readonly Dictionary<string, HashSet<string>> _reservedDownloadFileNamesByFolder =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<long, ProgressUpdateState> _progressUpdateStates = new();
    private readonly object _progressUpdateStatesLock = new();

    public MainService(
        IConfiguration config,
        YtDlpDownloadService downloadService,
        ILogger<MainService> logger)
    {
        _config = config;
        _downloadService = downloadService;
        _logger = logger;
    }

    public int GetDownloadConcurrencyLimit(ConfigModel settings)
    {
        return Math.Clamp(settings.Thread.MaxCount, 1, 32);
    }

    public string ResolveDownloadFolder(SaveConfigModel save)
    {
        if (!string.IsNullOrWhiteSpace(save.DownloadPath))
        {
            var configuredFolder = GUITool.ResolveAppPath(save.DownloadPath.Trim());
            Directory.CreateDirectory(configuredFolder);
            return configuredFolder;
        }

        var downloadFolder = _config["Path:DownLoadDir"];
        if (string.IsNullOrWhiteSpace(downloadFolder))
            return string.Empty;

        var resolvedFolder = Path.Combine(Environment.CurrentDirectory, downloadFolder.Trim());
        Directory.CreateDirectory(resolvedFolder);
        return resolvedFolder;
    }

    public MainPathValidationResult ValidateConfiguredPaths(string currentDownloadFolder)
    {
        var issues = new List<MainPathValidationIssue>();
        var ytDlpPath = ResolveRelativeAppPath(_config["Path:yt-dlp"]);
        var ffmpegPath = ResolveRelativeAppPath(_config["Path:ffmpeg"]);
        var downloadFolder = currentDownloadFolder;

        if (string.IsNullOrWhiteSpace(ytDlpPath))
            issues.Add(new MainPathValidationIssue("yt-dlp 路徑未在設定中指定。", "配置錯誤"));
        else if (!File.Exists(ytDlpPath))
            issues.Add(new MainPathValidationIssue($"yt-dlp 可執行檔未找到，請確認路徑：{ytDlpPath}", "配置錯誤"));

        if (string.IsNullOrWhiteSpace(ffmpegPath))
            issues.Add(new MainPathValidationIssue("ffmpeg 路徑未在設定中指定。", "配置錯誤"));
        else if (!File.Exists(ffmpegPath))
            issues.Add(new MainPathValidationIssue($"ffmpeg 可執行檔未找到，請確認路徑：{ffmpegPath}", "配置錯誤"));

        if (string.IsNullOrWhiteSpace(downloadFolder))
        {
            downloadFolder = ResolveRelativeAppPath(_config["Path:DownLoadDir"]);
            if (string.IsNullOrWhiteSpace(downloadFolder))
                issues.Add(new MainPathValidationIssue("DownLoadDir 路徑未在設定中指定。", "配置錯誤"));
        }

        if (!string.IsNullOrWhiteSpace(downloadFolder))
            Directory.CreateDirectory(downloadFolder);

        return new MainPathValidationResult(ytDlpPath, ffmpegPath, downloadFolder, issues);
    }

    public async Task<MainDownloadSourceResult> CreateDownloadSourceAsync(
        string url,
        string selectedMediaTypeDisplay,
        string downloadFolder)
    {
        var sourceType = await _downloadService.DetectResourceAsync(url);
        var mediaType = OptionService.GetOptionName(OptionListMediaType, selectedMediaTypeDisplay);
        var mediaTypeDisplay = OptionService.GetOptionDesc(OptionListMediaType, mediaType);

        if (sourceType.IsSingleVideo)
        {
            var playlist = await _downloadService.GetPlaylistVideosAsync(url);
            if (playlist.SkippedCount > 0)
                return MainDownloadSourceResult.SingleVideoUnavailable(sourceType.Title);

            var video = playlist.Videos.FirstOrDefault() ?? throw new Exception("無法取得影片資訊");
            return MainDownloadSourceResult.SingleVideo(new DownloadRequest
            {
                Title = video.Title ?? "未知標題",
                WebpageUrl = url,
                MediaType = mediaType,
                MediaTypeDisplay = mediaTypeDisplay,
                DownloadDir = downloadFolder
            });
        }

        if (sourceType.IsPlaylist)
        {
            return MainDownloadSourceResult.Playlist(
                sourceType.PlaylistTitle,
                sourceType.PlaylistCount,
                mediaType,
                mediaTypeDisplay);
        }

        return MainDownloadSourceResult.Unknown();
    }

    public PreparedDownload PrepareDownload(DownloadRequest request)
    {
        request.FileName = CreateUniqueDownloadFileName(request);
        ReserveDownloadFileName(request);

        var taskId = CreateTaskId();
        DBTool.InsertDownloadHistory(CreateDownloadHistory(taskId, request, "Waiting", "0"));
        return new PreparedDownload(taskId, request);
    }

    public Func<CancellationToken, Task> CreateDownloadAction(
        long taskId,
        DownloadRequest request,
        MainDownloadCallbacks callbacks)
    {
        return async ct =>
        {
            if (ct.IsCancellationRequested || IsDownloadCanceled(taskId))
                return;

            callbacks.UpdateProgress(taskId, 0, "InProgress");

            var result = request.MediaType switch
            {
                "Audio" => await _downloadService.DownloadAudioAsync(
                    request.WebpageUrl,
                    request.DownloadDir,
                    outputTemplate: CreateOutputTemplate(request.FileName),
                    knownTitle: request.Title,
                    onProgress: pct =>
                    {
                        if (!ct.IsCancellationRequested && !IsDownloadCanceled(taskId))
                            callbacks.UpdateProgress(taskId, pct, "InProgress");
                    },
                    cancellationToken: ct),

                "Video" => await _downloadService.DownloadVideoAsync(
                    request.WebpageUrl,
                    request.DownloadDir,
                    outputTemplate: CreateOutputTemplate(request.FileName),
                    knownTitle: request.Title,
                    onProgress: pct =>
                    {
                        if (!ct.IsCancellationRequested && !IsDownloadCanceled(taskId))
                            callbacks.UpdateProgress(taskId, pct, "InProgress");
                    },
                    cancellationToken: ct),

                _ => throw new NotSupportedException($"尚未支援的媒體類型：{request.MediaType}")
            };

            if (ct.IsCancellationRequested)
                return;

            if (result.IsSuccess)
            {
                callbacks.UpdateProgress(taskId, 100, "Complete");
                callbacks.SetActionButton(taskId, "-");
                ClearDownloadCanceled(taskId);
                ClearProgressUpdateState(taskId);
                ReleaseReservedDownloadFileName(request);

                if (request.MediaType == "Audio")
                    CleanVideoStreamsAfterAudioDownload(request);

                callbacks.OnCompleted(taskId);
                return;
            }

            var statusSummary = BuildFailureStatusSummary(result.Message);
            callbacks.UpdateProgress(taskId, 0, $"Fail：{statusSummary}");
            callbacks.SetActionButton(taskId, "重試");
            callbacks.SetStatusTooltip(taskId, result.Message ?? "未知錯誤");
            _logger.LogError("下載失敗 [{Title}]：{Message}", request.Title, result.Message);
        };
    }

    public void MarkDownloadCanceled(long taskId, double percent)
    {
        AddDownloadCanceled(taskId);
        PersistDownloadCanceled(taskId, percent);
    }

    public void AddDownloadCanceled(long taskId)
    {
        lock (_canceledDownloadTaskIdsLock)
        {
            _canceledDownloadTaskIds.Add(taskId);
        }
    }

    public void PersistDownloadCanceled(long taskId, double percent)
    {
        var progress = ToProgressPercent(percent);
        DBTool.UpdateDownloadProgress(taskId, progress, "Cancel");
        ClearProgressUpdateState(taskId);
    }

    public bool IsDownloadCanceled(long taskId)
    {
        lock (_canceledDownloadTaskIdsLock)
        {
            return _canceledDownloadTaskIds.Contains(taskId);
        }
    }

    public void ClearDownloadCanceled(long taskId)
    {
        lock (_canceledDownloadTaskIdsLock)
        {
            _canceledDownloadTaskIds.Remove(taskId);
        }
    }

    public void ClearProgressUpdateState(long taskId)
    {
        lock (_progressUpdateStatesLock)
        {
            _progressUpdateStates.Remove(taskId);
        }
    }

    public bool ShouldApplyProgressUpdate(long taskId, double percent, string statusName)
    {
        if (IsTerminalStatus(statusName))
            return true;

        var roundedPercent = ToProgressPercent(percent);
        var now = DateTime.UtcNow;

        lock (_progressUpdateStatesLock)
        {
            if (!_progressUpdateStates.TryGetValue(taskId, out var state))
            {
                _progressUpdateStates[taskId] = new ProgressUpdateState(roundedPercent, statusName, now);
                return true;
            }

            if (state.Percent == roundedPercent
                && string.Equals(state.StatusName, statusName, StringComparison.OrdinalIgnoreCase))
                return false;

            if (now - state.UpdatedAt < ProgressUpdateInterval
                && !IsImportantProgressBoundary(state.Percent, roundedPercent))
                return false;

            _progressUpdateStates[taskId] = new ProgressUpdateState(roundedPercent, statusName, now);
            return true;
        }
    }

    public void UpdateDownloadProgressInDatabase(long taskId, double percent, string status)
    {
        var progress = ToProgressPercent(percent);
        var databaseStatus = GetDownloadStatusName(status);
        DateTime? completeDateTime = databaseStatus == "Complete" ? DateTime.UtcNow : null;
        DBTool.UpdateDownloadProgress(taskId, progress, databaseStatus, completeDateTime);
    }

    public string CreateDisplayStatus(string status)
    {
        var parts = status.Split('：', 2);
        var statusName = OptionService.GetOptionName(OptionListDownloadStatus, parts[0]);
        var statusDesc = OptionService.GetOptionDesc(OptionListDownloadStatus, statusName);
        return parts.Length == 2 ? $"{statusDesc}：{parts[1]}" : statusDesc;
    }

    public string GetDownloadStatusName(string status)
    {
        return OptionService.GetOptionName(OptionListDownloadStatus, status.Split('：', 2)[0]);
    }

    public string GetWaitingStatusDisplay()
    {
        return OptionService.GetOptionDesc(OptionListDownloadStatus, "Waiting");
    }

    public Color GetStatusBackColor(string status, Color defaultBackColor)
    {
        var statusName = GetDownloadStatusName(status);
        return statusName switch
        {
            "Complete" => Color.FromArgb(200, 240, 200),
            "Fail" => Color.FromArgb(255, 200, 200),
            "InProgress" => Color.FromArgb(230, 240, 255),
            "Pause" => Color.FromArgb(255, 248, 220),
            _ => defaultBackColor
        };
    }

    public void CleanTempFilesBeforeRestart(DownloadTaskController controller)
    {
        var req = controller.OriginalRequest;
        if (req == null
            || string.IsNullOrWhiteSpace(req.DownloadDir)
            || !Directory.Exists(req.DownloadDir))
            return;

        var matchName = string.IsNullOrWhiteSpace(req.FileName)
            ? req.Title
            : Path.GetFileNameWithoutExtension(req.FileName);
        var normalizedTitle = NormalizeForFileMatch(matchName);
        if (string.IsNullOrWhiteSpace(normalizedTitle)) return;

        var videoStreamExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".webm", ".mkv", ".mp4", ".m4a", ".ogg", ".opus", ".flv", ".avi"
        };

        var audioOutputExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".m4a", ".flac", ".wav", ".opus", ".aac"
        };

        var deletedCount = 0;

        foreach (var file in Directory.GetFiles(req.DownloadDir))
        {
            var fileName = Path.GetFileName(file);
            var ext = Path.GetExtension(file);
            var stem = Path.GetFileNameWithoutExtension(file);

            if (!NormalizeForFileMatch(fileName).StartsWith(normalizedTitle, StringComparison.OrdinalIgnoreCase))
                continue;

            if (ext.Equals(".part", StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteTempFile(file, ref deletedCount);
                continue;
            }

            if (req.MediaType == "Audio" && audioOutputExts.Contains(ext))
            {
                var videoStreamExists = videoStreamExts.Any(ve =>
                    File.Exists(Path.Combine(req.DownloadDir, stem + ve)));

                if (videoStreamExists)
                    TryDeleteTempFile(file, ref deletedCount);
            }
        }

        if (deletedCount > 0)
            _logger.LogInformation(
                "重啟前清除 {Count} 個殘留暫存檔（檔名：{FileName}）",
                deletedCount, req.FileName);
        else
            _logger.LogDebug(
                "重啟前未找到需清除的暫存檔（正規化標題：{NTitle}）",
                normalizedTitle);
    }

    public void CleanCanceledDownloadFiles(
        DownloadTaskController controller,
        bool releaseReservedFileName)
    {
        var req = controller.OriginalRequest;
        if (releaseReservedFileName && req != null && !string.IsNullOrWhiteSpace(req.FileName))
            ReleaseReservedDownloadFileName(req);

        if (req == null
            || string.IsNullOrWhiteSpace(req.DownloadDir)
            || !Directory.Exists(req.DownloadDir))
            return;

        var targetFileName = Path.GetFileName(req.FileName);
        if (string.IsNullOrWhiteSpace(targetFileName)) return;

        var normalizedTargetFileName = NormalizeForFileMatch(targetFileName);
        var normalizedTargetStem = NormalizeForFileMatch(Path.GetFileNameWithoutExtension(targetFileName));
        if (string.IsNullOrWhiteSpace(normalizedTargetFileName)
            || string.IsNullOrWhiteSpace(normalizedTargetStem))
            return;

        var deletedCount = 0;
        foreach (var file in Directory.GetFiles(req.DownloadDir))
        {
            var fileName = Path.GetFileName(file);
            var normalizedFileName = NormalizeForFileMatch(fileName);

            if (!IsCanceledDownloadFile(normalizedFileName, normalizedTargetFileName, normalizedTargetStem))
                continue;

            TryDeleteTempFile(file, ref deletedCount);
        }

        if (deletedCount > 0)
            _logger.LogInformation(
                "取消下載後清除 {Count} 個檔案（檔名：{FileName}）",
                deletedCount, req.FileName);
    }

    public void ReleaseReservedDownloadFileName(DownloadRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.DownloadDir) || string.IsNullOrWhiteSpace(req.FileName))
            return;

        GetReservedFileNames(req.DownloadDir).Remove(req.FileName);
    }

    public void Dispose()
    {
    }

    public void Init()
    {
    }

    private void ReserveDownloadFileName(DownloadRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.DownloadDir) || string.IsNullOrWhiteSpace(req.FileName))
            return;

        GetReservedFileNames(req.DownloadDir).Add(req.FileName);
    }

    private string CreateUniqueDownloadFileName(DownloadRequest req)
    {
        var baseName = SanitizeFileName(req.Title);
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = "download";

        var reservedFileNames = GetReservedFileNames(req.DownloadDir);
        var extension = GetDefaultExtension(req.MediaType);
        if (!string.IsNullOrWhiteSpace(extension)
            && baseName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            baseName = Path.GetFileNameWithoutExtension(baseName);

        var candidate = $"{baseName}{extension}";
        var index = 0;

        while (reservedFileNames.Contains(candidate) || File.Exists(Path.Combine(req.DownloadDir, candidate)))
        {
            index++;
            candidate = $"{baseName}({index}){extension}";
        }

        return candidate;
    }

    private HashSet<string> GetReservedFileNames(string downloadDir)
    {
        var key = Path.GetFullPath(downloadDir);
        if (!_reservedDownloadFileNamesByFolder.TryGetValue(key, out var fileNames))
        {
            fileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _reservedDownloadFileNamesByFolder[key] = fileNames;
        }

        return fileNames;
    }

    private void CleanVideoStreamsAfterAudioDownload(DownloadRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.DownloadDir) || !Directory.Exists(req.DownloadDir))
            return;

        var matchName = string.IsNullOrWhiteSpace(req.FileName)
            ? req.Title
            : Path.GetFileNameWithoutExtension(req.FileName);
        var normalizedTitle = NormalizeForFileMatch(matchName);
        if (string.IsNullOrWhiteSpace(normalizedTitle)) return;

        var videoOnlyExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".webm", ".mkv", ".flv", ".avi", ".ts", ".mov"
        };

        var deletedCount = 0;
        foreach (var file in Directory.GetFiles(req.DownloadDir))
        {
            var fileName = Path.GetFileName(file);
            var ext = Path.GetExtension(file);

            if (!NormalizeForFileMatch(fileName)
                    .StartsWith(normalizedTitle, StringComparison.OrdinalIgnoreCase)) continue;
            if (!videoOnlyExts.Contains(ext)) continue;

            TryDeleteTempFile(file, ref deletedCount);
        }

        if (deletedCount > 0)
            _logger.LogInformation(
                "音訊下載完成後清除 {Count} 個殘留串流暫存檔（檔名：{FileName}）",
                deletedCount, req.FileName);
    }

    private void TryDeleteTempFile(string path, ref int count)
    {
        try
        {
            File.Delete(path);
            count++;
            _logger.LogInformation("已刪除暫存檔：{File}", Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            _logger.LogWarning("無法刪除暫存檔 [{File}]：{Msg}", Path.GetFileName(path), ex.Message);
        }
    }

    private static long CreateTaskId()
    {
        return new IDGenerator().GetID("TaskID", "任務編號");
    }

    private static DownloadHistory CreateDownloadHistory(
        long taskId,
        DownloadRequest req,
        string status,
        string? progress = null,
        DateTime? completeDateTime = null)
    {
        return new DownloadHistory
        {
            TaskID = taskId,
            URL = req.WebpageUrl,
            Status = status,
            Title = req.Title,
            FileName = req.FileName,
            Path = req.DownloadDir,
            Progress = progress,
            Type = req.MediaType,
            DownloadDateTime = DateTime.UtcNow,
            CompleteDateTime = completeDateTime
        };
    }

    private static string ResolveRelativeAppPath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return string.Empty;

        return Path.IsPathRooted(relativePath)
            ? relativePath.Trim()
            : Path.Combine(Environment.CurrentDirectory, relativePath.Trim());
    }

    private static string CreateOutputTemplate(string? fileName)
    {
        var nameWithoutExtension = Path.GetFileNameWithoutExtension(fileName);
        return $"{nameWithoutExtension}.%(ext)s";
    }

    private static string GetDefaultExtension(string mediaType)
    {
        return mediaType switch
        {
            "Audio" => ".mp3",
            "Video" => ".mp4",
            _ => string.Empty
        };
    }

    private static string SanitizeFileName(string fileName)
    {
        var invalidChars = Path.GetInvalidFileNameChars().ToHashSet();
        var sanitized = new string(fileName
                .Select(c => invalidChars.Contains(c) ? '_' : c)
                .ToArray())
            .Trim();

        return string.IsNullOrWhiteSpace(sanitized) ? "download" : sanitized;
    }

    private static string NormalizeForFileMatch(string? s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        return new string(s.Select(c => c switch
        {
            '/' or '／' => '_',
            '\\' or '＼' => '_',
            ':' or '：' => '_',
            '*' or '＊' => '_',
            '?' or '？' => '_',
            '"' or '＂' => '_',
            '<' or '＜' => '_',
            '>' or '＞' => '_',
            '|' or '｜' => '_',
            _ => c
        }).ToArray());
    }

    private static bool IsCanceledDownloadFile(
        string normalizedFileName,
        string normalizedTargetFileName,
        string normalizedTargetStem)
    {
        if (string.Equals(normalizedFileName, normalizedTargetFileName, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!IsYtDlpTempFileName(normalizedFileName))
            return false;

        if (normalizedFileName.StartsWith(
                normalizedTargetFileName + ".",
                StringComparison.OrdinalIgnoreCase))
            return true;

        return normalizedFileName.StartsWith(
            normalizedTargetStem + ".",
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsYtDlpTempFileName(string normalizedFileName)
    {
        var tempExts = new[] { ".part", ".ytdl", ".tmp", ".temp" };
        return tempExts.Any(ext =>
            normalizedFileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsImportantProgressBoundary(int oldPercent, int newPercent)
    {
        return newPercent is <= 0 or >= 100
               || Math.Abs(newPercent - oldPercent) >= 5;
    }

    private static bool IsTerminalStatus(string statusName)
    {
        return string.Equals(statusName, "Complete", StringComparison.OrdinalIgnoreCase)
               || string.Equals(statusName, "Fail", StringComparison.OrdinalIgnoreCase)
               || string.Equals(statusName, "Cancel", StringComparison.OrdinalIgnoreCase)
               || string.Equals(statusName, "Pause", StringComparison.OrdinalIgnoreCase);
    }

    private static int ToProgressPercent(double percent)
    {
        return Math.Clamp((int)Math.Round(percent, MidpointRounding.AwayFromZero), 0, 100);
    }

    private static string BuildFailureStatusSummary(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return "未知錯誤";

        if (IsAgeVerificationFailure(message))
            return "需要年齡驗證，請登入 YouTube 或提供 cookies.txt";

        return message
            .Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault() ?? "未知錯誤";
    }

    private static bool IsAgeVerificationFailure(string message)
    {
        return message.Contains("年齡驗證", StringComparison.OrdinalIgnoreCase)
               || message.Contains("Sign in to confirm your age", StringComparison.OrdinalIgnoreCase)
               || message.Contains("age-restricted", StringComparison.OrdinalIgnoreCase)
               || message.Contains("confirm your age", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record ProgressUpdateState(int Percent, string StatusName, DateTime UpdatedAt);
}

public sealed record MainPathValidationResult(
    string YtDlpPath,
    string FfmpegPath,
    string DownloadFolder,
    IReadOnlyList<MainPathValidationIssue> Issues);

public sealed record MainPathValidationIssue(string Message, string Caption);

public sealed record PreparedDownload(long TaskId, DownloadRequest Request);

public sealed record MainDownloadCallbacks(
    Action<long, double, string> UpdateProgress,
    Action<long, string> SetActionButton,
    Action<long, string> SetStatusTooltip,
    Action<long> OnCompleted);

public sealed class MainDownloadSourceResult
{
    private MainDownloadSourceResult(MainDownloadSourceKind kind)
    {
        Kind = kind;
    }

    public MainDownloadSourceKind Kind { get; }
    public DownloadRequest? SingleVideoRequest { get; private init; }
    public string? PlaylistTitle { get; private init; }
    public int? PlaylistCount { get; private init; }
    public string MediaType { get; private init; } = string.Empty;
    public string MediaTypeDisplay { get; private init; } = string.Empty;

    public static MainDownloadSourceResult SingleVideo(DownloadRequest request)
    {
        return new MainDownloadSourceResult(MainDownloadSourceKind.SingleVideo)
        {
            SingleVideoRequest = request
        };
    }

    public static MainDownloadSourceResult SingleVideoUnavailable(string? title)
    {
        return new MainDownloadSourceResult(MainDownloadSourceKind.SingleVideoUnavailable)
        {
            PlaylistTitle = title
        };
    }

    public static MainDownloadSourceResult Playlist(
        string? playlistTitle,
        int? playlistCount,
        string mediaType,
        string mediaTypeDisplay)
    {
        return new MainDownloadSourceResult(MainDownloadSourceKind.Playlist)
        {
            PlaylistTitle = playlistTitle,
            PlaylistCount = playlistCount,
            MediaType = mediaType,
            MediaTypeDisplay = mediaTypeDisplay
        };
    }

    public static MainDownloadSourceResult Unknown()
    {
        return new MainDownloadSourceResult(MainDownloadSourceKind.Unknown);
    }
}

public enum MainDownloadSourceKind
{
    SingleVideo,
    SingleVideoUnavailable,
    Playlist,
    Unknown
}
