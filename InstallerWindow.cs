using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class SetupWindow : Form
{
    private readonly string setup, registered;
    private readonly bool remove;
    private readonly StudioInput directory = new StudioInput("安装位置", "");
    private readonly Label title = Brand.Text("", StudioTheme.Strong, StudioTheme.Text);
    private readonly Label preview = MakeLabel(45);
    private readonly Label detail = MakeLabel(35);
    private readonly Label status = MakeLabel(52);
    private readonly SetupButton primary = new SetupButton("安装", true);
    private readonly SetupButton cancel = new SetupButton("取消");
    private readonly SetupButton browse = new SetupButton("浏览…");
    private readonly SetupCheck desktop = new SetupCheck("创建桌面快捷方式");
    private readonly SetupCheck startMenu = new SetupCheck("创建开始菜单快捷方式");
    private readonly SetupCheck startup = new SetupCheck("开机自动启动");
    private readonly SetupCheck tray = new SetupCheck("开机自启时静默隐藏到托盘");
    private readonly SetupCheck launch = new SetupCheck("安装完成后立即启动 MusicCue Live");
    private readonly SetupCheck deleteData = new SetupCheck("同时删除用户声音配置与绑定数据（data 文件夹）");
    private readonly SetupProgress progress = new SetupProgress();
    private readonly Timer animation = new Timer { Interval = 16 };
    private readonly TableLayoutPanel form;
    private readonly long payloadSize;
    private bool busy, finished, selfDelete;
    private int targetProgress;
    private string target;

    internal SetupWindow(string setup, string location, string registered, bool remove)
    {
        this.setup = setup;
        this.registered = registered;
        this.remove = remove;
        payloadSize = remove ? 0 : InstallerEngine.PayloadBytes() + new FileInfo(setup).Length;
        SetupStyle.Apply(this, 634, remove ? 352 : 562);
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = StudioTheme.Insets(26, 16, 26, 16) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(63)));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(50)));
        root.Controls.Add(SetupStyle.Header(title, (remove ? "从当前电脑移除程序与快捷方式" : "当前用户安装 · 快捷方式与开机启动") + "  ·  " + AppVersion.Display), 0, 0);

        form = new TableLayoutPanel { ColumnCount = 1, Margin = Padding.Empty, Padding = StudioTheme.Insets(0, 12, 0, 8) };
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var scroll = new DarkScrollPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        root.Controls.Add(scroll, 0, 1);
        if (remove)
        {
            target = location;
            title.Text = Text = "卸载 MusicCue Live";
            primary.Text = "卸载";
            preview.Text = "安装目录  " + location;
            detail.Text = "默认保留 data 中的声音绑定和偏好设置。";
            Row(preview, 45);
            Row(detail, 37);
            Row(deleteData, 35);
        }
        else
        {
            var pathLine = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            pathLine.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pathLine.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, StudioTheme.S(100)));
            directory.Dock = browse.Dock = DockStyle.Fill;
            browse.Margin = StudioTheme.Insets(8, 0, 0, 0);
            pathLine.Controls.Add(directory, 0, 0);
            pathLine.Controls.Add(browse, 1, 0);
            Row(Brand.Text("安装位置", StudioTheme.Body, StudioTheme.Text), 27);
            Row(pathLine, 39);
            Row(preview, 45);
            Row(detail, 33);
            Row(desktop, 29);
            Row(startMenu, 29);
            Row(startup, 29);
            tray.Margin = StudioTheme.Insets(24, 0, 0, 0);
            Row(tray, 29);
            Row(launch, 32);
            using (var integration = new InstallerIntegration(location))
            {
                var options = integration.Detect(InstallerEngine.SamePath(registered, location) || File.Exists(Path.Combine(location, InstallerEngine.AppExe)));
                desktop.Checked = options.Desktop;
                startMenu.Checked = options.StartMenu;
                startup.Checked = options.Startup;
                tray.Checked = options.Tray;
                launch.Checked = options.Launch;
            }
            tray.Enabled = startup.Checked;
            startup.CheckedChanged += (sender, e) => tray.Enabled = startup.Checked;
            browse.Click += (sender, e) => Browse();
            directory.Input.Text = location;
            directory.Input.TextChanged += (sender, e) => Preview();
            Preview();
        }
        Row(status, 47);
        Row(progress, 12);
        scroll.Mount(form, width => form.PreferredSize.Height);

        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty, Padding = StudioTheme.Insets(0, 10, 0, 0) };
        primary.Width = StudioTheme.S(132);
        cancel.Width = StudioTheme.S(96);
        cancel.DialogResult = DialogResult.Cancel;
        footer.Controls.Add(primary);
        footer.Controls.Add(cancel);
        root.Controls.Add(footer, 0, 2);
        Controls.Add(root);
        AcceptButton = primary;
        CancelButton = cancel;
        primary.Click += async (sender, e) => await Execute();
        animation.Tick += (sender, e) => { if (progress.Value < targetProgress) progress.Value = Math.Min(progress.Value + 4, targetProgress); };
        FormClosing += (sender, e) => e.Cancel = busy;
        FormClosed += (sender, e) => {
            animation.Dispose();
            if (selfDelete) InstallerEngine.ScheduleSelfDelete(target);
        };
    }

    private static Label MakeLabel(int height)
    { return new Label { Font = StudioTheme.Small, ForeColor = StudioTheme.Muted, Height = StudioTheme.S(height), AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft }; }

    private void Row(Control control, int height)
    {
        int row = form.RowCount;
        form.RowCount++;
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(height)));
        control.Dock = DockStyle.Fill;
        form.Controls.Add(control, 0, row);
    }

    private void Browse()
    {
        using (var dialog = new FolderBrowserDialog { Description = "选择安装基准目录", ShowNewFolderButton = true })
        {
            if (Directory.Exists(target)) dialog.SelectedPath = target;
            else if (target != null && Directory.Exists(Path.GetDirectoryName(target))) dialog.SelectedPath = Path.GetDirectoryName(target);
            if (dialog.ShowDialog(this) == DialogResult.OK) directory.Input.Text = dialog.SelectedPath;
        }
    }

    private void Preview()
    {
        try
        {
            target = InstallerEngine.Target(directory.Input.Text);
            preview.Text = "实际安装目录  " + target;
            bool existing = File.Exists(Path.Combine(target, InstallerEngine.AppExe)) || InstallerEngine.SamePath(target, registered);
            detail.Text = (existing ? "检测到已有安装。升级会保留 data 配置。\n" : "") + "预估占用空间  " + (payloadSize / (1024.0 * 1024)).ToString("0.0") + " MB";
            Text = title.Text = existing ? "更新 MusicCue Live" : "安装 MusicCue Live";
            primary.Text = existing ? "立即更新" : "立即安装";
            primary.Enabled = true;
        }
        catch (Exception error)
        {
            target = null;
            Text = title.Text = "安装 MusicCue Live";
            primary.Text = "立即安装";
            preview.Text = "请选择有效的本地安装目录。";
            detail.Text = InstallerProgram.ErrorMessage(error);
            primary.Enabled = false;
        }
    }

    private async Task Execute()
    {
        if (finished) { Close(); return; }
        if (busy || target == null) return;
        string destination = target;
        bool running = InstalledProcess.IsRunning(destination);
        if (running && !SetupPrompt.Show(this, "MusicCue Live 正在运行", "关闭此安装目录中的 MusicCue Live 后继续。如果程序未及时响应，安装器会结束该进程。", true)) return;
        var options = new InstallOptions { Desktop = desktop.Checked, StartMenu = startMenu.Checked, Startup = startup.Checked,
            Tray = tray.Checked, Launch = launch.Checked, DeleteData = deleteData.Checked, CloseRunning = running };
        busy = true;
        primary.Enabled = cancel.Enabled = false;
        directory.Enabled = browse.Enabled = desktop.Enabled = startMenu.Enabled = startup.Enabled = tray.Enabled = launch.Enabled = deleteData.Enabled = false;
        status.ForeColor = StudioTheme.Muted;
        targetProgress = progress.Value = 0;
        animation.Start();
        var updates = new Progress<Tuple<int, string>>(report => { targetProgress = report.Item1; status.Text = report.Item2; });
        Action<int, string> reportProgress = (value, text) => ((IProgress<Tuple<int, string>>)updates).Report(Tuple.Create(value, text));
        try
        {
            selfDelete = await Task.Run(() => RunWork(destination, options, reportProgress));
            await Task.Delay(350);
            progress.Value = 100;
            finished = true;
            primary.Text = "完成";
            if (!remove && options.Launch)
            {
                try { InstallerProgram.Launch(destination); }
                catch (Exception error) { status.Text = "安装已完成。无法自动启动。" + InstallerProgram.ErrorMessage(error); return; }
                busy = false;
                Close();
            }
        }
        catch (Exception error)
        {
            status.ForeColor = StudioTheme.CoralHover;
            status.Text = InstallerProgram.ErrorMessage(error);
        }
        finally
        {
            busy = false;
            if (!IsDisposed)
            {
                animation.Stop();
                primary.Enabled = true;
                cancel.Enabled = !finished;
                if (!finished)
                {
                    directory.Enabled = browse.Enabled = desktop.Enabled = startMenu.Enabled = startup.Enabled = launch.Enabled = deleteData.Enabled = true;
                    tray.Enabled = startup.Checked;
                }
            }
        }
    }

    private bool RunWork(string destination, InstallOptions options, Action<int, string> report)
    {
        if (remove) return InstallerEngine.Uninstall(destination, setup, options, report);
        InstallerEngine.Install(destination, setup, options, report);
        return false;
    }
}

