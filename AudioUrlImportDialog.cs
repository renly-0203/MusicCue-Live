using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class AudioUrlImportDialog : Form
{
    private readonly StudioInput url = new StudioInput("音频直链", "https://example.com/audio.mp3");
    private readonly StudioInput name = new StudioInput("名称 · 可选", "留空则自动使用链接文件名");
    private readonly Label feedback;
    private readonly ModernButton import;
    private readonly Func<AudioUrlImporter> createImporter;
    private CancellationTokenSource cancellation;
    internal AudioImportResult Result { get; private set; }

    internal AudioUrlImportDialog(string settingsDirectory, Func<AudioUrlImporter> createImporter = null)
    {
        this.createImporter = createImporter ?? (() => new AudioUrlImporter(settingsDirectory));
        Text = "从音频链接导入 · MusicCue";
        Icon = Brand.AppIcon;
        Font = StudioTheme.Body;
        ForeColor = StudioTheme.Text;
        BackColor = StudioTheme.Card;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = MinimizeBox = false;
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize = new Size(Math.Min(StudioTheme.S(620), Math.Max(1, work.Width - StudioTheme.S(32))),
            Math.Min(StudioTheme.S(368), Math.Max(1, work.Height - StudioTheme.S(64))));
        StudioTheme.AttachDarkFrame(this);

        var frame = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = StudioTheme.Insets(24, 14, 24, 13) };
        frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(59)));
        frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(CueEditor.FooterHeight)));
        var header = CueEditor.CreateHeader("从音频链接导入", "粘贴公开的直链音频地址，下载完成后可直接裁剪起点与结束点");
        foreach (Control child in header.Controls)
        {
            var label = child as Label;
            if (label == null) continue;
            label.AutoSize = false;
            label.AutoEllipsis = true;
            label.Height = label.GetPreferredSize(Size.Empty).Height;
            header.Resize += (sender, args) => label.Width = Math.Max(1, header.Width - label.Left);
        }
        frame.Controls.Add(header, 0, 0);

        var body = new TableLayoutPanel { ColumnCount = 1, RowCount = 4, Padding = StudioTheme.Insets(0, 10, 0, 0), Margin = Padding.Empty };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var noMargin = Padding.Empty;
        int fieldRow = StudioTheme.S(20) + StudioTheme.S(StudioTheme.InputHeight) + StudioTheme.S(7);
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, fieldRow));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, fieldRow));
        var hint = new Label { Text = @"支持公开的 MP3 / WAV / M4A / FLAC / AAC / WMA 直链（最大 100 MB），将保存到 data\audio\ 目录。",
            ForeColor = StudioTheme.Muted, Font = StudioTheme.Small, Dock = DockStyle.Fill, Margin = noMargin };
        feedback = new Label { Dock = DockStyle.Fill, Font = StudioTheme.Small, ForeColor = StudioTheme.Muted,
            TextAlign = ContentAlignment.MiddleLeft, Margin = noMargin, UseMnemonic = false };
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(34)));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(44)));
        body.Controls.Add(CueEditor.Group("音频直链", url, noMargin), 0, 0);
        body.Controls.Add(CueEditor.Group("名称 · 可选", name, noMargin), 0, 1);
        body.Controls.Add(hint, 0, 2);
        body.Controls.Add(feedback, 0, 3);
        var scroll = new DarkScrollPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        scroll.Mount(body, width => {
            int hintHeight = hint.GetPreferredSize(new Size(width, 0)).Height + StudioTheme.S(4);
            body.RowStyles[2].Height = hintHeight;
            return body.Padding.Vertical + fieldRow * 2 + hintHeight + StudioTheme.S(44);
        });
        frame.Controls.Add(scroll, 0, 1);

        var cancel = new ModernButton("取消", StudioGlyph.None) { Width = StudioTheme.S(85), Ghost = true, DialogResult = DialogResult.Cancel };
        import = new ModernButton("导入并裁剪", StudioGlyph.None) { Width = StudioTheme.S(128), Primary = true };
        import.Click += async (sender, args) => await ImportAsync();
        frame.Controls.Add(CueEditor.CreateFooter(cancel, import), 0, 2);
        Controls.Add(frame);
        AcceptButton = import;
        CancelButton = cancel;
        Shown += (sender, args) => url.Input.Focus();
    }

    protected override void OnFormClosing(FormClosingEventArgs args)
    {
        if (cancellation != null)
        {
            cancellation.Cancel();
            SetFeedback("正在取消导入…", StudioTheme.Muted);
            if (args.CloseReason == CloseReason.UserClosing || args.CloseReason == CloseReason.None)
            {
                args.Cancel = true;
                DialogResult = DialogResult.None;
            }
        }
        base.OnFormClosing(args);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && cancellation != null) cancellation.Cancel();
        base.Dispose(disposing);
    }

    private async Task ImportAsync()
    {
        if (cancellation != null) return;
        var operation = new CancellationTokenSource();
        cancellation = operation;
        url.Enabled = name.Enabled = import.Enabled = false;
        SetFeedback("正在连接音频链接…", StudioTheme.Muted);
        AudioImportResult downloaded = null;
        bool cancelled;
        try
        {
            var progress = new Progress<AudioImportProgress>(value => {
                if (cancellation != operation || operation.IsCancellationRequested || IsDisposed) return;
                string amount = FormatBytes(value.BytesDownloaded);
                if (value.TotalBytes.HasValue) amount += " / " + FormatBytes(value.TotalBytes.Value);
                string percentage = value.Percent < 0 ? "" : " " + value.Percent + "%";
                SetFeedback(value.Stage + percentage + " · " + amount, StudioTheme.Muted);
            });
            using (var importer = createImporter())
                downloaded = await importer.ImportAsync(url.Input.Text, name.Input.Text, progress, operation.Token);
        }
        catch (OperationCanceledException) { }
        catch (InvalidDataException error) { SetFeedback(error.Message, StudioTheme.CoralHover); }
        catch (Exception) { SetFeedback("无法导入音频，请检查网络与保存目录后重试。", StudioTheme.CoralHover); }
        finally
        {
            cancelled = operation.IsCancellationRequested;
            cancellation = null;
            operation.Dispose();
            if (!IsDisposed) url.Enabled = name.Enabled = import.Enabled = true;
        }
        if (cancelled || IsDisposed)
        {
            if (downloaded != null)
            {
                try { File.Delete(downloaded.FilePath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (!IsDisposed) DialogResult = DialogResult.Cancel;
        }
        else if (downloaded != null)
        {
            Result = downloaded;
            DialogResult = DialogResult.OK;
        }
    }

    private void SetFeedback(string message, Color color)
    {
        if (IsDisposed) return;
        feedback.ForeColor = color;
        feedback.Text = message;
    }

    private static string FormatBytes(long value)
    {
        if (value >= 1024 * 1024) return (value / (1024d * 1024)).ToString("0.0") + " MB";
        return value < 1024 ? value + " B" : (value / 1024d).ToString("0.0") + " KB";
    }
}
