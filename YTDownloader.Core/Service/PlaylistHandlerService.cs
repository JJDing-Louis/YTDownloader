using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using YTDownloader.Model;

namespace YTDownloader.Service;

public class PlaylistHandlerService : IService
{
    private const string OptionListMediaType = "ListMediaType";

    private readonly IConfiguration _config;
    private readonly YtDlpDownloadService _downloadService;
    private readonly ILogger<PlaylistHandlerService> _logger;

    public PlaylistHandlerService(
        IConfiguration config,
        YtDlpDownloadService downloadService,
        ILogger<PlaylistHandlerService> logger)
    {
        _config = config;
        _downloadService = downloadService;
        _logger = logger;
    }

    public async Task<PlaylistLoadResult> GetPlaylistInfoAsync(string playlistUrl)
    {
        try
        {
            var playlist = await _downloadService.GetPlaylistVideosAsync(playlistUrl);
            var videos = playlist.Videos.DeepClone();
            foreach (var video in videos)
                video.IsSelected = false;

            return new PlaylistLoadResult(
                playlist.IsSuccess,
                playlist.Message ?? string.Empty,
                videos,
                CreateUnavailableSummary(playlist));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get playlist info.");
            return new PlaylistLoadResult(
                false,
                $"獲取播放列表資訊時發生錯誤: {ex.Message}",
                Array.Empty<PlaylistVideoItem>(),
                null);
        }
    }

    public IReadOnlyList<DownloadRequest> CreateDownloadRequests(
        IEnumerable<PlaylistVideoItem> selectedItems,
        string mediaType,
        string mediaTypeDisplay)
    {
        var normalizedMediaType = OptionService.GetOptionName(OptionListMediaType, mediaType);
        var normalizedMediaTypeDisplay = string.IsNullOrWhiteSpace(mediaTypeDisplay)
            ? OptionService.GetOptionDesc(OptionListMediaType, normalizedMediaType)
            : mediaTypeDisplay;
        var downloadDir = ResolveDownloadDirectory();

        return selectedItems
            .Where(item => !string.IsNullOrWhiteSpace(item.WebpageUrl))
            .Select(item => new DownloadRequest
            {
                Title = item.DisplayTitle,
                WebpageUrl = item.WebpageUrl!,
                MediaType = normalizedMediaType,
                MediaTypeDisplay = normalizedMediaTypeDisplay,
                DownloadDir = downloadDir
            })
            .ToList();
    }

    public string GetMediaTypeName(string mediaType)
    {
        return OptionService.GetOptionName(OptionListMediaType, mediaType);
    }

    public string GetMediaTypeDisplay(string mediaType, string mediaTypeDisplay)
    {
        return string.IsNullOrWhiteSpace(mediaTypeDisplay)
            ? OptionService.GetOptionDesc(OptionListMediaType, mediaType)
            : mediaTypeDisplay;
    }

    public void Dispose()
    {
    }

    public void Init()
    {
    }

    private string ResolveDownloadDirectory()
    {
        var downloadDirRel = _config["Path:DownLoadDir"];
        var downloadDir = string.IsNullOrWhiteSpace(downloadDirRel)
            ? Path.Combine(Environment.CurrentDirectory, "Downloads")
            : Path.Combine(Environment.CurrentDirectory, downloadDirRel.Trim());

        Directory.CreateDirectory(downloadDir);
        return downloadDir;
    }

    private static PlaylistUnavailableSummary? CreateUnavailableSummary(PlaylistFetchResult playlist)
    {
        if (!playlist.IsSuccess || playlist.SkippedCount <= 0)
            return null;

        var privateCount = playlist.UnavailableEntries
            .Count(e => e.Contains("[Private video]", StringComparison.OrdinalIgnoreCase));
        var subscriberOnlyCount = playlist.UnavailableEntries
            .Count(e => e.Contains("會員專屬", StringComparison.OrdinalIgnoreCase));

        return new PlaylistUnavailableSummary(privateCount, subscriberOnlyCount, playlist.TotalCount);
    }
}

public sealed record PlaylistLoadResult(
    bool IsSuccess,
    string Message,
    IReadOnlyList<PlaylistVideoItem> Videos,
    PlaylistUnavailableSummary? UnavailableSummary);

public sealed record PlaylistUnavailableSummary(
    int PrivateCount,
    int SubscriberOnlyCount,
    int DownloadableCount);
