using Dapper;
using JJNET.Utility.Tools;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using System.Reflection;
using YTDownloader.Model;
using YTDownloader.Service;

namespace YTDownloaderTest.ServiceTest;

[NonParallelizable]
public class MainServiceTest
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
        SeedDownloadStatusOptions();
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

    [TestCase(0, 1)]
    [TestCase(1, 1)]
    [TestCase(8, 8)]
    [TestCase(99, 32)]
    [Description("下載併發數應限制在 1 到 32 之間，避免 UI 設定值造成無效併發")]
    public void GetDownloadConcurrencyLimit_ClampsToValidRange(int configuredValue, int expected)
    {
        var service = CreateService();
        var settings = new ConfigModel
        {
            Thread = new ThreadConfigModel { MaxCount = configuredValue }
        };

        var actual = service.GetDownloadConcurrencyLimit(settings);

        Assert.That(actual, Is.EqualTo(expected));
    }

    [Test]
    [Description("Save.DownloadPath 有值時，應解析成完整下載路徑並建立資料夾")]
    public void ResolveDownloadFolder_UsesSaveConfigAndCreatesDirectory()
    {
        var service = CreateService();

        var actual = service.ResolveDownloadFolder(new SaveConfigModel { DownloadPath = "CustomDownloads" });

        Assert.Multiple(() =>
        {
            Assert.That(actual, Is.EqualTo(Path.Combine(AppContext.BaseDirectory, "CustomDownloads")));
            Assert.That(Directory.Exists(actual), Is.True);
        });
    }

    [Test]
    [Description("appsettings 的工具路徑不存在時，應回傳可給 UI 顯示的設定錯誤")]
    public void ValidateConfiguredPaths_MissingTools_ReturnsValidationIssues()
    {
        var service = CreateService(new Dictionary<string, string?>
        {
            ["Path:yt-dlp"] = "missing-yt-dlp.exe",
            ["Path:ffmpeg"] = "missing-ffmpeg.exe",
            ["Path:DownLoadDir"] = "Download"
        });

        var result = service.ValidateConfiguredPaths(string.Empty);

        Assert.Multiple(() =>
        {
            Assert.That(result.Issues.Select(issue => issue.Message), Has.Some.Contains("yt-dlp 可執行檔未找到"));
            Assert.That(result.Issues.Select(issue => issue.Message), Has.Some.Contains("ffmpeg 可執行檔未找到"));
            Assert.That(Directory.Exists(result.DownloadFolder), Is.True);
        });
    }

    [Test]
    [Description("下載狀態應由資料庫值轉成 UI 顯示文字，並保留失敗原因")]
    public void CreateDisplayStatus_FailWithReason_TranslatesStatusAndKeepsReason()
    {
        var service = CreateService();

        var actual = service.CreateDisplayStatus("Fail：network error");

        Assert.That(actual, Is.EqualTo("失敗：network error"));
    }

    [Test]
    [Description("相同任務、相同百分比、相同狀態的連續回報應被節流，避免頻繁寫 DB 與刷新 UI")]
    public void ShouldApplyProgressUpdate_DuplicateNonTerminalUpdate_ReturnsFalse()
    {
        var service = CreateService();

        var first = service.ShouldApplyProgressUpdate(1, 10, "InProgress");
        var second = service.ShouldApplyProgressUpdate(1, 10, "InProgress");

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.True);
            Assert.That(second, Is.False);
        });
    }

    [Test]
    [Description("終態狀態即使百分比相同也應套用，確保完成/失敗/取消可以落庫")]
    public void ShouldApplyProgressUpdate_TerminalStatus_ReturnsTrue()
    {
        var service = CreateService();

        service.ShouldApplyProgressUpdate(1, 10, "InProgress");
        var actual = service.ShouldApplyProgressUpdate(1, 10, "Complete");

        Assert.That(actual, Is.True);
    }

    [Test]
    [Description("年齡驗證下載失敗時，Service 應產生清楚的中文摘要")]
    public void CreateFailureStatusSummary_AgeVerification_ReturnsAgeVerificationMessage()
    {
        var service = CreateService();
        var message = "yt-dlp 下載失敗：ERROR: [youtube] qpgTC9MDx1o: Sign in to confirm your age.";

        var summary = service.CreateFailureStatusSummary(message);

        Assert.That(summary, Is.EqualTo("需要年齡驗證，請登入 YouTube 或提供 cookies.txt"));
    }

    [Test]
    [Description("準備下載任務時應產生唯一檔名、保留檔名，並寫入 Waiting DownloadHistory")]
    public void PrepareDownload_CreatesUniqueFileNameAndPersistsWaitingHistory()
    {
        var service = CreateService();
        var downloadDir = Path.Combine(Environment.CurrentDirectory, "Download");
        Directory.CreateDirectory(downloadDir);
        File.WriteAllText(Path.Combine(downloadDir, "測試_影片.mp4"), "existing");

        var request = new DownloadRequest
        {
            Title = "測試/影片",
            WebpageUrl = "https://example.com/video",
            MediaType = "Video",
            MediaTypeDisplay = "視訊",
            DownloadDir = downloadDir
        };

        var prepared = service.PrepareDownload(request);
        var history = GetHistory(prepared.TaskId);

        Assert.Multiple(() =>
        {
            Assert.That(prepared.Request.FileName, Is.EqualTo("測試_影片(1).mp4"));
            Assert.That(history, Is.Not.Null);
            Assert.That(history!.Status, Is.EqualTo("Waiting"));
            Assert.That(history.Progress, Is.EqualTo("0"));
            Assert.That(history.FileName, Is.EqualTo("測試_影片(1).mp4"));
        });
    }

    [Test]
    [Description("取消任務應寫入 Cancel 狀態與四捨五入後的進度")]
    public void MarkDownloadCanceled_UpdatesHistoryToCancel()
    {
        var service = CreateService();
        var prepared = service.PrepareDownload(new DownloadRequest
        {
            Title = "cancel-test",
            WebpageUrl = "https://example.com/video",
            MediaType = "Video",
            MediaTypeDisplay = "視訊",
            DownloadDir = Path.Combine(Environment.CurrentDirectory, "Download")
        });

        service.MarkDownloadCanceled(prepared.TaskId, 42.6);
        var history = GetHistory(prepared.TaskId);

        Assert.Multiple(() =>
        {
            Assert.That(service.IsDownloadCanceled(prepared.TaskId), Is.True);
            Assert.That(history, Is.Not.Null);
            Assert.That(history!.Status, Is.EqualTo("Cancel"));
            Assert.That(history.Progress, Is.EqualTo("43"));
        });
    }

    private MainService CreateService(Dictionary<string, string?>? settings = null)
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

        return new MainService(configuration, downloadService, NullLogger<MainService>.Instance);
    }

    private static void ResetOptionServiceCache()
    {
        var field = typeof(OptionService).GetField("options", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null, "找不到 OptionService options 快取欄位");
        field!.SetValue(null, new Dictionary<string, List<KeyValuePair<string, string>>>());
    }

    private static void SeedDownloadStatusOptions()
    {
        using var conn = ConnectionTool.GetConnection();
        conn.Execute("""
                     INSERT OR IGNORE INTO TEntity (MasterEntity, SubEntity, HistLog, AccessRestricted, AllowRID, Description, Position)
                     VALUES ('ListDownloadStatus', '', 0, 1, 1, '下載狀態清單', 3)
                     """);
        conn.Execute("""
                     CREATE TABLE IF NOT EXISTS ListDownloadStatus (
                         Desc TEXT NOT NULL PRIMARY KEY,
                         RID TEXT NULL,
                         Name TEXT NULL
                     )
                     """);
        conn.Execute("""
                     INSERT OR IGNORE INTO ListDownloadStatus (Name, Desc) VALUES
                     ('Waiting', '等待中'),
                     ('InProgress', '下載中'),
                     ('Complete', '完成'),
                     ('Fail', '失敗'),
                     ('Pause', '已暫停'),
                     ('Cancel', '已取消')
                     """);
    }

    private static DownloadHistory? GetHistory(long taskId)
    {
        using var conn = ConnectionTool.GetConnection();
        const string sqlcmd = """
                              SELECT *
                              FROM DownloadHistory
                              WHERE TaskID = @TaskID
                              """;
        return conn.QueryFirstOrDefault<DownloadHistory>(sqlcmd, new { TaskID = taskId });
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
