using Yomi.Core;

namespace Yomi.Controls;

/// <summary>
/// Dark confirmation dialog used for the portable (no installer) build: it
/// explains that the folder can simply be deleted, and offers opt-in cleanup of
/// settings/logs and recordings before exiting.
/// </summary>
public sealed class UninstallDialog : Form
{
    private readonly ApexCheckBox _userCheck;
    private readonly ApexCheckBox _recordingCheck;

    public bool DeleteUserData { get; private set; }
    public bool DeleteRecordings { get; private set; }

    public UninstallDialog(string folder)
    {
        Text = "卸载 Yomi 录屏";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(486, 258);
        BackColor = ApexTheme.Bg;
        ForeColor = ApexTheme.Text;
        Font = ApexTheme.Font(9f);

        var title = new Label
        {
            Text = "卸载绿色版",
            Font = ApexTheme.Font(12f, FontStyle.Bold),
            ForeColor = ApexTheme.Text,
            BackColor = ApexTheme.Bg,
            AutoSize = true,
            Location = new Point(22, 18),
        };
        Controls.Add(title);

        var info = new Label
        {
            Text = "Yomi 没有安装到系统里(纯绿色版)。请直接删除这个文件夹:\n" + folder +
                   "\n\n勾选下面的选项后点「清理并退出」,会顺便清除对应的用户数据:",
            Font = ApexTheme.Font(9f),
            ForeColor = ApexTheme.Muted,
            BackColor = ApexTheme.Bg,
            AutoSize = false,
            Size = new Size(442, 92),
            Location = new Point(22, 52),
        };
        Controls.Add(info);

        _userCheck = new ApexCheckBox
        {
            Text = "同时删除用户设置和日志 (%LOCALAPPDATA%\\Yomi)",
            Location = new Point(22, 152),
            Width = 442,
        };
        Controls.Add(_userCheck);

        _recordingCheck = new ApexCheckBox
        {
            Text = "同时删除录像文件 (保存目录里由 Yomi 生成的录像)",
            Location = new Point(22, 182),
            Width = 442,
        };
        Controls.Add(_recordingCheck);

        var cancel = new ApexButton
        {
            Text = "取消",
            Location = new Point(256, 216),
            Size = new Size(100, 30),
        };
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        Controls.Add(cancel);

        var ok = new ApexButton
        {
            Text = "清理并退出",
            Accent = true,
            Location = new Point(364, 216),
            Size = new Size(100, 30),
        };
        ok.Click += (_, _) =>
        {
            DeleteUserData = _userCheck.Checked;
            DeleteRecordings = _recordingCheck.Checked;
            DialogResult = DialogResult.OK;
            Close();
        };
        Controls.Add(ok);

        AcceptButton = ok;
        CancelButton = cancel;
    }
}
