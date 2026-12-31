using System.Runtime.InteropServices;
using CoVolt.Core.Interop;
using Microsoft.Win32;

namespace CoVolt.Core;

/// <summary>
/// iocbios2 独立通道：走 MSR 0x150，不碰 WinRing0/PawnIO。
/// 本程序在 resources\iocbios2 随包附带驱动三件套与仅驱动安装脚本：
/// 已有 iocbios2 内核服务时直接启动复用、不覆盖原驱动；干净机器首次使用自动注册内核服务。
/// 设备 \\.\IOCBIOS2，按注册表 ImagePath 匹配 iocbios2.sys 自动识别服务名。
/// </summary>
public sealed class Iocbios2Backend : MsrBackendBase
{
    public override ChannelKind Kind => ChannelKind.Iocbios2;
    public override string Name => "iocbios2 独立通道";
    public override bool IsOcmb => true;

    public const string DevicePath = @"\\.\IOCBIOS2";
    public const uint IoctlReadMsr = 0x89FFE420;
    public const uint IoctlWriteMsr = 0x89FFE430;
    public const uint IoctlWriteMultiMsr = 0x89FFE440;
    public const uint IoctlGetMemoryMask = 0x89FFE4C0;
    public const uint IoctlReadSpd = 0x89FFE4C4;
    public const uint IoctlWriteXmpDdr5 = 0x89FFE4C8;

    private IntPtr _handle = NativeMethods.INVALID_HANDLE_VALUE;
    private IntPtr _mutex;

