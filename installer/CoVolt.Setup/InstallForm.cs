using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CoVolt.Setup;

/// <summary>浅色多步安装向导：许可协议 → 安装位置 → 正在安装 → 安装完成。</summary>
internal sealed class InstallForm : Form
{
    private static readonly Color White = Color.White;
    private static readonly Color Title = Color.FromArgb(0x1A, 0x1D, 0x24);
    private static readonly Color Body = Color.FromArgb(0x37, 0x41, 0x51);
    private static readonly Color Muted = Color.FromArgb(0x6B, 0x72, 0x80);
    private static readonly Color Border = Color.FromArgb(0xC8, 0xCD, 0xD6);
    private static readonly Color FooterBg = Color.FromArgb(0xF3, 0xF5, 0xF8);
    private static readonly Color FooterLine = Color.FromArgb(0xDD, 0xE1, 0xE8);
    private static readonly Color Accent = Color.FromArgb(0x2F, 0x6F, 0xEB);

    private readonly Label _stepTitle = new();
    private readonly Label _stepSub = new();
    private readonly PictureBox _logo = new() { SizeMode = PictureBoxSizeMode.Zoom };
    private readonly Panel _pageLicense = new(), _pageLocation = new(), _pageProgress = new(), _pageDone = new();
    private readonly RadioButton _agree = new(), _disagree = new();
    private readonly TextBox _dir = new();
    private readonly CheckBox _desktop = new(), _startMenu = new(), _pawnio = new(), _launch = new(), _defenderExclude = new();
    private readonly Label _status = new(), _doneInfo = new();
    private readonly Panel _progressBg = new(), _progressFill = new();
    private readonly Button _back = new(), _next = new(), _cancel = new();
    private int _step;
    private bool _busy;

    [DllImport("imm32.dll")]
    private static extern IntPtr ImmAssociateContext(IntPtr hWnd, IntPtr hIMC);

    /// <summary>统一斜杠并补齐「盘符后缺少反斜杠」的输入，避免中文输入法吞掉 \ 导致 D:Co-Volt 这类无效/相对路径。</summary>
    private static string NormalizeInstallDir(string s)
    {
        s = s.Trim().Replace('/', '\\');
        // 盘符后紧跟非反斜杠字符（如 "D:Co-Volt"）时补成 "D:\Co-Volt"
        if (s.Length >= 3 && char.IsLetter(s[0]) && s[1] == ':' && s[2] != '\\')
            s = s.Insert(2, "\\");
        return s;
    }

