using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using System.Reflection;
using YTDownloader.Model;
using YTDownloader.Service;

namespace YTDownloaderTest.ServiceTest;

[NonParallelizable]
public class PlaylistHandlerServiceTest
{
    private string? originalCurrentDirectory;
    private string? originalEnvironment;
    private string? testDirectory;

    [SetUp]
    public void Setup()
    {
        originalCurrentDirectory = Environment.CurrentDirectory;
        originalEnvironment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");

        testDirectory = Path.Combine(Path.GetTempPath(), "YTDownloaderTest", TestContext.CurrentContext.Test.ID);
        Directory.CreateDirectory(testDirectory);

        var seedDatabasePath = FindSeedDatabasePath(TestContext.CurrentContext.TestDirectory);
        File.Copy(seedDatabasePath, Path.Combine(testDirectory, "JJNET.db"), overwrite: true);

        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "YTDownloaderTest");
        Environment.CurrentDirectory = testDirectory;
        ResetOptionServiceCache();
    }

    [TearDown]
    public void TearDown()
    {
        if (originalCurrentDirectory != null)
            Environment.CurrentDirectory = originalCurrentDirectory;

        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", originalEnvironment);

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        GC.Collect();
        GC.WaitForPendingFinalizers();

        if (!string.IsNullOrWhiteSpace(testDirectory) && Directory.Exists(testDirectory))
            Directory.Delete(testDirectory, recursive: true);
    }

    [Test]
    [Description("建立播放清單下載請求時，應將 UI 顯示文字轉回媒體類型 Name，並套用設定下載目錄")]
    public void CreateDownloadRequests_ConvertsMediaTypeAndUsesDownloadDirectory()
    {
        var service = CreateService();
        var items = new[]
        {
            new PlaylistVideoItem
            {
                Id = "video-1",
                Title = "影片一",
                WebpageUrl = "https://example.com/video-1"
            }
        };

        var requests = service.CreateDownloadRequests(items, "音訊", string.Empty);

        Assert.Multiple(() =>
        {
            Assert.That(requests, Has.Count.EqualTo(1));
            Assert.That(requests[0].Title, Is.EqualTo("影片一"));
            Assert.That(requests[0].MediaType, Is.EqualTo("Audio"));
            Assert.That(requests[0].MediaTypeDisplay, Is.EqualTo("音訊"));
            Assert.That(requests[0].DownloadDir, Is.EqualTo(Path.Combine(Environment.CurrentDirectory, "Download")));
            Assert.That(Directory.Exists(requests[0].DownloadDir), Is.True);
        });
    }

    [Test]
    [Description("建立播放清單下載請求時，無 URL 的項目應被排除，避免建立不可下載任務")]
    public void CreateDownloadRequests_FiltersItemsWithoutUrl()
    {
        var service = CreateService();
        var items = new[]
        {
            new PlaylistVideoItem { Id = "video-1", Title = "影片一", WebpageUrl = "https://example.com/video-1" },
            new PlaylistVideoItem { Id = "video-2", Title = "缺 URL" }
        };

        var requests = service.CreateDownloadRequests(items, "Video", "視訊");

        Assert.Multiple(() =>
        {
            Assert.That(requests, Has.Count.EqualTo(1));
            Assert.That(requests[0].Title, Is.EqualTo("影片一"));
            Assert.That(requests[0].MediaType, Is.EqualTo("Video"));
            Assert.That(requests[0].MediaTypeDisplay, Is.EqualTo("視訊"));
        });
    }

    [Test]
    [Description("媒體類型 Display 沒有帶入時，應由媒體類型 Name 回推顯示文字")]
    public void GetMediaTypeDisplay_EmptyDisplay_ReturnsOptionDescription()
    {
        var service = CreateService();

        var actual = service.GetMediaTypeDisplay("Audio", string.Empty);

        Assert.That(actual, Is.EqualTo("音訊"));
    }

    [Test]
    [Description("播放清單網址無效時，Service 應回傳失敗結果而不是讓例外流到 UI")]
    public async Task GetPlaylistInfoAsync_InvalidUrl_ReturnsFailureResult()
    {
        var service = CreateService();

        var result = await service.GetPlaylistInfoAsync("not-a-url");

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Message, Does.Contain("獲取播放列表資訊時發生錯誤"));
            Assert.That(result.Videos, Is.Empty);
            Assert.That(result.UnavailableSummary, Is.Null);
        });
    }

    private PlaylistHandlerService CreateService(Dictionary<string, string?>? settings = null)
    {
        settings ??= new Dictionary<string, string?>
        {
            ["Path:yt-dlp"] = "yt-dlp.exe",
            ["Path:ffmpeg"] = "ffmpeg.exe",
            ["Path:DownLoadDir"] = "Download"
        };

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        var downloadService = new YtDlpDownloadService(
            "yt-dlp.exe",
            logger: NullLogger<YtDlpDownloadService>.Instance);

        return new PlaylistHandlerService(
            configuration,
            downloadService,
            NullLogger<PlaylistHandlerService>.Instance);
    }

    private static void ResetOptionServiceCache()
    {
        var field = typeof(OptionService).GetField("options", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null, "找不到 OptionService options 快取欄位");
        field!.SetValue(null, new Dictionary<string, List<KeyValuePair<string, string>>>());
    }

    private static string FindSeedDatabasePath(string testDirectory)
    {
        var candidates = new[]
        {
            Path.GetFullPath(Path.Combine(testDirectory, "..", "..", "..", "JJNET.db")),
            Path.Combine(TestContext.CurrentContext.WorkDirectory, "JJNET.db"),
            Path.Combine(Environment.CurrentDirectory, "YTDownloaderTest", "JJNET.db"),
            Path.Combine(Environment.CurrentDirectory, "JJNET.db")
        };

        var seedDatabasePath = candidates.FirstOrDefault(File.Exists);
        if (seedDatabasePath == null)
            throw new FileNotFoundException("找不到測試用 JJNET.db。", string.Join(Environment.NewLine, candidates));

        return seedDatabasePath;
    }
}