    // 复用 IOCTL 输入/输出缓冲区：OC Mailbox 每次刷新上百条命令、每条多次 IOCTL，
    // 旧实现每次都 AllocHGlobal/FreeHGlobal，既慢又制造大量非托管堆分配。
    private readonly object _ioLock = new();
    private IntPtr _readIn, _readOut, _writeIn, _writeOut, _writeMultiIn, _maskOut, _spdIn, _spdOut, _xmpIn;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct ReadIn { public uint Msr; public ulong Pad; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WriteIn { public uint Msr; public ulong Value; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WriteMultiIn
    {
        public ulong G0;
        public ulong G1;
        public uint Msr;
        public ulong AndMask;
        public ulong OrMask;
    }

    public Iocbios2Backend()
    {
        _mutex = NativeMethods.CreateMutexW(IntPtr.Zero, false, @"Global\Access_Intel_OC_Mailbox");
        PrepareService();
        EnableSystemEnvPrivilege();
        for (int i = 0; i < 10; i++)
        {
            _handle = NativeMethods.CreateFileW(DevicePath, NativeMethods.GENERIC_ALL_ACCESS,
                NativeMethods.FILE_SHARE_READ_WRITE, IntPtr.Zero, NativeMethods.OPEN_EXISTING,
                NativeMethods.FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);
            if (_handle != IntPtr.Zero && _handle != NativeMethods.INVALID_HANDLE_VALUE) break;
            Thread.Sleep(300);
        }
        if (_handle == IntPtr.Zero || _handle == NativeMethods.INVALID_HANDLE_VALUE)
        {
            int err = Marshal.GetLastWin32Error();
            throw new MsrException($"打开 {DevicePath} 失败（Win32 错误 {err}）；请确认 iocbios2 内核服务已运行。");
        }
        _readIn = Marshal.AllocHGlobal(Math.Max(Marshal.SizeOf<ReadIn>(), 8));
        _readOut = Marshal.AllocHGlobal(8);
        _writeIn = Marshal.AllocHGlobal(Math.Max(Marshal.SizeOf<WriteIn>(), 12));
        _writeOut = Marshal.AllocHGlobal(4);
        _writeMultiIn = Marshal.AllocHGlobal(Marshal.SizeOf<WriteMultiIn>());
        _maskOut = Marshal.AllocHGlobal(1);
        _spdIn = Marshal.AllocHGlobal(1);
        _spdOut = Marshal.AllocHGlobal(2048);
        _xmpIn = Marshal.AllocHGlobal(66);
    }

    /// <summary>按驱动文件路径查找 iocbios2 内核服务名，不硬编码服务名。</summary>
    private static string? FindServiceName()
    {
        try
        {
            using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            if (services is null) return null;
            foreach (string name in services.GetSubKeyNames())
            {
                try
                {
                    using var key = services.OpenSubKey(name);
                    if (key?.GetValue("ImagePath") is not string image) continue;
                    string normalized = image.Replace('/', '\\');
                    if (normalized.Contains(@"\iocbios2.sys", StringComparison.OrdinalIgnoreCase) ||
                        normalized.EndsWith("iocbios2", StringComparison.OrdinalIgnoreCase) ||
                        normalized.EndsWith("iocbios2.sys", StringComparison.OrdinalIgnoreCase))
                        return name;
                }
                catch { }
            }
        }
        catch { }
        return null;
    }

    private void PrepareService()
    {
        string? serviceName = FindServiceName();
        if (!string.IsNullOrEmpty(serviceName))
        {
            var (code, output) = Shell.Sc("query", serviceName);
            if (code == 0 && output.ToUpperInvariant().Contains("RUNNING"))
            {
                Note = "已连接 iocbios2 独立通道（内核服务运行中）";
                return;
            }
            if (code == 0)
            {
                (code, output) = Shell.Sc("start", serviceName);
                if (code == 0 || code == 1056)
                {
                    Note = "已启动 iocbios2 内核服务（未覆盖原有驱动）";
                    return;
                }
                throw new MsrException($"iocbios2 内核服务存在但启动失败（{code}）：{output}");
            }
        }

        // 本程序随包附带 iocbios2 驱动三件套 + 安装脚本：干净机器仅注册 iocbios2 内核服务，
        // 已存在原厂服务时由脚本复用，不覆盖原有驱动。
        InstallBundledDriver();

        serviceName = FindServiceName();
        if (!string.IsNullOrEmpty(serviceName))
        {
            var (code, output) = Shell.Sc("query", serviceName);
            if (code == 0 && output.ToUpperInvariant().Contains("RUNNING"))
            {
                Note = "已用随包 iocbios2 驱动注册内核服务（无需安装原厂调校程序）";
                return;
            }
            if (code == 0)
            {
                (code, output) = Shell.Sc("start", serviceName);
                if (code == 0 || code == 1056)
                {
                    Note = "已用随包 iocbios2 驱动注册并启动内核服务";
                    return;
                }
                throw new MsrException($"随包 iocbios2 内核服务注册成功但启动失败（{code}）：{output}");
            }
        }
        throw new MsrException(
            "已运行随包 iocbios2 驱动安装脚本，但仍未找到 iocbios2 内核服务；" +
            "请查看启动日志中的脚本输出，或改用 WinRing0 / PawnIO 通道。");
    }

    private static void InstallBundledDriver()
    {
        string srcRoot = Path.Combine(AppPaths.ResourceDir, "iocbios2");
        string[] rels =
        {
            "Install-Driver.ps1",
            Path.Combine("driver", "iocbios2.sys"),
            Path.Combine("driver", "xtucomponent.cat"),
            Path.Combine("driver", "xtucomponent.inf"),
        };
        foreach (var rel in rels)
        {
            if (!File.Exists(Path.Combine(srcRoot, rel)))
                throw new MsrException($"缺少随包 iocbios2 驱动文件：resources\\iocbios2\\{rel}；请确认程序包完整。");
        }

        string? script = null;
        string lastErr = "";
        foreach (var workRoot in new[]
        {
            Path.Combine(AppPaths.ProgramDataDir, "driver", "iocbios2"),
            Path.Combine(AppPaths.LocalAppDataDir, "driver", "iocbios2"),
        })
        {
            try
            {
                Directory.CreateDirectory(Path.Combine(workRoot, "driver"));
                foreach (var rel in rels)
                    File.Copy(Path.Combine(srcRoot, rel), Path.Combine(workRoot, rel), overwrite: true);
                script = Path.Combine(workRoot, "Install-Driver.ps1");
                break;
            }
            catch (Exception ex) { lastErr = ex.Message; }
        }
        if (script is null)
            throw new MsrException($"释放随包 iocbios2 驱动失败：{lastErr}");

        var (code, output) = Shell.PowerShell($"-File \"{script}\"", 120000);
        if (code != 0)
            throw new MsrException($"仅注册 iocbios2 内核服务失败（exit={code}）：{Tail(output)}");
    }

    private static string Tail(string text, int max = 600)
    {
        text = (text ?? "").Trim();
        return text.Length <= max ? text : text[^max..];
    }

    public override ulong? Read(uint msr)
    {
        if (_handle == IntPtr.Zero || _handle == NativeMethods.INVALID_HANDLE_VALUE) return null;
        lock (_ioLock)
        {
            Marshal.StructureToPtr(new ReadIn { Msr = msr, Pad = 0 }, _readIn, false);
            Marshal.WriteInt64(_readOut, 0);
            bool ok = NativeMethods.DeviceIoControl(_handle, IoctlReadMsr, _readIn, (uint)Marshal.SizeOf<ReadIn>(),
                _readOut, 8, out _, IntPtr.Zero);
            return ok ? unchecked((ulong)Marshal.ReadInt64(_readOut)) : null;
        }
    }

    private bool WriteRaw(uint msr, ulong value)
    {
        if (_handle == IntPtr.Zero || _handle == NativeMethods.INVALID_HANDLE_VALUE) return false;
        lock (_ioLock)
        {
            Marshal.StructureToPtr(new WriteIn { Msr = msr, Value = value }, _writeIn, false);
            Marshal.WriteInt32(_writeOut, 0);
            return NativeMethods.DeviceIoControl(_handle, IoctlWriteMsr, _writeIn, (uint)Marshal.SizeOf<WriteIn>(),
                _writeOut, 4, out _, IntPtr.Zero);
        }
    }

    public override bool Write(uint msr, ulong value) => WriteRaw(msr, value);

    public override bool WriteMultiMsr(uint msr, ulong g0, ulong g1, ulong andMask, ulong orMask)
    {
        if (_handle == IntPtr.Zero || _handle == NativeMethods.INVALID_HANDLE_VALUE) return false;
        lock (_ioLock)
        {
            Marshal.StructureToPtr(new WriteMultiIn { G0 = g0, G1 = g1, Msr = msr, AndMask = andMask, OrMask = orMask },
                _writeMultiIn, false);
            Marshal.WriteInt32(_writeOut, 0);
            return NativeMethods.DeviceIoControl(_handle, IoctlWriteMultiMsr, _writeMultiIn, (uint)Marshal.SizeOf<WriteMultiIn>(),
                _writeOut, 4, out _, IntPtr.Zero);
        }
    }

    public override byte? MemoryMask()
    {
        if (_handle == IntPtr.Zero || _handle == NativeMethods.INVALID_HANDLE_VALUE) return null;
        lock (_ioLock)
        {
            Marshal.WriteByte(_maskOut, 0);
            bool ok = NativeMethods.DeviceIoControl(_handle, IoctlGetMemoryMask, IntPtr.Zero, 0, _maskOut, 1, out _, IntPtr.Zero);
            return ok ? Marshal.ReadByte(_maskOut) : null;
        }
    }

    public override (byte[]? Spd, byte[]? Valid)? ReadSpd(int slot)
    {
        if (_handle == IntPtr.Zero || _handle == NativeMethods.INVALID_HANDLE_VALUE) return null;
        lock (_ioLock)
        {
            Marshal.WriteByte(_spdIn, (byte)(slot & 0xFF));
            bool ok = NativeMethods.DeviceIoControl(_handle, IoctlReadSpd, _spdIn, 1, _spdOut, 2048, out _, IntPtr.Zero);
            if (!ok) return null;
            // 与 Python backend.read_spd 一致：返回 (spd=out[1024:2048], valid=out[0:1024])
            var spd = new byte[1024];
            var valid = new byte[1024];
            Marshal.Copy(_spdOut, valid, 0, 1024);
            Marshal.Copy(_spdOut + 1024, spd, 0, 1024);
            return (spd, valid);
        }
    }

    public override bool WriteXmp(int slot, int profile, byte[] data)
    {
        if (data.Length != 64) return false;
        if (_handle == IntPtr.Zero || _handle == NativeMethods.INVALID_HANDLE_VALUE) return false;
        lock (_ioLock)
        {
            Marshal.WriteByte(_xmpIn, 0, (byte)(slot & 0xFF));
            Marshal.WriteByte(_xmpIn, 1, (byte)(profile & 0xFF));
            Marshal.Copy(data, 0, _xmpIn + 2, 64);
            return NativeMethods.DeviceIoControl(_handle, IoctlWriteXmpDdr5, _xmpIn, 66, IntPtr.Zero, 0, out _, IntPtr.Zero);
        }
    }

    private static ulong ComposeWord(uint cmd, uint p1, uint p2, uint data) =>
        0x8000000000000000UL | (((ulong)(cmd & 0xFF)) << 32) | (((ulong)(p1 & 0xFF)) << 40) |
        (((ulong)(p2 & 0xFF)) << 48) | (data & 0xFFFFFFFFUL);

    private bool WaitReady(int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        int spins = 0;
        while (true)
        {
            var cur = Read(0x150);
            if (cur is null || ((cur.Value >> 63) & 1) == 0) return true;
            if (Environment.TickCount64 >= deadline) return false;
            if (spins++ < 16) Thread.SpinWait(32); else Thread.Sleep(1);
        }
    }

    private (bool Ok, uint OutData, byte Status) WaitComplete()
    {
        long start = Environment.TickCount64;
        int spins = 0;
        ulong? resp = null;
        while (true)
        {
            var cur = Read(0x150);
            if (cur is null) return (false, 0, 0xFF);
            if (((cur.Value >> 63) & 1) == 0) { resp = cur; break; }
            if (Environment.TickCount64 - start >= 300) break;
            if (spins++ < 16) Thread.SpinWait(32); else Thread.Sleep(1);
        }
        resp ??= Read(0x150);
        if (resp is null) return (false, 0, 0xFF);
        return (true, (uint)(resp.Value & 0xFFFFFFFFUL), (byte)((resp.Value >> 32) & 0xFF));
    }

    public override (bool Ok, uint OutData, byte Status) MailboxCommand(uint cmd, uint p1, uint p2, uint data)
    {
        ulong word = ComposeWord(cmd, p1, p2, data);
        bool locked = false;
        if (_mutex != IntPtr.Zero && _mutex != NativeMethods.INVALID_HANDLE_VALUE)
        {
            uint w = NativeMethods.WaitForSingleObject(_mutex, 5000);
            locked = w == 0 || w == 0x80;
        }
        try
        {
            WaitReady(100);
            if (!WriteRaw(0x150, word)) return (false, 0, 0xFF);
            return WaitComplete();
        }
        finally
        {
            if (locked) NativeMethods.ReleaseMutex(_mutex);
        }
    }

    public override (bool Ok, uint OutData, byte Status) MailboxCommandOnCore(uint cmd, ulong g0, ulong g1,
        uint p1, uint p2, uint data)
    {
        ulong word = ComposeWord(cmd, p1, p2, data);
        bool locked = false;
        if (_mutex != IntPtr.Zero && _mutex != NativeMethods.INVALID_HANDLE_VALUE)
        {
            uint w = NativeMethods.WaitForSingleObject(_mutex, 5000);
            locked = w == 0 || w == 0x80;
        }
        try
        {
            WaitReady(100);
            if (!WriteMultiMsr(0x150, g0, g1, 0xFFFFFFFFFFFFFFFFUL, word)) return (false, 0, 0xFF);
            return WaitComplete();
        }
        finally
        {
            if (locked) NativeMethods.ReleaseMutex(_mutex);
        }
    }

    public static void EnableSystemEnvPrivilege()
    {
        if (!NativeMethods.OpenProcessToken(System.Diagnostics.Process.GetCurrentProcess().Handle,
                NativeMethods.TOKEN_ADJUST_PRIVILEGES | NativeMethods.TOKEN_QUERY, out IntPtr token))
            return;
        try
        {
            if (!NativeMethods.LookupPrivilegeValueW(null, "SeSystemEnvironmentPrivilege", out var luid)) return;
            var tp = new NativeMethods.TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = NativeMethods.SE_PRIVILEGE_ENABLED,
            };
            NativeMethods.AdjustTokenPrivileges(token, false, ref tp, (uint)Marshal.SizeOf(tp), IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            NativeMethods.CloseHandle(token);
        }
    }

    private static void FreeBuf(ref IntPtr p)
    {
        if (p != IntPtr.Zero) { Marshal.FreeHGlobal(p); p = IntPtr.Zero; }
    }

    public override void Dispose()
    {
        if (_handle != IntPtr.Zero && _handle != NativeMethods.INVALID_HANDLE_VALUE)
        {
            NativeMethods.CloseHandle(_handle);
            _handle = NativeMethods.INVALID_HANDLE_VALUE;
        }
        lock (_ioLock)
        {
            FreeBuf(ref _readIn); FreeBuf(ref _readOut); FreeBuf(ref _writeIn); FreeBuf(ref _writeOut);
            FreeBuf(ref _writeMultiIn); FreeBuf(ref _maskOut); FreeBuf(ref _spdIn); FreeBuf(ref _spdOut); FreeBuf(ref _xmpIn);
        }
        if (_mutex != IntPtr.Zero && _mutex != NativeMethods.INVALID_HANDLE_VALUE)
        {
            NativeMethods.CloseHandle(_mutex);
            _mutex = IntPtr.Zero;
        }
    }
}

/// <summary>后端选择与 ACE 进程检测。</summary>
public static class BackendFactory
{
    public static string Normalize(string? prefer)
    {
        string p = (prefer ?? "winring0").Trim().ToLowerInvariant();
        return p switch
        {
            "auto" => "winring0", // 自动通道已移除，旧配置按默认 WinRing0 处理
            "winring0" or "pawnio" or "iocbios2" or "ipf" => p,
            // 旧版配置值兼容：旧版用其它别名表示 iocbios2 通道。
            _ => "iocbios2",
        };
    }

    public static (MsrBackendBase? Backend, string Note) Open(string prefer = "winring0")
    {
        string raw = (prefer ?? "winring0").Trim().ToLowerInvariant();
        if (raw == "auto") raw = "winring0";
        bool explicitIoc = raw == "iocbios2";
        bool explicitIpf = raw == "ipf";
        bool legacyIoc = raw.Length > 0 && raw is not ("winring0" or "pawnio" or "iocbios2" or "ipf");
        if (raw == "ipf")
        {
            try { var b = new IpfBackend(); return (b, b.Note); }
            catch (Exception ex)
            {
                return (null,
                    $"强制 IPF 独立通道（实验性功能）失败：{ex.Message}\n" +
                    "请确认是 Ultra 200S/HX（含 Plus）、BIOS 开放 OCMB，且 IPF 运行库与驱动服务可用（首次使用时会自动尝试仅注册驱动）。");
            }
        }
        if (raw == "winring0")
        {
            try { var b = new WinRing0Backend(); return (b, b.Note); }
            catch (Exception ex)
            {
                return (null, $"强制 Co-Volt WinRing0 失败：{ex.Message}\n请在设置中改选其他通道，或确认 WinRing0 驱动/服务可用。");
            }
        }
        if (raw == "pawnio")
        {
            try { return (new PawnIOBackend(), ""); }
            catch (Exception ex) { return (null, $"强制 PawnIO 失败：{ex.Message}"); }
        }
        if (explicitIoc || legacyIoc)
        {
            try { var b = new Iocbios2Backend(); return (b, b.Note); }
            catch (Exception ex) { return (null, $"强制 iocbios2 独立通道失败：{ex.Message}"); }
        }
        return (null, $"未知通道：{raw}，请在设置中明确选择 WinRing0 / PawnIO / iocbios2 / IPF。");
    }

    private static readonly string[] AceProcs =
    {
        "ace-tray.exe", "anticheatexpert.exe", "ace-boot.exe", "ace-guard",
        "aceguard", "sguard64.exe", "sguardsvc64.exe", "ace-base", "ace-game",
    };

    private static string _aceCacheKey = "";
    private static bool _aceCacheValue;
    private static long _aceCacheTick;

    public static bool IsAceRunning()
    {
        long now = Environment.TickCount64;
        long ttl = _aceCacheValue ? 10000 : 2000;
        if (now - _aceCacheTick < ttl) return _aceCacheValue;

        bool value = false;
        try
        {
            var names = SnapshotProcessNames();
            if (names.Count > 0)
                value = AceProcs.Any(n => names.Contains(n));
            else
            {
                // 与 Python backend.is_ace_running 一致：快照不可用时退回 tasklist（仅异常路径）
                var (code, output) = Shell.Run(Shell.System32("tasklist.exe"), "/FO CSV /NH", 3000);
                if (code == 0)
                {
                    string lower = output.ToLowerInvariant();
                    value = AceProcs.Any(n => lower.Contains(n));
                }
            }
        }
        catch { value = false; }
        _aceCacheValue = value;
        _aceCacheTick = now;
        return value;
    }

    private static HashSet<string> SnapshotProcessNames()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IntPtr snap = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == NativeMethods.INVALID_HANDLE_VALUE) return result;
        try
        {
            var entry = new NativeMethods.PROCESSENTRY32
            {
                dwSize = (uint)Marshal.SizeOf<NativeMethods.PROCESSENTRY32>(),
                szExeFile = "",
            };
            bool ok = NativeMethods.Process32First(snap, ref entry);
            while (ok)
            {
                if (!string.IsNullOrEmpty(entry.szExeFile)) result.Add(entry.szExeFile.ToLowerInvariant());
                entry.szExeFile = "";
                ok = NativeMethods.Process32Next(snap, ref entry);
            }
        }
        finally { NativeMethods.CloseHandle(snap); }
        return result;
    }
}