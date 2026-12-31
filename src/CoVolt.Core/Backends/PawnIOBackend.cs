using System.Runtime.InteropServices;

namespace CoVolt.Core;

/// <summary>PawnIO 第三方签名通道：加载 pawnio.dll + IntelMSR.bin 模块。</summary>
public sealed class PawnIOManager
{ }

public sealed class PawnIOBackend : MsrBackendBase
{
    public override ChannelKind Kind => ChannelKind.PawnIO;
    public override string Name => "PawnIO";

    private IntPtr _lib;
    private IntPtr _handle;
    public uint Version { get; private set; }

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibraryW(string path);

    [DllImport("kernel32", SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string proc);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool FreeLibrary(IntPtr module);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int FnVersion(out uint version);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int FnOpen(out IntPtr handle);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int FnLoad(IntPtr handle, byte[] blob, nuint size);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int FnExecute(IntPtr handle, [MarshalAs(UnmanagedType.LPStr)] string name,
        ulong[] inBuf, nuint inSize, ulong[] outBuf, nuint outSize, out nuint returned);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int FnClose(IntPtr handle);

    private FnExecute? _execute;
    private FnClose? _close;

    public PawnIOBackend()
    {
        var (dllPath, binPath) = EnsureFiles();
        _lib = LoadLibraryW(dllPath);
        if (_lib == IntPtr.Zero)
            throw new MsrException($"加载 pawnio.dll 失败：Win32 错误 {Marshal.GetLastWin32Error()}");

        var version = GetDelegate<FnVersion>("pawnio_version");
        var open = GetDelegate<FnOpen>("pawnio_open");
        var load = GetDelegate<FnLoad>("pawnio_load");
        _execute = GetDelegate<FnExecute>("pawnio_execute");
        _close = GetDelegate<FnClose>("pawnio_close");

        int hr = version(out uint ver);
        if (hr != 0) throw new MsrException($"pawnio_version 失败 0x{(uint)hr:X8}");
        Version = ver;

        hr = open(out _handle);
        if (hr != 0) throw new MsrException($"pawnio_open 失败 0x{(uint)hr:X8}（需要管理员权限）");

        byte[] blob = File.ReadAllBytes(binPath);
        hr = load(_handle, blob, (nuint)blob.Length);
        if (hr != 0) throw new MsrException($"pawnio_load(IntelMSR.bin) 失败 0x{(uint)hr:X8}");
    }

    private T GetDelegate<T>(string name) where T : Delegate
    {
        IntPtr p = GetProcAddress(_lib, name);
        if (p == IntPtr.Zero) throw new MsrException($"pawnio.dll 缺少导出函数 {name}");
        return Marshal.GetDelegateForFunctionPointer<T>(p);
    }

    private static (string Dll, string Bin) EnsureFiles()
    {
        string srcDll = AppPaths.Resource("pawnio.dll");
        string srcBin = AppPaths.Resource("IntelMSR.bin");
        Exception? lastErr = null;
        foreach (var dir in new[] { Path.Combine(AppPaths.ProgramDataDir, "bin"), Path.Combine(AppPaths.LocalAppDataDir, "bin") })
        {
            try
            {
                Directory.CreateDirectory(dir);
                string dll = Path.Combine(dir, "pawnio.dll");
                string bin = Path.Combine(dir, "IntelMSR.bin");
                if (!File.Exists(dll) || new FileInfo(dll).Length != new FileInfo(srcDll).Length) File.Copy(srcDll, dll, true);
                if (!File.Exists(bin) || new FileInfo(bin).Length != new FileInfo(srcBin).Length) File.Copy(srcBin, bin, true);
                return (dll, bin);
            }
            catch (Exception ex) { lastErr = ex; }
        }
        throw new MsrException($"释放 PawnIO 文件失败：{lastErr?.Message}");
    }

    public override ulong? Read(uint msr)
    {
        if (_handle == IntPtr.Zero || _execute is null) return null;
        var inBuf = new ulong[] { msr };
        var outBuf = new ulong[1];
        int hr = _execute(_handle, "ioctl_read_msr", inBuf, 1, outBuf, 1, out _);
        return hr == 0 ? outBuf[0] : null;
    }

    public override bool Write(uint msr, ulong value)
    {
        if (_handle == IntPtr.Zero || _execute is null) return false;
        var inBuf = new ulong[] { msr, value };
        var outBuf = new ulong[1];
        return _execute(_handle, "ioctl_write_msr", inBuf, 2, outBuf, 0, out _) == 0;
    }

    public override bool WriteMultiMsr(uint msr, ulong g0, ulong g1, ulong andMask, ulong orMask)
    {
        int cpu = -1;
        for (int i = 0; i < 64; i++) if (((g0 >> i) & 1) != 0) { cpu = i; break; }
        if (cpu < 0) for (int i = 0; i < 64; i++) if (((g1 >> i) & 1) != 0) { cpu = 64 + i; break; }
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

    public override void Dispose()
    {
        if (_handle != IntPtr.Zero)
        {
            try { _close?.Invoke(_handle); } catch { }
            _handle = IntPtr.Zero;
        }
        if (_lib != IntPtr.Zero)
        {
            try { FreeLibrary(_lib); } catch { }
            _lib = IntPtr.Zero;
        }
    }
}