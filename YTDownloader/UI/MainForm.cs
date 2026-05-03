using System.Diagnostics;
using Autofac;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using YTDownloader.Controller;
using YTDownloader.Model;
using YTDownloader.Service;
using YTDownloader.Tool;
using YTDownloader.UI;

namespace YTDownloader;

public partial class MainForm : Form
{
    private const string OptionListMediaType = "ListMediaType";
    private readonly ConfigService _configService;

    /// <summary>以 Task ID 為 Key，記錄每筆下載任務的控制器。</summary>
    private readonly Dictionary<long, DownloadTaskController> _downloadControllers = new();

    /// <summary>跨批次共用的下載併發限制器，最大同時下載數由 Config.json 控制。</summary>
    private readonly AdjustableConcurrencyLimiter _downloadLimiter;
    private readonly object _downloadQueueLock = new();
    private readonly Queue<QueuedDownload> _queuedDownloads = new();
    private readonly HashSet<long> _queuedDownloadTaskIds = new();

    private readonly ILogger _logger;
    private readonly ILifetimeScope _lifetimeScope;
    private readonly MainService _mainService;

    private ConfigForm? _configForm;
    private DownloadHistoryForm? _downloadHistoryForm;

    private PlaylistHandlerForm? _playlistHandlerForm;
    private ConfigModel _settings;
    private int _activeQueuedDownloadCount;
    private string DownloadFolder = string.Empty;

    public MainForm()
    {
        // WinForms Designer 需要無參數建構子；這裡只載入控制項，避免設計階段初始化 DI、設定檔或資料庫。
        _configService = null!;
        _settings = new ConfigModel();
        _mainService = null!;
        _logger = NullLogger<MainForm>.Instance;
        _lifetimeScope = null!;
        _downloadLimiter = CreateDownloadLimiter(_settings);

        InitializeComponent();
    }

    public MainForm(
        ConfigService configService,
        MainService mainService,
        ILogger<MainForm> logger,
        ILifetimeScope lifetimeScope)
    {
        _configService = configService;
        _settings = _configService.Load();
        _mainService = mainService;
        _logger = logger;
        _lifetimeScope = lifetimeScope;
        _downloadLimiter = CreateDownloadLimiter(_settings);
        InitializeForm();
    }

    private void InitializeForm()
    {
        if (!IsInDesignMode())
            GUITool.ApplyStartupFont(this, _settings);

        InitializeComponent();

        if (IsInDesignMode())
            return;

        ApplyStartupSettings();
        ConfigureDownloadListGrid();
        _logger.LogInformation("MainForm form initialized.");
        Init();
    }

    private static bool IsInDesignMode()
    {
        return System.ComponentModel.LicenseManager.UsageMode == System.ComponentModel.LicenseUsageMode.Designtime;
    }

    private void MSItem_DownloadHistory_Click(object sender, EventArgs e)
    {
        if (_downloadHistoryForm is { IsDisposed: false })
        {
            _downloadHistoryForm.Activate();
            return;
        }

        _downloadHistoryForm = ResolveForm<DownloadHistoryForm>(TypedParameter.From(this));
        PositionChildForm(_downloadHistoryForm);
        _downloadHistoryForm.Disposed += downloadHistoryForm_Disposed;
        _downloadHistoryForm.Show();
    }

    private void MSItem_Config_Click(object? sender, EventArgs e)
    {
        if (_configForm is { IsDisposed: false })
        {
            _configForm.Activate();
            return;
        }

        _configForm = ResolveForm<ConfigForm>();
        PositionChildForm(_configForm);
        _configForm.SettingsApplied += (_, settings) => ApplyRuntimeSettings(settings);
        _configForm.FormClosed += (_, _) => { ApplyRuntimeSettings(_configService.Load()); };
        _configForm.Disposed += (_, _) => _configForm = null;
        _configForm.Show(this);
    }

    private void MSItem_About_Click(object? sender, EventArgs e)
    {
        using var dialog = new Form
        {
            Text = "說明與版權聲明",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            Size = new Size(720, 520),
            MinimumSize = new Size(560, 420),
            Padding = new Padding(16)
        };

        var messagePanel = new Panel
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.FixedSingle,
            AutoScroll = true
        };

