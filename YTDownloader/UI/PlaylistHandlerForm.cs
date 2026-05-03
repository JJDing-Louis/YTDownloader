using Microsoft.Extensions.Logging;
using YTDownloader.Model;
using YTDownloader.Service;
using YTDownloader.Tool;

namespace YTDownloader;

public partial class PlaylistHandlerForm : Form
{
    private const string SelectColumnName = "colSelected";
    private readonly ConfigService _configService;
    private readonly ILogger _logger;
    private readonly PlaylistHandlerService _playlistHandlerService;
    private readonly ConfigModel _settings;
    private readonly MainForm mainForm = null!;
    private readonly string mediaType = string.Empty;
    private readonly string mediaTypeDisplay = string.Empty;
    private readonly string playlistUrl = string.Empty;
    private bool _isSelectAllChecked;
    private bool _updatingSelectAllState;

    public PlaylistHandlerForm(
        ConfigService configService,
        PlaylistHandlerService playlistHandlerService,
        ILogger<PlaylistHandlerForm> logger)
    {
        _configService = configService;
        _playlistHandlerService = playlistHandlerService;
        _settings = _configService.Load();
        _logger = logger;
        InitializeForm();
    }

    public PlaylistHandlerForm(
        ConfigService configService,
        PlaylistHandlerService playlistHandlerService,
        ILogger<PlaylistHandlerForm> logger,
        string playlistUrl,
        MainForm mainForm,
        string mediaType,
        string mediaTypeDisplay) : this(configService, playlistHandlerService, logger)
    {
        this.playlistUrl = playlistUrl;
        this.mainForm = mainForm;
        this.mediaType = _playlistHandlerService.GetMediaTypeName(mediaType);
        this.mediaTypeDisplay = _playlistHandlerService.GetMediaTypeDisplay(this.mediaType, mediaTypeDisplay);
    }

    private void InitializeForm()
    {
        if (!IsInDesignMode())
            GUITool.ApplyStartupFont(this, _settings);

        InitializeComponent();

        if (IsInDesignMode())
            return;

        GUITool.Apply(this, _settings);
        _logger.LogInformation("PlaylistHandlerForm form initialized.");
    }

    private static bool IsInDesignMode()
    {
        return System.ComponentModel.LicenseManager.UsageMode == System.ComponentModel.LicenseUsageMode.Designtime;
    }

    #region Public Methods

    /// <summary>
    ///     非同步取得播放清單資訊，並將 service 回傳的列資料綁定至 DataGridView。
    ///     避免在 UI Thread 上使用 .Result/.GetAwaiter().GetResult()，防止 async deadlock。
    /// </summary>
    /// <returns>(IsSuccess, Message)</returns>
    public async Task<(bool IsSuccess, string Message)> GetPlaylistInfoAsync()
    {
        var playlist = await _playlistHandlerService.GetPlaylistInfoAsync(playlistUrl);
        GUITool.BindPlaylistRows(dGV_PlayList, playlist.Videos);
        UpdateSelectAllCheckBoxState();

        if (playlist.UnavailableSummary != null)
        {
            ShowPlaylistUnavailableSummary(
                playlist.UnavailableSummary.PrivateCount,
                playlist.UnavailableSummary.SubscriberOnlyCount,
                playlist.UnavailableSummary.DownloadableCount);
        }

        return (playlist.IsSuccess, playlist.Message);
    }

    #endregion

    #region Init

    private void PlayList_ColumnHeaderMouseClick(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.ColumnIndex < 0 || dGV_PlayList.Columns[e.ColumnIndex].Name != SelectColumnName) return;

