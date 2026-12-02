using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

internal sealed class AudioRouteDialog : Form
{
    private readonly StudioSelect stream = new StudioSelect("推流输出") { Placeholder = "暂无可用音频设备" };
    private readonly StudioSelect monitor = new StudioSelect("本地监听") { Placeholder = "暂无可用音频设备" };
    internal AudioRouting Routing { get; private set; }

    internal AudioRouteDialog(AudioRouting current, List<AudioDeviceChoice> devices)
    {
        Text = "音频输出 · MusicCue";
        Icon = Brand.AppIcon;
        Font = StudioTheme.Body;
        BackColor = StudioTheme.Card;
        ForeColor = StudioTheme.Text;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = StudioTheme.SizeAt(586, 325);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = MinimizeBox = false;
        StudioTheme.AttachDarkFrame(this);
        var frame = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = StudioTheme.Insets(24, 14, 24, 13) };
        frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(59)));
        frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(CueEditor.FooterHeight)));
        frame.Controls.Add(CueEditor.CreateHeader("本地音频输出", "选择推流输出与本地监听设备，留空则跟随系统默认"), 0, 0);
        var fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty, Padding = StudioTheme.Insets(0, 14, 0, 0) };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fields.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(74)));
        fields.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(74)));
        AddChoices(stream, devices, current.StreamDevice);
        AddChoices(monitor, devices, current.MonitorDevice);
        fields.Controls.Add(CueEditor.Group("推流输出", stream), 0, 0);
        fields.Controls.Add(CueEditor.Group("本地监听", monitor), 0, 1);
        frame.Controls.Add(fields, 0, 1);
        var cancel = new ModernButton("取消", StudioGlyph.None) { Width = StudioTheme.S(85), Ghost = true, DialogResult = DialogResult.Cancel };
        var save = new ModernButton("应用", StudioGlyph.None) { Width = StudioTheme.S(112), Primary = true };
        save.Enabled = stream.SelectedItem != null && monitor.SelectedItem != null;
        save.Click += (s, e) => {
            Routing = new AudioRouting { StreamDevice = ((AudioDeviceChoice)stream.SelectedItem).Id, MonitorDevice = ((AudioDeviceChoice)monitor.SelectedItem).Id };
            DialogResult = DialogResult.OK;
        };
        frame.Controls.Add(CueEditor.CreateFooter(cancel, save), 0, 2);
        Controls.Add(frame);
        AcceptButton = save; CancelButton = cancel;
    }

    private static void AddChoices(StudioSelect select, List<AudioDeviceChoice> devices, string selected)
    {
        foreach (var d in devices) select.Items.Add(d);
        int index = devices.FindIndex(d => d.Id.Equals(selected ?? "", StringComparison.OrdinalIgnoreCase));
        if (index < 0 && !string.IsNullOrEmpty(selected)) { index = select.Items.Count; select.Items.Add(new AudioDeviceChoice(selected, "未连接的设备")); }
        select.SelectedIndex = Math.Max(0, index);
    }

}
