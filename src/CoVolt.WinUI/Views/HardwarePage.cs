using System.Globalization;
using CoVolt.App.Services;
using CoVolt.Core;
using CoVolt.WinUI.Controls;
using CoVolt.WinUI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CoVolt.WinUI.Views;

/// <summary>硬件访问页：端口 I/O 与物理内存探测（MSR 通道设置仅在设置页）。</summary>
public sealed class HardwarePage : PageBase
{
    private readonly List<Button> _ioButtons = new();
    private readonly TextBox _portBox = Ui.Edit("0x80", "十六进制端口，如 0x80", 120);
    private readonly ComboBox _widthCombo = Ui.Combo(new[] { ("8 位", 8), ("16 位", 16), ("32 位", 32) }, 8);
    private readonly TextBox _portValueBox = Ui.Edit("", "写入值 hex（可选）", 140);
    private readonly TextBlock _portStatus = Ui.Muted("");
    private readonly TextBox _addrBox = Ui.Edit("0x00000000", "物理地址 hex", 150);
    private readonly TextBox _lenBox = Ui.Edit("64", "字节数 4-256", 90);
    private readonly TextBox _writeAddrBox = Ui.Edit("0x00000000", "写 DWord 物理地址 hex", 160);
    private readonly TextBox _writeValueBox = Ui.Edit("0x00000000", "32 位值 hex", 150);
    private readonly TextBlock _memStatus = Ui.Muted("");
    private readonly TextBox _memDump = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
        FontSize = 12, MinHeight = 140, MaxHeight = 220, Text = "",
    };

    public HardwarePage() : this(App.State!) { }

    public HardwarePage(AppState state) : base(state)
    {
        _memDump.Text = Loc.Tr("物理内存内容会显示在这里。");
        var root = Ui.V(0);
        root.Children.Add(Ui.PageTitle("硬件访问"));

        // 端口 I/O
        var portCard = Ui.Card("端口 I/O（InpOutX64）", out var portBody);
        var pWrap = new WrapPanel { HorizontalSpacing = 12, VerticalSpacing = 10 };
        pWrap.Children.Add(Field("端口 (hex)", _portBox));
        pWrap.Children.Add(Field("宽度", _widthCombo));
        pWrap.Children.Add(Field("写入值 (hex)", _portValueBox));
        var pBtns = Ui.H(8);
        var bReadPort = Ui.Btn("读取端口", (_, _) => ReadPort(false));
        var bWritePort = Ui.Btn("写入端口", (_, _) => ReadPort(true));
        pBtns.Children.Add(bReadPort);
        pBtns.Children.Add(bWritePort);
        _ioButtons.Add(bReadPort); _ioButtons.Add(bWritePort);
        pWrap.Children.Add(Field(" ", pBtns));
        portBody.Children.Add(pWrap);
        portBody.Children.Add(_portStatus);
        root.Children.Add(portCard);

        // 物理内存
        var memCard = Ui.Card("物理内存（读取 / 写 DWord，InpOutX64）", out var memBody);
        var mWrap = new WrapPanel { HorizontalSpacing = 12, VerticalSpacing = 10 };
        mWrap.Children.Add(Field("物理地址 (hex)", _addrBox));
        mWrap.Children.Add(Field("长度（字节，4–256，步进 4）", _lenBox));
        var mBtns = Ui.H(8);
        var bBlock = Ui.Btn("读取范围", (_, _) => ReadBlock());
        var bDword = Ui.Btn("读取 DWord", (_, _) => ReadDword());
        mBtns.Children.Add(bBlock);
        mBtns.Children.Add(bDword);
        _ioButtons.Add(bBlock); _ioButtons.Add(bDword);
        mWrap.Children.Add(Field(" ", mBtns));
        memBody.Children.Add(mWrap);
        memBody.Children.Add(_memDump);
        var wWrap = new WrapPanel { HorizontalSpacing = 12, VerticalSpacing = 10 };
        wWrap.Children.Add(Field("写 DWord 地址 (hex)", _writeAddrBox));
        wWrap.Children.Add(Field("值（0x 开头的 32 位十六进制）", _writeValueBox));
        var wBtns = Ui.H(8);
        var bWriteDword = Ui.Btn("写入 DWord", (_, _) => WriteDword());
        wBtns.Children.Add(bWriteDword);
        _ioButtons.Add(bWriteDword);
        wWrap.Children.Add(Field(" ", wBtns));
        memBody.Children.Add(wWrap);
        memBody.Children.Add(_memStatus);
        root.Children.Add(memCard);

        Content = Ui.ScrollPage(root);
    }

    private static StackPanel Field(string label, UIElement control)
    {
        var sp = new StackPanel { Spacing = 3 };
        sp.Children.Add(Ui.Muted(label, 12));
        sp.Children.Add(control);
        return sp;
    }

    public override async void OnShow()
    {
        RefreshAll();
        if (App.IsSelfTest || App.MainWin is null) return;
        if (!State.InpOut.IsOpen)
        {
            // 与 MMIO 实验性写入一致的二步提示：先确认风险，再询问是否立即打开 InpOutX64 驱动
            bool ack = await Dialogs.ConfirmAsync(App.MainWin,
                Loc.Pick("硬件访问提示", "Hardware Access Notice"),
                Loc.Pick("硬件访问页可直接读写端口与物理内存，需要 InpOutX64 驱动。\n\n• 操作不当可能导致电脑蓝屏或系统不稳定。\n• 仅建议了解风险的高级用户继续；不确定请点“取消”。",
                    "This page can read/write I/O ports and physical memory directly and requires the InpOutX64 driver.\n\n• Improper operation may cause a blue screen or system instability.\n• Continue only if you understand the risk; otherwise click Cancel."),
                Loc.Tr("我已了解，继续"), Loc.Tr("取消"));
            if (!ack) { App.MainWin.ReturnToPreviousPage(); return; }

            bool openDriver = await Dialogs.ConfirmAsync(App.MainWin,
                Loc.Pick("打开 InpOutX64", "Enable InpOutX64"),
                Loc.Pick("InpOutX64 驱动未打开，端口 I/O 与物理内存功能不可用。是否现在打开？\n\n• 选“是”立即加载驱动。\n• InpOutX64 是未签名的内核驱动，可能与第三方安全软件冲突，或与支持“内存完整性”的系统不兼容。\n选“否”则保持关闭（仍可在设置页手动开启）。",
                    "The InpOutX64 driver is not open. Port I/O and physical memory access are unavailable. Enable it now?\n\n• Choose Yes to load the driver immediately.\n• InpOutX64 is an unsigned kernel driver that may conflict with third-party security software or Windows Memory Integrity.\nChoose No to stay closed (you can still enable it in Settings)."),
                Loc.Tr("是，打开驱动"), Loc.Tr("否，取消"));
            if (!openDriver) { App.MainWin.ReturnToPreviousPage(); return; }

            State.SetInpOutEnabled(true);
            RefreshInpOut();
            App.MainWin?.SetStatus(State.InpOut.IsOpen
                ? Loc.Tr("InpOutX64 已打开")
                : Loc.Tr("InpOutX64 未能打开，可在设置页重试"));
            return;
        }
        if (State.Config.GetBool("UI", "hw_warn", true))
            await Dialogs.InfoAsync(App.MainWin, Loc.Pick("硬件访问提示", "Hardware Access Notice"),
                Loc.Pick("操作不当可能导致电脑蓝屏。", "Improper operation may cause a blue screen."),
                Loc.Tr("确定"), Dialogs.Win11DialogKind.Warning);
    }
    public override void OnBackendChanged() => RefreshAll();

    private void RefreshAll()
    {
        RefreshInpOut();
    }

    private void RefreshInpOut()
    {
        bool enabled = State.Config.GetBool("UI", "inpout", false);
        foreach (var btn in _ioButtons) btn.IsEnabled = State.InpOut.IsOpen;
    }

    private static bool TryHex(string? text, out ulong value)
    {
        string s = (text ?? "").Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        return ulong.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }

    private void ReadPort(bool write)
    {
        if (!State.InpOut.IsOpen) { Ui.SetStatus(_portStatus, "InpOutX64 未打开（请确认已在设置中启用且驱动可用）", false); return; }
        if (!TryHex(_portBox.Text, out ulong portRaw) || portRaw > 0xFFFF) { Ui.SetStatus(_portStatus, "端口号格式错误（示例：0x80）", false); return; }
        int width = Ui.ComboValue(_widthCombo);
        try
        {
            ushort port = (ushort)portRaw;
            if (write)
            {
                if (!TryHex(_portValueBox.Text, out ulong val)) { Ui.SetStatus(_portStatus, "写入值格式错误（十六进制）", false); return; }
                State.InpOut.WritePort(port, width, (uint)val);
                Ui.SetStatus(_portStatus, $"已写入端口 0x{port:X}（{width} 位）= 0x{(uint)val:X}", true);
            }
            else
            {
                uint v = State.InpOut.ReadPort(port, width);
                Ui.SetStatus(_portStatus, $"端口 0x{port:X}（{width} 位）读回：0x{v:X}", true);
            }
        }
        catch (Exception ex) { Ui.SetStatus(_portStatus, "端口操作失败：" + ex.Message, false); }
    }

    private void ReadDword()
    {
        if (!State.InpOut.IsOpen) { Ui.SetStatus(_memStatus, "InpOutX64 未打开", false); return; }
        if (!TryHex(_addrBox.Text, out ulong addr) || addr > 0x0000FFFFFFFFFFFFUL) { Ui.SetStatus(_memStatus, "物理地址格式错误（十六进制）", false); return; }
        try
        {
            uint v = State.InpOut.ReadPhysicalDword(addr);
            string dump = $"{addr:X8}  DWORD = 0x{v:X8}";
            _memDump.Text = dump;
            Ui.SetStatus(_memStatus, $"GetPhysLong(0x{addr:X}) = 0x{v:X8}", true);
        }
        catch (Exception ex) { _memDump.Text = ex.Message; Ui.SetStatus(_memStatus, "读取失败：" + ex.Message, false); }
    }

    private void ReadBlock()
    {
        if (!State.InpOut.IsOpen) { Ui.SetStatus(_memStatus, "InpOutX64 未打开", false); return; }
        if (!TryHex(_addrBox.Text, out ulong addr) || addr > 0x0000FFFFFFFFFFFFUL) { Ui.SetStatus(_memStatus, "物理地址格式错误（十六进制）", false); return; }
        if (!int.TryParse(_lenBox.Text.Trim(), out int len)) len = 64;
        len = Math.Clamp(len, 4, 256);
        try
        {
            byte[] data = State.InpOut.ReadPhysical(addr, len);
            var sb = new System.Text.StringBuilder();
            for (int offset = 0; offset < data.Length; offset += 16)
            {
                if (offset > 0) sb.Append('\n');
                int count = Math.Min(16, data.Length - offset);
                sb.Append($"{addr + (ulong)offset:X8}  ");
                for (int i = 0; i < 16; i++)
                {
                    sb.Append(i < count ? data[offset + i].ToString("X2") : "  ");
                    sb.Append(i < 15 ? ' ' : ' ');
                }
                sb.Append("  ");
                for (int i = 0; i < count; i++)
                {
                    byte b = data[offset + i];
                    sb.Append(b is >= 32 and < 127 ? (char)b : '.');
                }
            }
            _memDump.Text = sb.ToString();
            Ui.SetStatus(_memStatus, $"已读取物理内存 0x{addr:X}，{data.Length} 字节", true);
        }
        catch (Exception ex) { _memDump.Text = ex.Message; Ui.SetStatus(_memStatus, "读取失败：" + ex.Message, false); }
    }

    private void WriteDword()
    {
        if (!State.InpOut.IsOpen) { Ui.SetStatus(_memStatus, "InpOutX64 未打开", false); return; }
        if (!TryHex(_writeAddrBox.Text, out ulong addr) || addr > 0x0000FFFFFFFFFFFFUL) { Ui.SetStatus(_memStatus, "物理地址格式错误（十六进制）", false); return; }
        if ((addr & 3UL) != 0) { Ui.SetStatus(_memStatus, "写 DWord 地址必须 4 字节对齐", false); return; }
        if (!TryHex(_writeValueBox.Text, out ulong value) || value > 0xFFFFFFFFUL) { Ui.SetStatus(_memStatus, "写入值格式错误（32 位十六进制，0x 开头）", false); return; }
        try
        {
            State.InpOut.WritePhysicalDword(addr, (uint)value);
            string msg = $"已向物理地址 0x{addr:X} 写入 0x{value:X8}";
            _memDump.Text = msg;
            Ui.SetStatus(_memStatus, msg, true);
        }
        catch (Exception ex) { _memDump.Text = ex.Message; Ui.SetStatus(_memStatus, "SetPhysLong 失败：" + ex.Message, false); }
    }
}