        var messageLabel = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Top,
            Padding = new Padding(8),
            Text =
            "應用程式功能與用途\n\n" +
            "YTDownloader 用於協助使用者下載 YouTube 影片或音訊媒體，並可管理下載清單與下載紀錄。\n\n" +
            "使用範圍\n" +
            "本工具主要提供個人、學習、備份與非商業用途。請勿將本工具用於未經授權的商業散布、轉售、公開播放或其他侵害權利人權益的行為。\n\n" +
            "YouTube 媒體版權聲明\n" +
            "從 YouTube 下載的影片、音訊、字幕、縮圖或其他媒體內容，可能受著作權、平台服務條款、授權條件或第三方權利保護。本應用程式不授予任何媒體內容的版權、重製權、散布權、公開傳輸權或商業使用授權。\n\n" +
            "免責聲明\n" +
            "使用者應自行確認下載與使用內容是否符合法律、YouTube 服務條款及原權利人的授權。本應用程式僅提供下載輔助功能，開發者不對使用者下載、保存、分享或使用媒體內容所產生的法律責任、版權爭議或任何損害負責。"
        };

        var okButton = new Button
        {
            Text = "確定",
            AutoSize = true,
            DialogResult = DialogResult.OK,
            Anchor = AnchorStyles.Right
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        messagePanel.Controls.Add(messageLabel);
        layout.Controls.Add(messagePanel, 0, 0);
        layout.Controls.Add(okButton, 0, 1);
        okButton.Margin = new Padding(0, 12, 0, 0);

        dialog.Controls.Add(layout);
        dialog.AcceptButton = okButton;
        dialog.CancelButton = okButton;
        GUITool.ApplyStartupFont(dialog, _settings);
        GUITool.Apply(dialog, _settings);
        messageLabel.Height = TextRenderer.MeasureText(
            messageLabel.Text,
            messageLabel.Font,
            new Size(messagePanel.ClientSize.Width - messageLabel.Padding.Horizontal, int.MaxValue),
            TextFormatFlags.WordBreak).Height + messageLabel.Padding.Vertical;
        dialog.ShowDialog(this);
    }

    private void btn_ClearCompleteTask_Click(object sender, EventArgs e)
    {
        var completedRows = dGV_DownloadList.Rows
            .Cast<DataGridViewRow>()
            .Where(row => !row.IsNewRow && GUITool.IsCompletedDownloadRow(row))
            .ToList();

        foreach (var row in completedRows)
            if (dGV_DownloadList.Rows.Contains(row))
                dGV_DownloadList.Rows.Remove(row);

        RenumberRows();
    }

    private void ConfigureDownloadListGrid()
    {
        EnsureProgressBarColumn();

        typeof(DataGridView)
            .GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?.SetValue(dGV_DownloadList, true, null);

        dGV_DownloadList.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
        dGV_DownloadList.RowTemplate.Height = 24;
        dGV_DownloadList.ScrollBars = ScrollBars.Both;
    }

    private void EnsureProgressBarColumn()
    {
        if (dGV_DownloadList.Columns["colProgress"] is YTDownloader.UI.CustomUI.DataGridViewProgressBarColumn)
            return;

        var currentColumn = dGV_DownloadList.Columns["colProgress"];
        if (currentColumn == null)
            return;

        var columnIndex = currentColumn.Index;
        var displayIndex = currentColumn.DisplayIndex;
        var progressColumn = new YTDownloader.UI.CustomUI.DataGridViewProgressBarColumn
        {
            Name = currentColumn.Name,
            HeaderText = currentColumn.HeaderText,
            Width = currentColumn.Width,
            AutoSizeMode = currentColumn.AutoSizeMode,
            DefaultCellStyle = new DataGridViewCellStyle(currentColumn.DefaultCellStyle),
            Resizable = currentColumn.Resizable,
            ReadOnly = true
        };

        dGV_DownloadList.Columns.Remove(currentColumn);
        dGV_DownloadList.Columns.Insert(columnIndex, progressColumn);
        progressColumn.DisplayIndex = displayIndex;
        colProgress = progressColumn;
    }

    private void btn_CancelAll_Click(object sender, EventArgs e)
    {
        var rows = dGV_DownloadList.Rows
            .Cast<DataGridViewRow>()
            .Where(row => !row.IsNewRow)
            .ToList();
        var queuedTaskIds = ClearQueuedDownloads();
        var queuedRows = new List<DataGridViewRow>();
        var remainingRows = new List<DataGridViewRow>();
        var canceledDownloads = new List<CanceledDownload>();

        foreach (var row in rows)
        {
            var taskIdCell = row.Cells["colTaskId"].Value;
            if (GUITool.TryGetTaskId(taskIdCell, out var taskId))
            {
                if (GUITool.IsCompletedDownloadRow(row))
                {
                    if (_downloadControllers.Remove(taskId, out var completedCtrl)
                        && completedCtrl.OriginalRequest != null)
                        _mainService.ReleaseReservedDownloadFileName(completedCtrl.OriginalRequest);
                }
                else if (_downloadControllers.TryGetValue(taskId, out var cancelCtrl))
                {
                    cancelCtrl.Cts.Cancel();
                    AddDownloadCanceled(taskId);
                    if (cancelCtrl.OriginalRequest != null)
                        _mainService.ReleaseReservedDownloadFileName(cancelCtrl.OriginalRequest);
                    canceledDownloads.Add(new CanceledDownload(taskId, cancelCtrl.LastPercent, cancelCtrl));
                    _downloadControllers.Remove(taskId);
                }
                else
                {
                    AddDownloadCanceled(taskId);
                    canceledDownloads.Add(new CanceledDownload(taskId, GUITool.GetRowProgress(row), null));
                }

                if (queuedTaskIds.Contains(taskId))
                    queuedRows.Add(row);
                else
                    remainingRows.Add(row);
            }
            else
            {
                remainingRows.Add(row);
            }
        }

        RemoveDownloadRows(queuedRows);
        GUITool.RenumberRows(dGV_DownloadList);
        dGV_DownloadList.Refresh();

        RemoveDownloadRows(remainingRows);
        GUITool.RenumberRows(dGV_DownloadList);

        _ = Task.Run(() => FinalizeCanceledDownloadsAsync(canceledDownloads));
    }

    #region Init

    private void Init()
    {
        InitConfig();
        InitOptions();
    }

    private void ApplyStartupSettings()
    {
        GUITool.Apply(this, _settings);
        ApplyDownloadFolderSetting(_settings.Save);
    }

    private void ApplyRuntimeSettings(ConfigModel settings)
    {
        _settings = settings;
        ApplyStartupSettings();
        _downloadLimiter.UpdateLimit(_mainService.GetDownloadConcurrencyLimit(settings));
        StartQueuedDownloads();
    }

    private static AdjustableConcurrencyLimiter CreateDownloadLimiter(ConfigModel settings)
    {
        return new AdjustableConcurrencyLimiter(Math.Clamp(settings.Thread.MaxCount, 1, 32));
    }

    private void ApplyDownloadFolderSetting(SaveConfigModel save)
    {
        var downloadFolder = _mainService.ResolveDownloadFolder(save);
        if (string.IsNullOrWhiteSpace(downloadFolder))
            return;

        DownloadFolder = downloadFolder;
    }

    private void InitOptions()
    {
        _logger.LogInformation("Initializing options...");

        try
        {
            GUITool.BindComboBox(cB_ListMediaType, OptionListMediaType);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize options.");
            MessageBox.Show("選項載入失敗，請確認資料庫連線。", "初始化錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void InitConfig()
    {
        _logger.LogInformation("Initializing configuration...");
        var result = _mainService.ValidateConfiguredPaths(DownloadFolder);
        DownloadFolder = result.DownloadFolder;

        foreach (var issue in result.Issues)
            MessageBox.Show(issue.Message, issue.Caption, MessageBoxButtons.OK, MessageBoxIcon.Error);

        if (!string.IsNullOrWhiteSpace(DownloadFolder))
            _logger.LogInformation("Download folder loaded: {Path}", DownloadFolder);
    }

    #endregion Init

    #region UI Functions

    private async void btn_Download_Click(object sender, EventArgs e)
    {
        try
        {
            var url = tB_URL.Text;
            if (string.IsNullOrWhiteSpace(url))
            {
                MessageBox.Show("請輸入有效的 URL。", "輸入錯誤", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var source = await _mainService.CreateDownloadSourceAsync(
                url,
                GUITool.GetComboBoxSelectedName(cB_ListMediaType),
                DownloadFolder);

            if (source.Kind == MainDownloadSourceKind.SingleVideo)
            {
                _logger.LogInformation("檢測到單一影片");
                EnqueueDownloads(new[] { source.SingleVideoRequest! });
            }
            else if (source.Kind == MainDownloadSourceKind.SingleVideoUnavailable)
            {
                ShowSingleVideoUnavailableMessage();
            }
            else if (source.Kind == MainDownloadSourceKind.Playlist)
            {
                _logger.LogInformation("檢測到播放清單：{Title}，共 {Count} 部影片", source.PlaylistTitle, source.PlaylistCount);
                //如果沒有被正確關閉，則先釋放資源
                if (_playlistHandlerForm is { IsDisposed: false })
                    _playlistHandlerForm.Close();
                _playlistHandlerForm = CreatePlaylistHandlerForm(
                    url,
                    source.MediaType,
                    source.MediaTypeDisplay);
                var (isSuccess, msg) = await _playlistHandlerForm.GetPlaylistInfoAsync();
                if (isSuccess)
                {
                    _logger.LogInformation($"成功獲取播放清單資訊：{msg}");
                    PositionChildForm(_playlistHandlerForm);
                    _playlistHandlerForm.Disposed += playlistHandlerForm_Disposed;
                    _playlistHandlerForm.Show();
                }
                else
                {
                    _logger.LogError($"獲取播放清單資訊失敗：{msg}");
                    _playlistHandlerForm.Dispose();
                    MessageBox.Show(
                        $"無法載入播放清單，請確認連結是否正確。\n\n原因：{msg}",
                        "播放清單載入失敗",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
            }
            else
            {
                MessageBox.Show("無法識別的 URL 類型。", "資源檢測", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to retrieve selected options.");
        }
    }

    private void playlistHandlerForm_Disposed(object? sender, EventArgs e)
    {
        _playlistHandlerForm = null;
    }

    private PlaylistHandlerForm CreatePlaylistHandlerForm(
        string playlistUrl,
        string mediaType,
        string mediaTypeDisplay)
    {
        return ResolveForm<PlaylistHandlerForm>(
            new NamedParameter("playlistUrl", playlistUrl),
            new TypedParameter(typeof(MainForm), this),
            new NamedParameter("mediaType", mediaType),
            new NamedParameter("mediaTypeDisplay", mediaTypeDisplay));
    }

    private TForm ResolveForm<TForm>(params Autofac.Core.Parameter[] parameters) where TForm : Form
    {
        return _lifetimeScope.Resolve<TForm>(parameters);
    }

    private void ShowSingleVideoUnavailableMessage()
    {
        using var dialog = new Form
        {
            Text = "影片無法下載",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(18)
        };

        var messageLabel = new Label
        {
            AutoSize = true,
            MinimumSize = new Size(260, 0),
            Text = "該影片或者清單為私人或者會員專屬，無法下載"
        };

        var okButton = new Button
        {
            Text = "確定",
            AutoSize = true,
            DialogResult = DialogResult.OK,
            Anchor = AnchorStyles.Right
        };

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            Dock = DockStyle.Fill
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(messageLabel, 0, 0);
        layout.Controls.Add(okButton, 0, 1);
        okButton.Margin = new Padding(0, 18, 0, 0);

        dialog.Controls.Add(layout);
        dialog.AcceptButton = okButton;
        GUITool.ApplyStartupFont(dialog, _settings);
        GUITool.Apply(dialog, _settings);
        dialog.ShowDialog(this);
    }

    private void downloadHistoryForm_Disposed(object? sender, EventArgs e)
    {
        _downloadHistoryForm = null;
    }

    private void btn_OpenDownloadForder_Click(object sender, EventArgs e)
    {
        Process.Start("explorer.exe", DownloadFolder);
    }

    /// <summary>
    ///     處理下載清單的按鈕點擊（暫停 / 繼續 / 重試 / 取消）。
    /// </summary>
    private void OnDownloadListCellContentClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0) return;

        var colName = dGV_DownloadList.Columns[e.ColumnIndex].Name;
        if (colName != "colAction" && colName != "colCancel") return;

        var row = dGV_DownloadList.Rows[e.RowIndex];

        if (!GUITool.TryGetTaskId(row.Cells["colTaskId"].Value, out var taskId))
            return;

        // ── 取消按鈕 ──────────────────────────────────────────
        if (colName == "colCancel")
        {
            if (GUITool.IsCompletedDownloadRow(row))
            {
                if (_downloadControllers.Remove(taskId, out var completedCtrl)
                    && completedCtrl.OriginalRequest != null)
                    _mainService.ReleaseReservedDownloadFileName(completedCtrl.OriginalRequest);
            }
            else if (_downloadControllers.TryGetValue(taskId, out var cancelCtrl))
            {
                cancelCtrl.Cts.Cancel();
                MarkDownloadCanceled(taskId, cancelCtrl.LastPercent);
                _downloadControllers.Remove(taskId);
            }
            else
            {
                MarkDownloadCanceled(taskId, GUITool.GetRowProgress(row));
            }

            dGV_DownloadList.Rows.RemoveAt(e.RowIndex);
            GUITool.RenumberRows(dGV_DownloadList);
            return;
        }

        // ── colAction ─────────────────────────────────────────
        if (!_downloadControllers.TryGetValue(taskId, out var controller)) return;

        var btnText = row.Cells["colAction"].Value?.ToString() ?? "";
        switch (btnText)
        {
            // ── 暫停 ─────────────────────────────────────────
            case "暫停":
                controller.Cts.Cancel();
                controller.IsPaused = true;
                row.Cells["colAction"].Value = "繼續";
                UpdateDownloadProgress(taskId, controller.LastPercent, "Pause");
                break;

            // ── 繼續 / 重試 ──────────────────────────────────
            case "繼續":
            case "重試":
                controller.Cts = new CancellationTokenSource();
                controller.IsPaused = false;
                // 重啟前先清理：避免不完整輸出或殘留串流檔干擾 yt-dlp 判斷
                _mainService.CleanTempFilesBeforeRestart(controller);
                row.Cells["colAction"].Value = "暫停";
                UpdateDownloadProgress(taskId, Math.Max(controller.LastPercent, GUITool.GetRowProgress(row)), "Waiting");
                EnqueueDownloadTask(taskId, controller);
                break;

            // ── 已完成 / 其他（不動作）───────────────────────
        }
    }

    #endregion

    #region Private Methods

    /// <summary>
    ///     依 Task ID 找出對應的 DataGridView 列（列刪除後仍穩定）。
    /// </summary>
    private DataGridViewRow? FindRowByTaskId(long taskId)
    {
        return GUITool.FindRowByTaskId(dGV_DownloadList, taskId);
    }

    private void MarkDownloadCanceled(long taskId, double percent)
    {
        try
        {
            _mainService.MarkDownloadCanceled(taskId, percent);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "更新 DownloadHistory 取消狀態失敗。TaskID: {TaskID}", taskId);
        }
    }

    private void AddDownloadCanceled(long taskId)
    {
        _mainService.AddDownloadCanceled(taskId);
    }

    private void PersistDownloadCanceled(long taskId, double percent)
    {
        try
        {
            _mainService.PersistDownloadCanceled(taskId, percent);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "更新 DownloadHistory 取消狀態失敗。TaskID: {TaskID}", taskId);
        }
    }

    private bool IsDownloadCanceled(long taskId)
    {
        return _mainService.IsDownloadCanceled(taskId);
    }

    private void ClearDownloadCanceled(long taskId)
    {
        _mainService.ClearDownloadCanceled(taskId);
    }

    /// <summary>
    ///     重新編排 colIndex（刪除列後維持連續序號）。
    /// </summary>
    private void RenumberRows()
    {
        GUITool.RenumberRows(dGV_DownloadList);
    }

    #endregion

    #region Public Methods

    /// <summary>
    ///     新增一筆下載項目至清單，回傳穩定的 Task ID（不受列刪除影響）。
    ///     執行緒安全（可從非 UI 執行緒呼叫）。
    /// </summary>
    public void AddDownloadItem(long taskId, string title, string mediaType)
    {
        // 如果不是在 UI 執行緒，使用 Invoke 切換到 UI 執行緒執行，確保 DataGridView 操作安全。
        if (dGV_DownloadList.InvokeRequired)
        {
            dGV_DownloadList.Invoke(() => AddDownloadItem(taskId, title, mediaType));
            return;
        }

        GUITool.AddDownloadListRow(
            dGV_DownloadList,
            taskId,
            title,
            mediaType,
            _mainService.GetWaitingStatusDisplay());
    }

    /// <summary>
    ///     更新指定任務的進度條與狀態欄位，並同步更新控制器的 LastPercent。
    ///     執行緒安全（可從非 UI 執行緒呼叫）。
    /// </summary>
    public void UpdateDownloadProgress(long taskId, double percent, string status)
    {
        if (IsDownloadCanceled(taskId)
            && !string.Equals(_mainService.GetDownloadStatusName(status), "Cancel", StringComparison.OrdinalIgnoreCase))
            return;

        var statusName = _mainService.GetDownloadStatusName(status);
        var displayStatus = _mainService.CreateDisplayStatus(status);

        if (!_mainService.ShouldApplyProgressUpdate(taskId, percent, statusName))
            return;

        UpdateDownloadProgressInDatabase(taskId, percent, status);

        if (dGV_DownloadList.InvokeRequired)
        {
            dGV_DownloadList.BeginInvoke(() => UpdateDownloadProgressInGrid(taskId, percent, displayStatus));
            return;
        }

        UpdateDownloadProgressInGrid(taskId, percent, displayStatus);
    }

    private void UpdateDownloadProgressInGrid(long taskId, double percent, string status)
    {
        var row = FindRowByTaskId(taskId);
        if (row == null) return;

        row.Cells["colProgress"].Value = percent; // double → DataGridViewProgressBarCell
        row.Cells["colStatus"].Value = status;

        // 同步控制器的最後進度（供「繼續」時顯示）
        if (_downloadControllers.TryGetValue(taskId, out var ctrl))
            ctrl.LastPercent = percent;

        // 依狀態設定列底色
        row.DefaultCellStyle.BackColor = GetStatusBackColor(status);
    }

    private Color GetStatusBackColor(string status)
    {
        var statusName = _mainService.GetDownloadStatusName(status);
        return statusName switch
        {
            "Complete" => Color.FromArgb(200, 240, 200),
            "Fail" => Color.FromArgb(255, 200, 200),
            "InProgress" => Color.FromArgb(230, 240, 255),
            "Pause" => Color.FromArgb(255, 248, 220),
            _ => dGV_DownloadList.DefaultCellStyle.BackColor
        };
    }

    private void UpdateDownloadProgressInDatabase(long taskId, double percent, string status)
    {
        try
        {
            _mainService.UpdateDownloadProgressInDatabase(taskId, percent, status);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "更新 DownloadHistory 進度失敗。TaskID: {TaskID}, Progress: {Progress}, Status: {Status}",
                taskId, percent, status);
        }
    }

    /// <summary>
    ///     向 MainForm 登錄一筆下載任務的控制器（含重啟 Action），回傳可操控該任務的 controller。
    /// </summary>
    public DownloadTaskController RegisterDownload(long taskId, Func<CancellationToken, Task> restartAction)
    {
        var controller = new DownloadTaskController { RestartAction = restartAction };
        _downloadControllers[taskId] = controller;
        return controller;
    }

    /// <summary>
    ///     設定指定任務的操作按鈕文字。執行緒安全（可從非 UI 執行緒呼叫）。
    /// </summary>
    public void SetActionButton(long taskId, string text)
    {
        if (dGV_DownloadList.InvokeRequired)
        {
            dGV_DownloadList.Invoke(() => SetActionButton(taskId, text));
            return;
        }

        var row = FindRowByTaskId(taskId);
        if (row != null)
            row.Cells["colAction"].Value = text;
    }

    /// <summary>
    ///     將錯誤訊息設為狀態欄的 ToolTip，讓使用者滑鼠停留時可看到失敗原因。
    ///     執行緒安全（可從非 UI 執行緒呼叫）。
    /// </summary>
    private void SetStatusTooltip(long taskId, string message)
    {
        if (dGV_DownloadList.InvokeRequired)
        {
            dGV_DownloadList.Invoke(() => SetStatusTooltip(taskId, message));
            return;
        }

        var row = FindRowByTaskId(taskId);
        if (row != null)
            row.Cells["colStatus"].ToolTipText = message;
    }

    /// <summary>
    ///     接收來自 PlaylistHandlerForm（或其他來源）的下載請求，
    ///     加入清單並立即以背景工作排入佇列執行。
    ///     可在視窗已關閉後安全呼叫（執行緒安全）。
    /// </summary>
    public void EnqueueDownloads(IEnumerable<DownloadRequest> requests)
    {
        foreach (var req in requests)
        {
            var preparedDownload = _mainService.PrepareDownload(req);
            var taskId = preparedDownload.TaskId;
            var capturedReq = preparedDownload.Request;

            AddDownloadItem(taskId, capturedReq.FileName, capturedReq.MediaTypeDisplay);

            var downloadAction = _mainService.CreateDownloadAction(
                taskId,
                capturedReq,
                new MainDownloadCallbacks(
                    UpdateDownloadProgress,
                    SetActionButton,
                    SetStatusTooltip,
                    OnDownloadCompleted));

            //註冊至 MainForm，取得控制器以供暫停/繼續使用
            var controller = RegisterDownload(taskId, downloadAction);
            controller.OriginalRequest = capturedReq; // 供重啟前清除暫存檔使用

            EnqueueDownloadTask(taskId, controller);
        }
    }

    private void EnqueueDownloadTask(long taskId, DownloadTaskController controller)
    {
        lock (_downloadQueueLock)
        {
            if (!_queuedDownloadTaskIds.Add(taskId))
                return;

            _queuedDownloads.Enqueue(new QueuedDownload(taskId, controller));
        }

        StartQueuedDownloads();
    }

    private HashSet<long> ClearQueuedDownloads()
    {
        lock (_downloadQueueLock)
        {
            var taskIds = _queuedDownloadTaskIds.ToHashSet();
            _queuedDownloads.Clear();
            _queuedDownloadTaskIds.Clear();
            return taskIds;
        }
    }

    private void RemoveDownloadRows(IEnumerable<DataGridViewRow> rows)
    {
        GUITool.RemoveRows(dGV_DownloadList, rows);
    }

    private async Task FinalizeCanceledDownloadsAsync(IReadOnlyCollection<CanceledDownload> canceledDownloads)
    {
        if (canceledDownloads.Count == 0)
            return;

        foreach (var canceledDownload in canceledDownloads)
            PersistDownloadCanceled(canceledDownload.TaskId, canceledDownload.Percent);

        foreach (var controller in canceledDownloads
                     .Select(item => item.Controller)
                     .Where(controller => controller != null)
                     .Distinct())
            _mainService.CleanCanceledDownloadFiles(controller!, false);

        await Task.Delay(TimeSpan.FromSeconds(2));

        foreach (var controller in canceledDownloads
                     .Select(item => item.Controller)
                     .Where(controller => controller != null)
                     .Distinct())
            _mainService.CleanCanceledDownloadFiles(controller!, false);
    }

    private void StartQueuedDownloads()
    {
        List<QueuedDownload> downloadsToStart = new();

        lock (_downloadQueueLock)
        {
            while (_activeQueuedDownloadCount < _downloadLimiter.Limit
                   && _queuedDownloads.TryDequeue(out var queuedDownload))
            {
                _queuedDownloadTaskIds.Remove(queuedDownload.TaskId);

                if (!_downloadControllers.ContainsKey(queuedDownload.TaskId)
                    || queuedDownload.Controller.Cts.IsCancellationRequested
                    || IsDownloadCanceled(queuedDownload.TaskId))
                    continue;

                _activeQueuedDownloadCount++;
                downloadsToStart.Add(queuedDownload);
            }
        }

        foreach (var queuedDownload in downloadsToStart)
            _ = Task.Run(() => RunQueuedDownloadAsync(queuedDownload));
    }

    private async Task RunQueuedDownloadAsync(QueuedDownload queuedDownload)
    {
        try
        {
            if (queuedDownload.Controller.Cts.IsCancellationRequested
                || IsDownloadCanceled(queuedDownload.TaskId))
                return;

            UpdateDownloadProgress(queuedDownload.TaskId, queuedDownload.Controller.LastPercent, "InProgress");
            await queuedDownload.Controller.RestartAction(queuedDownload.Controller.Cts.Token);
        }
        finally
        {
            lock (_downloadQueueLock)
            {
                if (_activeQueuedDownloadCount > 0)
                    _activeQueuedDownloadCount--;
            }

            StartQueuedDownloads();
        }
    }

    private void OnDownloadCompleted(long taskId)
    {
        _downloadControllers.Remove(taskId);
    }

    private sealed record QueuedDownload(long TaskId, DownloadTaskController Controller);
    private sealed record CanceledDownload(long TaskId, double Percent, DownloadTaskController? Controller);

    #endregion
}
