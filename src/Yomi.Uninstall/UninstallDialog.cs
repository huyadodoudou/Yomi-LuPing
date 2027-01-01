using System;
using System.Drawing;
using System.Windows.Forms;

namespace Yomi.Uninstall
{
    /// <summary>
    /// Confirmation dialog with opt-in cleanup of user data. Settings, logs and
    /// recordings are kept unless the user ticks them.
    /// </summary>
    internal sealed class UninstallDialog : Form
    {
        private readonly CheckBox _settingsCheck;
        private readonly CheckBox _recordingsCheck;

        public bool DeleteUserData => _settingsCheck.Checked;
        public bool DeleteRecordings => _recordingsCheck.Checked;

        public UninstallDialog(string directory)
        {
            Text = "卸载 Yomi 录屏";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(462, 262);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 9f);
            BackColor = Color.FromArgb(20, 23, 28);
            ForeColor = Color.FromArgb(232, 235, 240);

            var title = new Label
            {
                Text = "卸载 Yomi 录屏",
                Font = new Font("Microsoft YaHei UI", 12.5f, FontStyle.Bold),
                ForeColor = Color.White,
                AutoSize = true,
                Location = new Point(20, 16),
            };
            Controls.Add(title);

            var info = new Label
            {
                Text = "将删除以下位置里由 Yomi 安装的程序文件,以及桌面/开始菜单快捷方式和应用条目:\n" + directory,
                AutoSize = false,
                Size = new Size(422, 52),
                Location = new Point(20, 52),
                ForeColor = Color.FromArgb(172, 178, 188),
            };
            Controls.Add(info);

            _settingsCheck = new CheckBox
            {
                Text = "同时删除用户设置和日志 (%LOCALAPPDATA%\\Yomi)",
                AutoSize = true,
                Location = new Point(20, 120),
                ForeColor = Color.FromArgb(232, 235, 240),
                BackColor = Color.Transparent,
            };
            Controls.Add(_settingsCheck);

            _recordingsCheck = new CheckBox
            {
                Text = "同时删除录像文件 (保存目录里由 Yomi 生成的录像)",
                AutoSize = true,
                Location = new Point(20, 150),
                ForeColor = Color.FromArgb(232, 235, 240),
                BackColor = Color.Transparent,
            };
            Controls.Add(_recordingsCheck);

            var hint = new Label
            {
                Text = "不勾选时,设置、日志和录像都会保留(默认)。",
                AutoSize = true,
                Location = new Point(20, 186),
                ForeColor = Color.FromArgb(136, 142, 152),
            };
            Controls.Add(hint);

            var cancel = new Button
            {
                Text = "取消",
                DialogResult = DialogResult.Cancel,
                Location = new Point(236, 214),
                Size = new Size(100, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(36, 40, 47),
                ForeColor = Color.FromArgb(220, 224, 230),
                UseVisualStyleBackColor = false,
                Cursor = Cursors.Hand,
            };
            cancel.FlatAppearance.BorderColor = Color.FromArgb(58, 64, 74);
            Controls.Add(cancel);

            var uninstall = new Button
            {
                Text = "卸载",
                DialogResult = DialogResult.OK,
                Location = new Point(344, 214),
                Size = new Size(100, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(200, 50, 43),
                ForeColor = Color.White,
                UseVisualStyleBackColor = false,
                Cursor = Cursors.Hand,
            };
            uninstall.FlatAppearance.BorderSize = 0;
            Controls.Add(uninstall);

            AcceptButton = uninstall;
            CancelButton = cancel;
        }
    }
}
