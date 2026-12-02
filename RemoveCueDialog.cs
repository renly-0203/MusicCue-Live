using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class RemoveCueDialog : Form
{
    internal RemoveCueDialog(Cue cue, bool playing)
    {
        const string title = "移除这条绑定";
        Text = title + " · MusicCue";
        Icon = Brand.AppIcon;
        Font = StudioTheme.Body;
        ForeColor = StudioTheme.Text;
        BackColor = StudioTheme.Card;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = StudioTheme.SizeAt(468, 239);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = MaximizeBox = false;
        StudioTheme.AttachDarkFrame(this);

        var frame = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
            Padding = StudioTheme.Insets(24, 14, 24, 13) };
        frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(59)));
        frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(CueEditor.FooterHeight)));
        frame.Controls.Add(CueEditor.CreateHeader(title, "移除后无法撤销"), 0, 0);

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
            BackColor = StudioTheme.Card, Margin = StudioTheme.Insets(0, 10, 0, 10), Padding = StudioTheme.Insets(12, 7, 12, 7) };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 2; i++) body.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(22)));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var name = AddLine(body, 0, CueWindow.SongName(cue), StudioTheme.Strong, StudioTheme.Text);
        var shortcut = AddLine(body, 1, CueWindow.Shortcut(cue), StudioTheme.KeyFont, StudioTheme.Muted);
        AddLine(body, 2, playing ? "正在播放的音频也会停止。" : "音频文件会保留。", StudioTheme.Small, StudioTheme.Muted);
        body.Paint += (sender, e) => StudioTheme.Shape(e.Graphics, new Rectangle(0, 0, Math.Max(0, body.Width - 1),
            Math.Max(0, body.Height - 1)), StudioTheme.ButtonRadius, StudioTheme.Canvas, StudioTheme.Border);
        var tips = new ToolTip();
        tips.SetToolTip(name, name.Text);
        tips.SetToolTip(shortcut, shortcut.Text);
        Disposed += (sender, e) => tips.Dispose();
        frame.Controls.Add(body, 0, 1);

        var cancel = new ModernButton("取消", StudioGlyph.None) { Ghost = true, Width = StudioTheme.S(85), DialogResult = DialogResult.Cancel };
        var remove = new ModernButton("移除", StudioGlyph.None) { Primary = true, Danger = true, Width = StudioTheme.S(112), DialogResult = DialogResult.OK };
        frame.Controls.Add(CueEditor.CreateFooter(cancel, remove), 0, 2);
        Controls.Add(frame);
        AcceptButton = CancelButton = cancel;
        Shown += (sender, e) => cancel.Focus();
    }

    private static Label AddLine(TableLayoutPanel body, int row, string text, Font font, Color color)
    {
        var label = new Label { Text = text, Font = font, ForeColor = color, BackColor = StudioTheme.Canvas, Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, AutoEllipsis = true, Margin = Padding.Empty };
        body.Controls.Add(label, 0, row);
        return label;
    }
}
