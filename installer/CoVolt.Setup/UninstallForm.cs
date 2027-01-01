using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CoVolt.Setup;

internal sealed class UninstallForm : Form
{
    private static readonly Color White = Color.White;
    private static readonly Color Title = Color.FromArgb(0x1A, 0x1D, 0x24);
    private static readonly Color Body = Color.FromArgb(0x37, 0x41, 0x51);
    private static readonly Color Muted = Color.FromArgb(0x6B, 0x72, 0x80);
    private static readonly Color Border = Color.FromArgb(0xC8, 0xCD, 0xD6);
    private static readonly Color FooterBg = Color.FromArgb(0xF3, 0xF5, 0xF8);
    private static readonly Color FooterLine = Color.FromArgb(0xDD, 0xE1, 0xE8);
    private static readonly Color Accent = Color.FromArgb(0xE0, 0x5A, 0x5A);

    private readonly CheckBox _keepData = new();
    private readonly PictureBox _logo = new() { SizeMode = PictureBoxSizeMode.Zoom };
    private readonly Label _status = new();
    private readonly Button _action = new(), _cancel = new();
    private readonly string? _dir;
    private bool _busy, _done;

    public UninstallForm()
    {
        _dir = InstallerUtil.ReadInstallDir();
        Text = "卸载 - Co-Volt 版本 2.0.0";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = UiScale.Sz(720, 420);
        MinimumSize = UiScale.Sz(620, 400);
        BackColor = White;
        ForeColor = Title;
        Font = new Font("Microsoft YaHei UI", 9.5F);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

        var header = new Panel { Dock = DockStyle.Top, Height = UiScale.Px(122), BackColor = White };
        header.Controls.Add(new Label
        {
            Text = "卸载 Co-Volt", Font = new Font("Microsoft YaHei UI", 17F, FontStyle.Bold),
            ForeColor = Title, AutoSize = true, Location = new Point(UiScale.Px(32), UiScale.Px(22)),
        });
        header.Controls.Add(new Label
        {
            Text = "请确认卸载选项，然后单击「卸载」。", Font = new Font("Microsoft YaHei UI", 10F),
            ForeColor = Body, AutoSize = true, Location = new Point(UiScale.Px(32), UiScale.Px(62)),
        });
        try
        {
            var img = InstallerUtil.AppLogo(UiScale.Px(88));
            if (img is not null) { _logo.Image = img; _logo.Size = img.Size; }
        }
        catch { }
        PositionLogo();
        header.Controls.Add(_logo);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = UiScale.Px(62), BackColor = FooterBg };
        var btnRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = UiScale.Pad(32, 12, 32, 12) };
        btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiScale.Px(116)));
        btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiScale.Px(112)));
        btnRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _cancel.Text = "取消";
        _action.Text = "卸载(U)";
        foreach (var b in new[] { _cancel, _action })
        {
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = White;
            b.ForeColor = Title;
            b.Dock = DockStyle.Fill;
            b.Margin = UiScale.Pad(0, 0, 8, 0);
            b.FlatAppearance.BorderColor = Border;
        }
        _action.BackColor = Accent;
        _action.ForeColor = White;
        _action.FlatAppearance.BorderColor = Accent;
        _action.Click += OnUninstall;
        _cancel.Click += (_, _) => Close();
        btnRow.Controls.Add(new Panel(), 0, 0);
        btnRow.Controls.Add(_action, 1, 0);
        btnRow.Controls.Add(_cancel, 2, 0);
        footer.Controls.Add(btnRow);
        footer.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = FooterLine });

        var body = new Panel { Dock = DockStyle.Fill, BackColor = White, Padding = UiScale.Pad(32, 6, 32, 14) };
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(new Label
        {
            Text = _dir is null
                ? "未找到已安装的 Co-Volt 目录，将仅清理快捷方式与卸载项。"
                : "安装目录：" + _dir + "\n将删除程序文件、快捷方式与卸载项。",
            ForeColor = Body, AutoSize = true, MaximumSize = UiScale.Sz(656, 0),
            Margin = UiScale.Pad(0, 0, 0, 16),
        }, 0, 0);
        _keepData.Text = "保留配置与日志（config\\、logs\\、profiles\\）";
        _keepData.Checked = true;
        _keepData.ForeColor = Title;
        _keepData.AutoSize = true;
        _keepData.Margin = UiScale.Pad(0, 0, 0, 16);
        root.Controls.Add(_keepData, 0, 1);
        _status.ForeColor = Body;
        _status.AutoSize = true;
        _status.MaximumSize = UiScale.Sz(656, 0);
        root.Controls.Add(_status, 0, 2);
        root.Controls.Add(new Label
        {
            Text = "卸载过程中会关闭正在运行的 Co-Volt 主程序。",
            ForeColor = Muted, AutoSize = true,
        }, 0, 3);
        body.Controls.Add(root);

        Controls.Add(body);
        Controls.Add(header);
        Controls.Add(footer);
        Resize += (_, _) => PositionLogo();
    }

    private void PositionLogo()
    {
        if (_logo.Image is null) return;
        _logo.Location = new Point(Math.Max(UiScale.Px(400), ClientSize.Width - _logo.Width - UiScale.Px(28)), UiScale.Px(18));
    }

    private async void OnUninstall(object? sender, EventArgs e)
    {
        if (_done) { Close(); return; }
        if (_busy) return;
        if (!InstallerUtil.IsAdmin())
        {
            MessageBox.Show(this, "请以管理员身份运行卸载程序。", "卸载 Co-Volt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _busy = true;
        _action.Enabled = false;
        _cancel.Enabled = false;
        _keepData.Enabled = false;
        _status.Text = "正在卸载…";
        try
        {
            await Task.Run(() =>
            {
                InstallerUtil.CloseRunningApp();
                InstallerUtil.RemoveAutostartTask();
                InstallerUtil.RemoveShortcuts();
                InstallerUtil.RemoveRegistry();
                if (_dir is not null)
                {
                    InstallerUtil.RemoveGpuPreference(_dir);
                    InstallerUtil.RemoveDefenderExclusion(_dir);
                    InstallerUtil.DeleteProgramFiles(_dir, _keepData.Checked);
                    InstallerUtil.ScheduleSelfDelete(_dir);
                }
            });
            _done = true;
            _status.Text = "已卸载。" + (_dir is null ? ""
                : (_keepData.Checked ? "配置与日志仍保留在 " + _dir + "。" : "")
                  + "如需彻底删除，可手动删除目录 " + _dir + "（含 Uninstall.exe）。");
            _status.ForeColor = Body;
            _action.Text = "完成(F)";
            _action.Enabled = true;
            _cancel.Text = "关闭";
            _cancel.Enabled = true;
        }
        catch (Exception ex)
        {
            _busy = false;
            _status.Text = "卸载异常：" + ex.Message;
            _status.ForeColor = Accent;
            _action.Enabled = true;
            _cancel.Enabled = true;
        }
        finally { _busy = false; }
    }
}
