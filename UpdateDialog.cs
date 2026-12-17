using System;
using System.Drawing;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class UpdateDialog : Form
{
    private readonly Label versions, status, notes;
    private readonly DarkScrollPanel notesPanel;
    private readonly ModernButton install;
    private readonly AppUpdater updater = new AppUpdater();
    private CancellationTokenSource operation;
    private UpdateManifest update;

    internal UpdateDialog()
    {
        Text = "检查更新 · MusicCue Live";
        Icon = Brand.AppIcon;
        Font = StudioTheme.Body;
        BackColor = StudioTheme.Card;
        ForeColor = StudioTheme.Text;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = StudioTheme.SizeAt(530, 342);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = MinimizeBox = false;
        StudioTheme.AttachDarkFrame(this);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = StudioTheme.Insets(24, 14, 24, 13) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(59)));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(38)));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(48)));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(CueEditor.FooterHeight)));
        layout.Controls.Add(CueEditor.CreateHeader("检查更新", "MusicCue Live · 自动更新（支持国内加速）"), 0, 0);
        versions = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Text = "当前版本  " + AppVersion.Display, Font = StudioTheme.Strong };
        layout.Controls.Add(versions, 0, 1);
        notesPanel = new DarkScrollPanel { Dock = DockStyle.Fill, BackColor = StudioTheme.Surface };
        notes = new Label { AutoSize = false, UseMnemonic = false, ForeColor = StudioTheme.Muted, Padding = StudioTheme.Insets(10, 8, 10, 8) };
        notesPanel.Mount(notes, width => Math.Max(notesPanel.ClientSize.Height, notes.GetPreferredSize(new Size(width, 0)).Height));
        layout.Controls.Add(notesPanel, 0, 2);
        status = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = StudioTheme.Small, UseMnemonic = false };
        layout.Controls.Add(status, 0, 3);

        var cancel = new ModernButton("关闭", StudioGlyph.None) { Width = StudioTheme.S(86), Ghost = true, DialogResult = DialogResult.Cancel };
        install = new ModernButton("下载并更新", StudioGlyph.None) { Width = StudioTheme.S(132), Primary = true, Enabled = false };
        install.Click += async (s, e) => await InstallAsync();
        layout.Controls.Add(CueEditor.CreateFooter(cancel, install), 0, 4);
        Controls.Add(layout);
        AcceptButton = install;
        CancelButton = cancel;
        Shown += async (s, e) => await CheckAsync();
        FormClosing += (s, e) => { if (operation != null) operation.Cancel(); };
        Disposed += (s, e) => updater.Dispose();
    }

    private void Report(string text, bool error = false)
    {
        if (IsDisposed || Disposing) return;
        status.ForeColor = error ? StudioTheme.CoralHover : StudioTheme.Muted;
        status.Text = text;
    }

    private async Task CheckAsync()
    {
        operation = new CancellationTokenSource();
        try
        {
            Report("正在检查更新…");
            update = await updater.CheckAsync(operation.Token);
            if (operation.IsCancellationRequested || IsDisposed) return;
            if (update == null) Report("GitHub 暂无可用的更新清单。");
            else if (update.Number <= new Version(AppVersion.Display)) Report("当前已是最新版本。");
            else
            {
                versions.Text += "     可更新到  " + update.VersionText;
                notes.Text = update.PublishedAt + Environment.NewLine + update.Notes;
                notesPanel.Reflow();
                install.Enabled = true;
                Report("确认后将下载并校验安装包，然后关闭并重启 MusicCue Live。");
            }
        }
        catch (Exception error) { if (!operation.IsCancellationRequested) Report(ErrorText(error), true); }
        finally { operation.Dispose(); operation = null; }
    }

    private async Task InstallAsync()
    {
        if (operation != null || update == null || !install.Enabled) return;
        operation = new CancellationTokenSource();
        install.Enabled = false;
        string path = null;
        bool started = false;
        try
        {
            string directory = AppDomain.CurrentDomain.BaseDirectory;
            path = AppUpdater.CreateDownloadPath();
            Report("正在下载更新…");
            var progress = new Progress<int>(percent => Report(percent == 100
                ? "正在校验安装包…"
                : (updater.UsingMirror ? "正在通过加速节点下载更新  " : "正在下载更新  ") + percent + "%"));
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                await updater.DownloadAsync(update, output, progress, operation.Token);
            var token = operation.Token;
            token.ThrowIfCancellationRequested();
            await Task.Run(() => AppUpdater.StartVerifiedSetup(path, update, directory, token));
            started = true;
            if (!IsDisposed) DialogResult = DialogResult.OK;
        }
        catch (Exception error)
        {
            if (!operation.IsCancellationRequested && !IsDisposed)
            {
                Report(ErrorText(error), true);
                install.Enabled = true;
            }
        }
        finally
        {
            operation.Dispose();
            operation = null;
            if (!started) AppUpdater.TryDeleteDownload(path);
        }
    }

    private static string ErrorText(Exception error)
    {
        if (error is InvalidDataException) return error.Message;
        if (error is OperationCanceledException) return "请求超时，请稍后重试。";
        if (error is HttpRequestException || error is IOException) return "无法完成更新，请检查网络或本机目录权限后重试。";
        return "无法启动更新，请稍后重试。";
    }
}