        SetAllRowsSelected(!_isSelectAllChecked);
    }

    private void SetAllRowsSelected(bool isSelected)
    {
        dGV_PlayList.EndEdit();
        _updatingSelectAllState = true;
        foreach (DataGridViewRow row in dGV_PlayList.Rows)
            if (!row.IsNewRow)
                row.Cells[SelectColumnName].Value = isSelected;

        _updatingSelectAllState = false;

        _isSelectAllChecked = isSelected;
        dGV_PlayList.InvalidateCell(dGV_PlayList.Columns[SelectColumnName].Index, -1);
    }

    private void PlayList_CurrentCellDirtyStateChanged(object? sender, EventArgs e)
    {
        if (dGV_PlayList.IsCurrentCellDirty &&
            dGV_PlayList.CurrentCell?.OwningColumn?.Name == SelectColumnName)
            dGV_PlayList.CommitEdit(DataGridViewDataErrorContexts.Commit);
    }

    private void PlayList_CellValueChanged(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 ||
            e.ColumnIndex < 0 ||
            dGV_PlayList.Columns[e.ColumnIndex].Name != SelectColumnName ||
            _updatingSelectAllState)
            return;

        UpdateSelectAllCheckBoxState();
    }

    private void UpdateSelectAllCheckBoxState()
    {
        _isSelectAllChecked = dGV_PlayList.Rows.Count > 0 &&
                              dGV_PlayList.Rows
                                  .Cast<DataGridViewRow>()
                                  .Where(row => !row.IsNewRow)
                                  .All(row => Convert.ToBoolean(row.Cells[SelectColumnName].Value));
        dGV_PlayList.InvalidateCell(dGV_PlayList.Columns[SelectColumnName].Index, -1);
    }

    private void PlayList_CellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex != -1 ||
            e.ColumnIndex < 0 ||
            dGV_PlayList.Columns[e.ColumnIndex].Name != SelectColumnName)
            return;

        if (e.Graphics == null) return;

        e.Paint(e.CellBounds, e.PaintParts & ~DataGridViewPaintParts.ContentForeground);

        const int checkBoxSize = 14;
        const int gap = 4;
        var text = "全選";
        var cellStyle = e.CellStyle ?? dGV_PlayList.ColumnHeadersDefaultCellStyle;
        var font = cellStyle.Font ?? dGV_PlayList.Font;
        var textSize = TextRenderer.MeasureText(text, font);
        var totalWidth = checkBoxSize + gap + textSize.Width;
        var checkBoxLocation = new Point(
            e.CellBounds.Left + Math.Max(0, (e.CellBounds.Width - totalWidth) / 2),
            e.CellBounds.Top + (e.CellBounds.Height - checkBoxSize) / 2);
        var textLocation = new Point(
            checkBoxLocation.X + checkBoxSize + gap,
            e.CellBounds.Top + (e.CellBounds.Height - textSize.Height) / 2);

        ControlPaint.DrawCheckBox(
            e.Graphics,
            new Rectangle(checkBoxLocation, new Size(checkBoxSize, checkBoxSize)),
            _isSelectAllChecked ? ButtonState.Checked : ButtonState.Normal);

        TextRenderer.DrawText(
            e.Graphics,
            text,
            font,
            textLocation,
            cellStyle.ForeColor,
            TextFormatFlags.NoPadding);

        e.Handled = true;
    }

    private void ShowPlaylistUnavailableSummary(
        int privateCount,
        int subscriberOnlyCount,
        int downloadableCount)
    {
        using var dialog = new Form
        {
            Text = "部分影片無法存取",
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
            Text = $"私人影片：{privateCount} 部{Environment.NewLine}" +
                   $"會員專屬：{subscriberOnlyCount} 部{Environment.NewLine}" +
                   $"可下載：{downloadableCount} 部"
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

    #endregion

    #region UI Functions

    private void btn_Download_Click(object sender, EventArgs e)
    {
        var selectedItems = GUITool.GetSelectedTaggedItems<PlaylistVideoItem>(
            dGV_PlayList,
            SelectColumnName);

        if (selectedItems.Count == 0)
        {
            MessageBox.Show("請至少選取一個項目。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var requests = _playlistHandlerService.CreateDownloadRequests(
            selectedItems,
            mediaType,
            mediaTypeDisplay);

        if (requests.Count == 0)
        {
            MessageBox.Show("找不到對應的影片資訊，請重新載入播放清單。", "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        mainForm.EnqueueDownloads(requests);

        _logger.LogInformation("已提交 {Count} 個下載任務，關閉 PlaylistHandlerForm。", requests.Count);
        Close();
    }

    private void btn_Cancel_Click(object sender, EventArgs e)
    {
        Close();
    }

    #endregion
}