internal static class SetupStyle
{
    internal static void Apply(Form form, int width, int height)
    {
        form.Icon = Brand.AppIcon;
        form.Font = StudioTheme.Body;
        form.BackColor = StudioTheme.Canvas;
        form.ForeColor = StudioTheme.Text;
        form.AutoScaleMode = AutoScaleMode.None;
        var work = Screen.FromPoint(Cursor.Position).WorkingArea.Size;
        form.ClientSize = new Size(Math.Min(StudioTheme.S(width), work.Width - 32), Math.Min(StudioTheme.S(height), work.Height - 72));
        form.StartPosition = FormStartPosition.CenterScreen;
        form.FormBorderStyle = FormBorderStyle.FixedDialog;
        form.MinimizeBox = form.MaximizeBox = false;
        StudioTheme.AttachDarkFrame(form);
    }

    internal static Control Header(Label title, string subtitle)
    {
        var header = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        header.Controls.Add(new BrandMark { Location = StudioTheme.PointAt(0, 2), Size = StudioTheme.SizeAt(48, 48), BackColor = StudioTheme.Canvas });
        title.Font = StudioTheme.Display;
        title.Location = StudioTheme.PointAt(61, -2);
        var caption = Brand.Text(subtitle, StudioTheme.Small, StudioTheme.Muted);
        caption.Location = StudioTheme.PointAt(64, 34);
        header.Controls.Add(title);
        header.Controls.Add(caption);
        header.Paint += (sender, e) => e.Graphics.DrawLine(StudioTheme.Pen(StudioTheme.Border), 0, header.Height - 1, header.Width, header.Height - 1);
        return header;
    }
}