    public InstallForm()
    {
        Text = "安装 - Co-Volt 版本 2.0.0";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = UiScale.Sz(740, 580);
        MinimumSize = UiScale.Sz(640, 480);
        BackColor = White;
        ForeColor = Title;
        Font = new Font("Microsoft YaHei UI", 9.5F);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

        // 顶部标题栏区域（白底，右上角大图标）
        var header = new Panel { Dock = DockStyle.Top, Height = UiScale.Px(122), BackColor = White, Padding = UiScale.Pad(32, 22, 32, 0) };
        _stepTitle.Font = new Font("Microsoft YaHei UI", 17F, FontStyle.Bold);
        _stepTitle.ForeColor = Title;
        _stepTitle.AutoSize = true;
        _stepTitle.Location = new Point(UiScale.Px(32), UiScale.Px(22));
        _stepSub.Font = new Font("Microsoft YaHei UI", 10F);
        _stepSub.ForeColor = Body;
        _stepSub.AutoSize = true;
        _stepSub.Location = new Point(UiScale.Px(32), UiScale.Px(62));
        try
        {
            var img = InstallerUtil.AppLogo(UiScale.Px(88));
            if (img is not null) { _logo.Image = img; _logo.Size = img.Size; }
        }
        catch { }
        PositionLogo();
        header.Controls.Add(_stepTitle);
        header.Controls.Add(_stepSub);
        header.Controls.Add(_logo);

        // 底部浅灰操作栏
        var footer = new Panel { Dock = DockStyle.Bottom, Height = UiScale.Px(62), BackColor = FooterBg };
        var btnRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, Padding = UiScale.Pad(32, 12, 32, 12) };
        btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiScale.Px(100)));
        btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiScale.Px(116)));
        btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiScale.Px(112)));
        btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiScale.Px(8)));
        btnRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _back.Text = "上一步(B)";
        _cancel.Text = "取消";
        _next.Text = "下一步(N)";
        foreach (var b in new[] { _back, _cancel, _next })
        {
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = White;
            b.ForeColor = Title;
            b.Dock = DockStyle.Fill;
            b.Margin = UiScale.Pad(0, 0, 8, 0);
            b.FlatAppearance.BorderColor = Border;
        }
        _next.BackColor = Accent;
        _next.ForeColor = White;
        _next.FlatAppearance.BorderColor = Accent;
        _next.Click += OnNext;
        _back.Click += (_, _) => ShowStep(_step - 1);
        _cancel.Click += (_, _) => Close();
        btnRow.Controls.Add(new Panel(), 0, 0);
        btnRow.Controls.Add(_back, 1, 0);
        btnRow.Controls.Add(_next, 2, 0);
        btnRow.Controls.Add(_cancel, 3, 0);
        footer.Controls.Add(btnRow);
        footer.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = FooterLine });

        // 中间内容区
        var body = new Panel { Dock = DockStyle.Fill, BackColor = White, Padding = UiScale.Pad(32, 6, 32, 14) };
        BuildLicensePage();
        BuildLocationPage();
        BuildProgressPage();
        BuildDonePage();
        body.Controls.Add(_pageDone);
        body.Controls.Add(_pageProgress);
        body.Controls.Add(_pageLocation);
        body.Controls.Add(_pageLicense);

        Controls.Add(body);
        Controls.Add(header);
        Controls.Add(footer);
        Resize += (_, _) => PositionLogo();
        FormClosing += (s, e) => { if (_busy) e.Cancel = true; };
        ShowStep(0);
    }

    private void PositionLogo()
    {
        if (_logo.Image is null) return;
        _logo.Location = new Point(Math.Max(UiScale.Px(400), ClientSize.Width - _logo.Width - UiScale.Px(28)), UiScale.Px(18));
    }

    private void BuildLicensePage()
    {
        _pageLicense.Dock = DockStyle.Fill;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(0) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        root.Controls.Add(new Label
        {
            Text = "请仔细阅读下列许可协议。在继续安装前您必须同意这些协议条款。",
            ForeColor = Body, AutoSize = true, Margin = UiScale.Pad(0, 0, 0, 14),
        }, 0, 0);

        var box = new RichTextBox
        {
            ReadOnly = true, ScrollBars = RichTextBoxScrollBars.Vertical,
            BorderStyle = BorderStyle.FixedSingle, BackColor = White, ForeColor = Body,
            Dock = DockStyle.Fill, Margin = UiScale.Pad(0, 0, 0, 16),
            Font = new Font("Microsoft YaHei UI", 9.5F), WordWrap = true,
        };
        var bodyFont = new Font("Microsoft YaHei UI", 9.5F);
        var sectionFont = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Bold);
        var mainTitleFont = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold);
        var subTitleFont = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold);
        var monoFont = new Font("Consolas", 9F);
        var gplTitleFont = new Font("Consolas", 12F, FontStyle.Bold);

        // 全文统一字体、左对齐、自动换行；只对标题与分节行做精确文本查找加粗，避免样式串到正文
        string norm(string s) => s.Replace("\r\n", "\n").Replace("\n", "\r\n");
        box.Text = norm(InstallerUtil.LicenseText) + "\r\n\r\n" +
                   "GNU GENERAL PUBLIC LICENSE\r\nVersion 3, 29 June 2007\r\n" +
                   "（随包开源组件及相关参考代码所附许可全文）\r\n\r\n" +
                   norm(InstallerUtil.GplText());
        box.SelectAll();
        box.SelectionFont = bodyFont;
        box.SelectionColor = Body;
        box.SelectionAlignment = HorizontalAlignment.Left;

        void StyleAt(int from, string needle, Font font, Color color, bool center = false)
        {
            int at = box.Find(needle, from, RichTextBoxFinds.MatchCase);
            if (at < 0) return;
            box.Select(at, needle.Length);
            box.SelectionFont = font;
            box.SelectionColor = color;
            if (center) box.SelectionAlignment = HorizontalAlignment.Center;
        }
        StyleAt(0, "Co-Volt 处理器调校面板 v2.0.0", mainTitleFont, Title, true);
        StyleAt(0, "免责声明与使用条款", subTitleFont, Title, true);
        foreach (string sec in new[]
        {
            "【一】按「原样」提供，无任何担保", "【二】风险自担，责任免除",
            "【三】非官方工具，无关联无背书", "【四】随包组件与专有文件", "【五】安装与同意",
        }) StyleAt(0, sec, sectionFont, Title);
        int gplStart = box.Find("GNU GENERAL PUBLIC LICENSE", 0, RichTextBoxFinds.MatchCase);
        if (gplStart >= 0)
        {
            box.Select(gplStart, box.TextLength - gplStart);
            box.SelectionFont = monoFont;
            box.SelectionColor = Body;
            box.SelectionAlignment = HorizontalAlignment.Left;
            StyleAt(gplStart, "GNU GENERAL PUBLIC LICENSE", gplTitleFont, Title, true);
            StyleAt(gplStart, "Version 3, 29 June 2007", subTitleFont, Body, true);
            StyleAt(gplStart, "（随包开源组件及相关参考代码所附许可全文）", monoFont, Muted, true);
        }
        box.Select(0, 0);
        box.ScrollToCaret();
        root.Controls.Add(box, 0, 1);

        var choices = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, AutoSize = true };
        _agree.Text = "我同意此协议(A)";
        _disagree.Text = "我不同意此协议(D)";
        _disagree.Checked = true;
        foreach (var r in new[] { _agree, _disagree })
        {
            r.ForeColor = Title;
            r.AutoSize = true;
            r.Margin = UiScale.Pad(0, 0, 0, 8);
        }
        _agree.CheckedChanged += (_, _) => { if (_step == 0) _next.Enabled = _agree.Checked; };
        choices.Controls.Add(_agree);
        choices.Controls.Add(_disagree);
        root.Controls.Add(choices, 0, 2);
        _pageLicense.Controls.Add(root);
    }

    private void BuildLocationPage()
    {
        _pageLocation.Dock = DockStyle.Fill;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(0) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void AddAuto(Control c, Padding? margin = null)
        {
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            c.Dock = DockStyle.Fill;
            if (margin.HasValue) c.Margin = margin.Value;
            root.Controls.Add(c, 0, root.RowCount - 1);
        }
        void AddRow(Control c, int h, Padding? margin = null)
        {
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiScale.Px(h)));
            c.Dock = DockStyle.Fill;
            if (margin.HasValue) c.Margin = margin.Value;
            root.Controls.Add(c, 0, root.RowCount - 1);
        }

        AddAuto(new Label { Text = "安装位置", ForeColor = Title, Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold), AutoSize = true }, UiScale.Pad(0, 0, 0, 6));
        AddAuto(new Label { Text = "请选择 Co-Volt 的安装目录，然后单击「安装」。", ForeColor = Body, AutoSize = true }, UiScale.Pad(0, 0, 0, 16));

        var pathRow = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Fill };
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiScale.Px(100)));
        pathRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _dir.Text = InstallerUtil.DefaultInstallDir();
        _dir.BackColor = White;
        _dir.ForeColor = Title;
        _dir.BorderStyle = BorderStyle.FixedSingle;
        _dir.Dock = DockStyle.Fill;
        _dir.Margin = UiScale.Pad(0, 0, 10, 0);
        // 路径输入框禁用中文输入法，避免 "\" 被输入法吞掉或变成全角字符
        _dir.HandleCreated += (_, _) => ImmAssociateContext(_dir.Handle, IntPtr.Zero);
        _dir.TextChanged += (_, _) =>
        {
            string text = _dir.Text;
            string normalized = NormalizeInstallDir(text);
            if (normalized == text) return;
            int caret = _dir.SelectionStart;
            _dir.Text = normalized;
            _dir.SelectionStart = Math.Min(caret + (normalized.Length - text.Length), normalized.Length);
        };
        var browse = new Button
        {
            Text = "浏览…", FlatStyle = FlatStyle.Flat, BackColor = White, ForeColor = Title,
            Dock = DockStyle.Fill, Margin = new Padding(0),
            FlatAppearance = { BorderColor = Border },
        };
        browse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog
            {
                Description = "选择安装目录，将自动在其下创建 Co-Volt 文件夹",
                SelectedPath = _dir.Text,
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            string parent = dlg.SelectedPath.TrimEnd('\\', '/');
            string target = Path.GetFileName(parent).Equals("Co-Volt", StringComparison.OrdinalIgnoreCase)
                ? parent : Path.Combine(parent, "Co-Volt");
            _dir.Text = target;
            try { Directory.CreateDirectory(target); } catch { }
        };
        pathRow.Controls.Add(_dir, 0, 0);
        pathRow.Controls.Add(browse, 1, 0);
        AddRow(pathRow, 34, UiScale.Pad(0, 0, 0, 10));
        AddAuto(new Label
        {
            Text = "升级安装会保留原有 config\\、logs\\ 与 profiles\\ 用户数据。",
            ForeColor = Muted, AutoSize = true,
        }, UiScale.Pad(0, 0, 0, 14));

        _desktop.Text = "创建桌面快捷方式";
        _desktop.Checked = true;
        _startMenu.Text = "在开始菜单创建快捷方式";
        _startMenu.Checked = true;
        _pawnio.Text = "安装PawnIO（PawnIO通道必备驱动，安装后位于 resources\\pawnio\\ 已安装或想稍后安装可不选）";
        _defenderExclude.Text = "仅将本安装目录加入 Windows Defender 排除项";
        _defenderExclude.Checked = false;
        _launch.Text = "安装完成后启动 Co-Volt";
        _launch.Checked = true;
        foreach (var c in new[] { _desktop, _startMenu, _pawnio, _defenderExclude, _launch })
        {
            c.ForeColor = Title;
            c.AutoSize = true;
            c.Margin = UiScale.Pad(0, 0, 24, 8);
        }
        // Defender 项拆为「单行标题 + 缩进说明」两行：单行 CheckBox 的勾选框与文字由系统
        // 垂直居中、必然对齐；说明行左缩进对准标题文字起点，避免多行文本与框框错位
        _defenderExclude.Margin = UiScale.Pad(0, 0, 24, 2);
        var defenderPanel = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Margin = UiScale.Pad(0, 0, 24, 8) };
        defenderPanel.Controls.Add(_defenderExclude, 0, 0);
        defenderPanel.Controls.Add(new Label
        {
            Text = "提高冷启动下软件性能，卸载时自动移除，会略微降低该目录防护。",
            ForeColor = Muted, AutoSize = true,
            MaximumSize = UiScale.Sz(600, 0),
            Margin = UiScale.Pad(18, 2, 0, 0),
        }, 0, 1);
        var checks = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true, AutoSize = true,
        };
        checks.Controls.Add(_desktop);
        checks.Controls.Add(_startMenu);
        checks.Controls.Add(_pawnio);
        checks.Controls.Add(defenderPanel);
        checks.Controls.Add(_launch);
        AddAuto(checks);
        // 用一行吸收剩余高度，避免 AutoSize 行被摊开导致控件间距过大
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(new Panel { Dock = DockStyle.Fill }, 0, root.RowCount - 1);
        _pageLocation.Controls.Add(root);
    }

    private void BuildProgressPage()
    {
        _pageProgress.Dock = DockStyle.Fill;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiScale.Px(10)));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        root.Controls.Add(new Label
        {
            Text = "请稍候，正在安装 Co-Volt…",
            ForeColor = Body, AutoSize = true, Margin = UiScale.Pad(0, 24, 0, 18),
        }, 0, 0);
        _progressBg.BackColor = FooterLine;
        _progressBg.Height = UiScale.Px(10);
        _progressFill.BackColor = Accent;
        _progressFill.Dock = DockStyle.Left;
        _progressFill.Width = 0;
        _progressBg.Controls.Add(_progressFill);
        _progressBg.Dock = DockStyle.Fill;
        _progressBg.Margin = UiScale.Pad(0, 0, 0, 16);
        root.Controls.Add(_progressBg, 0, 1);
        _status.ForeColor = Body;
        _status.AutoSize = true;
        _status.MaximumSize = UiScale.Sz(676, 0);
        root.Controls.Add(_status, 0, 2);
        root.Controls.Add(new Panel { Dock = DockStyle.Fill }, 0, 3);
        _pageProgress.Controls.Add(root);
    }

    private void BuildDonePage()
    {
        _pageDone.Dock = DockStyle.Fill;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiScale.Px(120)));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _doneInfo.ForeColor = Body;
        _doneInfo.AutoSize = true;
        _doneInfo.MaximumSize = UiScale.Sz(676, 0);
        root.Controls.Add(_doneInfo, 0, 0);
        var note = new Label
        {
            Text = "首次以管理员身份运行时，程序会按需注册所需驱动服务。\n" +
                   "您可通过 Windows「设置 → 应用 → 安装的应用」或开始菜单中的「卸载 Co-Volt」移除本程序。",
            ForeColor = Muted, AutoSize = true, MaximumSize = UiScale.Sz(676, 0),
        };
        root.Controls.Add(note, 0, 1);
        root.Controls.Add(new Panel { Dock = DockStyle.Fill }, 0, 2);
        _pageDone.Controls.Add(root);
    }

    private void ShowStep(int step)
    {
        _step = Math.Max(0, Math.Min(3, step));
        _pageLicense.Visible = _step == 0;
        _pageLocation.Visible = _step == 1;
        _pageProgress.Visible = _step == 2;
        _pageDone.Visible = _step == 3;
        (_stepTitle.Text, _stepSub.Text) = _step switch
        {
            0 => ("许可协议", "请在继续安装前阅读以下重要信息。"),
            1 => ("安装位置", "选择 Co-Volt 的安装目录与附加选项。"),
            2 => ("正在安装", "正在解压程序文件并配置快捷方式，请稍候…"),
            _ => ("安装完成", "Co-Volt 已成功安装到您的计算机。"),
        };
        _back.Visible = _step == 1;
        _next.Visible = _step != 2;
        _cancel.Enabled = _step != 2;
        if (_step == 0) { _next.Text = "下一步(N)"; _next.Enabled = _agree.Checked; }
        else if (_step == 1) { _next.Text = "安装(I)"; _next.Enabled = true; }
        else if (_step == 3) { _next.Text = "完成(F)"; _next.Enabled = true; _cancel.Text = "关闭"; }
    }

    private void SetProgress(int pct)
    {
        int w = (int)Math.Round(_progressBg.ClientSize.Width * Math.Max(0, Math.Min(100, pct)) / 100.0);
        _progressFill.Width = w;
    }

    private async void OnNext(object? sender, EventArgs e)
    {
        if (_step == 0) { ShowStep(1); return; }
        if (_step == 3) { Close(); return; }
        if (_step != 1 || _busy) return;

        string dir = NormalizeInstallDir(_dir.Text);
        if (dir.Length < 3)
        {
            MessageBox.Show(this, "请填写安装位置。", "Co-Volt 安装程序", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        bool hadDirectory = Directory.Exists(dir);
        try
        {
            dir = Path.GetFullPath(dir);
            if (File.Exists(dir))
            {
                MessageBox.Show(this, "安装位置不能是文件，请选择目录。", "Co-Volt 安装程序", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Directory.CreateDirectory(dir);
            string test = Path.Combine(dir, ".covolt_write_test");
            File.WriteAllText(test, "");
            File.Delete(test);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "安装目录不可写：" + ex.Message, "Co-Volt 安装程序", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        // 安装前检查是否正在运行 Co-Volt（含托盘后台进程）：询问是否关闭，避免程序文件被占用/安装后旧进程仍在跑
        if (InstallerUtil.IsAppRunning())
        {
            var answer = MessageBox.Show(this,
                "检测到 Co-Volt 正在运行。\n\n安装前需要先关闭正在运行的程序（包括最小化到托盘的后台进程）。\n是否关闭正在运行的 Co-Volt 并继续安装？",
                "Co-Volt 安装程序", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
            if (answer != DialogResult.Yes) return;
            InstallerUtil.CloseRunningApp();
            for (int i = 0; i < 20 && InstallerUtil.IsAppRunning(); i++) System.Threading.Thread.Sleep(150);
            if (InstallerUtil.IsAppRunning())
            {
                MessageBox.Show(this,
                    "未能自动关闭正在运行的 Co-Volt。\n请先在托盘图标上右键选择退出（或在任务管理器中结束 Co-Volt.exe）后，再点击“安装”。",
                    "Co-Volt 安装程序", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }

        _busy = true;
        ShowStep(2);
        _status.Text = "正在解压到 " + dir + " …";
        try
        {
            int count = await Task.Run(() => InstallerUtil.ExtractPayload(dir, (done, total, _) =>
            {
                int pct = total > 0 ? (int)Math.Round(done * 100.0 / total * 0.85) : 0;
                BeginInvoke(new Action(() => SetProgress(pct)));
            }));
            _status.Text = $"解包完成，共 {count} 个文件；正在创建快捷方式与注册表项…";
            SetProgress(90);
            bool defenderExcluded = false;
            await Task.Run(() =>
            {
                if (!InstallerUtil.InstallUninstaller(dir))
                    throw new InvalidOperationException("无法在安装目录内创建 Uninstall.exe，请检查目录权限或安全软件拦截");
                InstallerUtil.WriteRegistry(dir);
                InstallerUtil.CreateShortcuts(dir, _desktop.Checked, _startMenu.Checked);
                if (_defenderExclude.Checked)
                    defenderExcluded = InstallerUtil.AddDefenderExclusion(dir);
            });
            if (_pawnio.Checked)
            {
                string pawn = InstallerUtil.PawnIoSetupPath(dir);
                if (File.Exists(pawn))
                {
                    _status.Text = "正在启动 PawnIO 官方驱动安装程序…";
                    try
                    {
                        int pawnExit = 0;
                        using var proc = Process.Start(new ProcessStartInfo(pawn)
                        {
                            WorkingDirectory = Path.GetDirectoryName(pawn) ?? dir,
                            UseShellExecute = true,
                        });
                        if (proc is not null)
                        {
                            await Task.Run(() => proc.WaitForExit());
                            pawnExit = proc.ExitCode;
                        }
                        if (pawnExit != 0)
                        {
                            MessageBox.Show(this, "PawnIO 安装程序未完成（退出代码 " + pawnExit + "）。\n可稍后手动运行 " + pawn,
                                "Co-Volt 安装程序", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this, "启动 PawnIO 安装程序失败：" + ex.Message + "\n可稍后手动运行 " + pawn,
                            "Co-Volt 安装程序", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
            }
            SetProgress(100);
            _doneInfo.Text = "安装目录：" + dir + "\n共解压 " + count + " 个文件。" +
                (_pawnio.Checked ? "\n如 PawnIO 安装未完成，可稍后手动运行 resources\\pawnio\\PawnIO_setup.exe。" : "") +
                (_defenderExclude.Checked
                    ? (defenderExcluded ? "\n已将本安装目录加入 Windows Defender 排除项。" : "\n未能自动添加 Windows Defender 排除项，可手动添加。")
                    : "");
            ShowStep(3);
            if (_launch.Checked)
            {
                try { Process.Start(new ProcessStartInfo(InstallerUtil.ExePath(dir)) { WorkingDirectory = dir, UseShellExecute = true }); }
                catch { }
                Close();
            }
        }
        catch (Exception ex)
        {
            _busy = false;
            try
            {
                InstallerUtil.DeleteProgramFiles(dir, keepUserData: true);
                if (!hadDirectory)
                {
                    InstallerUtil.RemoveShortcuts();
                    InstallerUtil.RemoveRegistry();
                    InstallerUtil.RemoveGpuPreference(dir);
                }
            }
            catch { }
            ShowStep(1);
            _status.Text = "安装失败：" + ex.Message;
            MessageBox.Show(this, "安装失败：" + ex.Message + "\n已清理本次解压的程序文件，原有配置与日志未受影响。",
                "Co-Volt 安装程序", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { _busy = false; }
    }
}
