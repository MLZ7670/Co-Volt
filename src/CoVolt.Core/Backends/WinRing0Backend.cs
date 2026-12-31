using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using CoVolt.Core.Interop;

namespace CoVolt.Core;

/// <summary>sc.exe / schtasks.exe / powershell 等外部命令调用的通用封装。</summary>
public static class Shell
{
    static Shell()
    {
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { }
    }

    /// <summary>Windows 控制台命令输出使用系统 ANSI 代码页（中文系统为 GBK），非 UTF-8。</summary>
    private static Encoding ConsoleEncoding()
    {
        try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage); }
        catch { return Encoding.Default; }
    }

    public static (int Code, string Output) Run(string fileName, string arguments, int timeoutMs = 10000)
    {
        try
        {
            var enc = ConsoleEncoding();
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = enc,
                StandardErrorEncoding = enc,
            };
            using var proc = Process.Start(psi);
            if (proc is null) return (-1, "无法启动进程");
            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return (-1, "命令执行超时");
            }
            return (proc.ExitCode, (stdout + stderr).Trim());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    public static string System32(string exe) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), exe);

    public static (int Code, string Output) Sc(params string[] args)
    {
        var quoted = string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
        return Run(System32("sc.exe"), quoted, 10000);
    }

    /// <summary>计划任务命令 schtasks.exe（/Create /Query /Delete /TN /TR /SC /RL /F）。/TR 内含 exe 路径引号，需转义内层引号。</summary>
    public static (int Code, string Output) Schtasks(params string[] args)
    {
        var quoted = string.Join(" ", args.Select(a => a.Contains(' ')
            ? "\"" + a.Replace("\"", "\\\"") + "\""
            : a));
        return Run(System32("schtasks.exe"), quoted, 10000);
    }

    public static (int Code, string Output) PowerShell(string arguments, int timeoutMs = 30000)
    {
        var ps = System32(@"WindowsPowerShell\v1.0\powershell.exe");
        if (!File.Exists(ps)) ps = "powershell";
        return Run(ps, $"-NoProfile -NonInteractive -ExecutionPolicy Bypass {arguments}", timeoutMs);
    }
}

/// <summary>Co-Volt 自有 WinRing0 服务（CoVoltWinRing0）：首次运行自动释放驱动并注册服务。</summary>
public sealed class WinRing0Backend : MsrBackendBase
{
    public override ChannelKind Kind => ChannelKind.WinRing0;
    public const string ServiceName = "CoVoltWinRing0";
    public const uint IoctlReadMsr = 0x9C402084;
    public const uint IoctlWriteMsr = 0x9C402088;
    public const string DevicePath = @"\\.\WinRing0_1_2_0";

    public override string Name => "Co-Volt WinRing0";

    private IntPtr _handle = NativeMethods.INVALID_HANDLE_VALUE;
    private string _serviceError = "";

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WriteIn
    {
        public uint Msr;
        public ulong Value;
    }

    public WinRing0Backend()
    {
        _prepare_service();
        if (_serviceError.Length > 0)
            throw new MsrException($"CoVoltWinRing0 不可用：{_serviceError}");
        for (int i = 0; i < 10; i++)
        {
            _handle = NativeMethods.CreateFileW(DevicePath, NativeMethods.GENERIC_ALL_ACCESS,
                NativeMethods.FILE_SHARE_READ_WRITE, IntPtr.Zero, NativeMethods.OPEN_EXISTING, 0, IntPtr.Zero);
            if (_handle != IntPtr.Zero && _handle != NativeMethods.INVALID_HANDLE_VALUE) break;
            Thread.Sleep(300);
        }
        if (_handle == IntPtr.Zero || _handle == NativeMethods.INVALID_HANDLE_VALUE)
        {
            int err = Marshal.GetLastWin32Error();
            string extra = _serviceError.Length > 0 ? _serviceError : "CoVoltWinRing0 服务已启动但设备仍无法打开";
            throw new MsrException($"打开 {DevicePath} 失败（Win32 错误 {err}）。{extra}");
        }
    }