internal sealed class SetupButton : StudioFieldButton
{
    private readonly bool primary;
    private bool hover;

    internal SetupButton(string text, bool primary = false) : base(text)
    {
        Text = text;
        this.primary = primary;
        MouseEnter += (sender, e) => { hover = true; Invalidate(); };
        MouseLeave += (sender, e) => { hover = false; Invalidate(); };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Color fill = !Enabled ? StudioTheme.Card : primary ? (hover ? StudioTheme.CoralHover : StudioTheme.Coral) : (hover ? StudioTheme.Hover : StudioTheme.Surface);
        Color edge = Focused ? StudioTheme.CoralHover : StudioTheme.GhostBorder;
        StudioTheme.Shape(e.Graphics, Rectangle.Inflate(ClientRectangle, -1, -1), StudioTheme.ButtonRadius, fill, edge);
        TextRenderer.DrawText(e.Graphics, Text, StudioTheme.Strong, ClientRectangle, Enabled ? StudioTheme.Text : StudioTheme.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

internal sealed class SetupCheck : CheckBox
{
    internal SetupCheck(string text)
    {
        Text = text;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(StudioTheme.Canvas);
        int size = StudioTheme.S(17);
        var box = new Rectangle(StudioTheme.S(3), (Height - size) / 2, size, size);
        Color edge = Focused ? StudioTheme.CoralHover : StudioTheme.GhostBorder;
        StudioTheme.Shape(g, box, 4, Checked && Enabled ? StudioTheme.Coral : StudioTheme.Surface, edge);
        Color color = Enabled ? StudioTheme.Text : StudioTheme.Muted;
        if (Checked)
        {
            using (var pen = new Pen(color, StudioTheme.Sf(1.5f)))
                g.DrawLines(pen, new[] { new Point(box.Left + StudioTheme.S(4), box.Top + StudioTheme.S(8)),
                    new Point(box.Left + StudioTheme.S(7), box.Top + StudioTheme.S(11)), new Point(box.Left + StudioTheme.S(13), box.Top + StudioTheme.S(5)) });
        }
        var bounds = new Rectangle(box.Right + StudioTheme.S(9), 0, Math.Max(0, Width - box.Right - StudioTheme.S(9)), Height);
        TextRenderer.DrawText(g, Text, StudioTheme.Body, bounds, color, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }
}

internal sealed class SetupProgress : Control
{
    private int value;
    internal int Value { get { return value; } set { this.value = value; Invalidate(); } }

    internal SetupProgress() { SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true); }

    protected override void OnPaint(PaintEventArgs e)
    {
        StudioTheme.Shape(e.Graphics, ClientRectangle, 6, StudioTheme.Surface, StudioTheme.Border);
        var bar = Rectangle.Inflate(ClientRectangle, -1, -1);
        bar.Width = bar.Width * value / 100;
        StudioTheme.Shape(e.Graphics, bar, 6, StudioTheme.Coral, Color.Transparent);
    }
}

internal static class SetupPrompt
{
    internal static bool Show(IWin32Window owner, string heading, string text, bool confirmation)
    {
        using (var dialog = new Form())
        {
            SetupStyle.Apply(dialog, 470, 220);
            dialog.Text = "MusicCue Live";
            if (owner != null) dialog.StartPosition = FormStartPosition.CenterParent;
            var title = Brand.Text(heading, StudioTheme.Strong, StudioTheme.Text);
            title.Location = StudioTheme.PointAt(23, 22);
            var content = new Label { Location = StudioTheme.PointAt(23, 61), Size = StudioTheme.SizeAt(420, 88), Text = text, ForeColor = StudioTheme.Muted };
            var yes = new SetupButton(confirmation ? "关闭并继续" : "确定", true) { Bounds = new Rectangle(StudioTheme.PointAt(310, 159), StudioTheme.SizeAt(133, 38)), DialogResult = DialogResult.OK };
            dialog.Controls.AddRange(new Control[] { title, content, yes });
            dialog.AcceptButton = yes;
            if (confirmation)
            {
                var no = new SetupButton("取消") { Bounds = new Rectangle(StudioTheme.PointAt(205, 159), StudioTheme.SizeAt(96, 38)), DialogResult = DialogResult.Cancel };
                dialog.Controls.Add(no);
                dialog.CancelButton = no;
            }
            return dialog.ShowDialog(owner) == DialogResult.OK;
        }
    }
}