    private void _prepare_service()
    {
        string driver;
        try { driver = EnsureDriverFile(); }
        catch (Exception ex) { _serviceError = ex.Message; return; }

        var (code, output) = Shell.Sc("query", ServiceName);
        if (code == 0 && output.ToUpperInvariant().Contains("RUNNING"))
        {
            Note = "使用 CoVoltWinRing0 服务";
            return;
        }
        if (code != 0)
        {
            (code, output) = Shell.Sc("create", ServiceName, "type=", "kernel", "start=", "demand",
                "binPath=", @"\??\" + driver);
            if (code != 0 && code != 1073)
            {
                _serviceError = $"创建 CoVoltWinRing0 服务失败（{code}）：{output}";
                return;
            }
        }
        (code, output) = Shell.Sc("start", ServiceName);
        if (code == 0 || code == 1056)
        {
            Note = "使用 CoVoltWinRing0 服务";
            return;
        }
        if (code == 183)
        {
            // 设备名被旧 WinRing0 服务占用（常见是 IntelUndervoltWinRing0）
            bool stopped = false;
            foreach (var service in new[] { "IntelUndervoltWinRing0", "WinRing0_1_2_0", "WinRing0" })
            {
                var (stopCode, _) = Shell.Sc("stop", service);
                if (stopCode == 0) { stopped = true; Thread.Sleep(500); }
            }
            if (stopped)
            {
                (code, output) = Shell.Sc("start", ServiceName);
                if (code == 0 || code == 1056)
                {
                    Note = "已接管 WinRing0 设备（CoVoltWinRing0），不再依赖 IntelUndervoltWinRing0";
                    return;
                }
            }
        }
        _serviceError = $"启动 CoVoltWinRing0 服务失败（{code}）：{output}";
    }

    public static string EnsureDriverFile()
    {
        string src = AppPaths.Resource("WinRing0x64.sys");
        Exception? lastErr = null;
        foreach (var dir in new[] { Path.Combine(AppPaths.ProgramDataDir, "driver"), Path.Combine(AppPaths.LocalAppDataDir, "driver") })
        {
            try
            {
                Directory.CreateDirectory(dir);
                string dst = Path.Combine(dir, "CoVoltWinRing0.sys");
                if (!File.Exists(dst) || new FileInfo(dst).Length != new FileInfo(src).Length)
                    File.Copy(src, dst, overwrite: true);
                return dst;
            }
            catch (Exception ex) { lastErr = ex; }
        }
        throw new MsrException($"释放 WinRing0 驱动失败：{lastErr?.Message}");
    }

    public override ulong? Read(uint msr)
    {
        if (_handle == IntPtr.Zero || _handle == NativeMethods.INVALID_HANDLE_VALUE) return null;
        IntPtr inBuf = Marshal.AllocHGlobal(4);
        IntPtr outBuf = Marshal.AllocHGlobal(8);
        try
        {
            Marshal.WriteInt32(inBuf, unchecked((int)msr));
            Marshal.WriteInt64(outBuf, 0);
            bool ok = NativeMethods.DeviceIoControl(_handle, IoctlReadMsr, inBuf, 4, outBuf, 8, out _, IntPtr.Zero);
            if (!ok) return null;
            return unchecked((ulong)Marshal.ReadInt64(outBuf));
        }
        finally
        {
            Marshal.FreeHGlobal(inBuf);
            Marshal.FreeHGlobal(outBuf);
        }
    }

    public override bool Write(uint msr, ulong value)
    {
        if (_handle == IntPtr.Zero || _handle == NativeMethods.INVALID_HANDLE_VALUE) return false;
        int size = Marshal.SizeOf<WriteIn>();
        IntPtr inBuf = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(new WriteIn { Msr = msr, Value = value }, inBuf, false);
            return NativeMethods.DeviceIoControl(_handle, IoctlWriteMsr, inBuf, (uint)size, IntPtr.Zero, 0, out _, IntPtr.Zero);
        }
        finally
        {
            Marshal.FreeHGlobal(inBuf);
        }
    }

    /// <summary>WinRing0 通道的逐核写：把当前线程临时绑定到目标核后读写 MSR（用于 0x150 FIVR 逐核电压/倍频）。</summary>
    public override bool WriteMultiMsr(uint msr, ulong g0, ulong g1, ulong andMask, ulong orMask)
    {
        int cpu = FirstCpu(g0, g1);
        if (cpu < 0 || cpu >= 64) return false;
        UIntPtr old = PinCpu(cpu);
        try
        {
            if (andMask == ulong.MaxValue) return Write(msr, orMask);
            var cur = Read(msr);
            if (cur is null) return false;
            return Write(msr, (cur.Value & andMask) | orMask);
        }
        finally { RestoreAffinity(old); }
    }

    private static int FirstCpu(ulong g0, ulong g1)
    {
        for (int i = 0; i < 64; i++) if (((g0 >> i) & 1) != 0) return i;
        for (int i = 0; i < 64; i++) if (((g1 >> i) & 1) != 0) return 64 + i;
        return -1;
    }

    public override void Dispose()
    {
        if (_handle != IntPtr.Zero && _handle != NativeMethods.INVALID_HANDLE_VALUE)
        {
            NativeMethods.CloseHandle(_handle);
            _handle = IntPtr.Zero;
        }
    }

    /// <summary>停止并删除 CoVoltWinRing0 服务与驱动文件。</summary>
    public static (bool Ok, string Message) RemoveService()
    {
        var (code, output) = Shell.Sc("delete", ServiceName);
        bool removed = false;
        foreach (var baseDir in new[] { AppPaths.ProgramDataDir, AppPaths.LocalAppDataDir })
        {
            string path = Path.Combine(baseDir, "driver", "CoVoltWinRing0.sys");
            try
            {
                if (File.Exists(path)) { File.Delete(path); removed = true; }
            }
            catch { }
        }
        string tail = removed ? "；驱动文件已删除" : "；驱动文件删除失败（可能仍被占用）";
        return (code == 0, output + tail);
    }
}