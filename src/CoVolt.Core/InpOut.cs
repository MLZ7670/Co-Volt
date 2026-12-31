using System.Runtime.InteropServices;

namespace CoVolt.Core;

/// <summary>InpOutX64 可选组件：端口 I/O 与物理内存读写（不提供 MSR 接口）。</summary>
public sealed class InpOut
{
    private IntPtr _lib;
    private bool _disabled;
    public string DllPath { get; private set; } = "";
    public string Error { get; private set; } = "";

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate byte FnInp32(short port);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void FnOut32(short port, byte value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate ushort FnReadUshort(ushort port);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void FnWriteUshort(ushort port, ushort value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint FnReadUlong(uint port);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void FnWriteUlong(uint port, uint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate bool FnGetPhysLong(IntPtr address, out uint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate bool FnSetPhysLong(IntPtr address, uint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate IntPtr FnMapPhysToLin(IntPtr address, uint length, out IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate bool FnUnmapPhysicalMemory(IntPtr handle, IntPtr ptr);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnIsOpen();

    private FnInp32? _inp32;
    private FnOut32? _out32;
    private FnReadUshort? _readUshort;
    private FnWriteUshort? _writeUshort;
    private FnReadUlong? _readUlong;
    private FnWriteUlong? _writeUlong;
    private FnGetPhysLong? _getPhysLong;
    private FnSetPhysLong? _setPhysLong;
    private FnMapPhysToLin? _mapPhys;
    private FnUnmapPhysicalMemory? _unmap;
    private FnIsOpen? _isOpen;

    public InpOut(bool load = true)
    {
        _disabled = !load;
        if (load) Load();
    }

    private void Load()
    {
        _disabled = false;
        Error = "";
        DllPath = "";
        _lib = IntPtr.Zero;
        var candidates = new List<string>();
        try { candidates.Add(AppPaths.Resource("InpOutx64.dll")); } catch { }
        candidates.Add(@"C:\Program Files\ThinkBook Toolkit\InpOutx64.dll");
        candidates.Add(@"C:\Program Files\ThinkBook Toolkit\AmdPowerHelper\inpoutx64.dll");
        candidates.Add(@"C:\Windows\System32\InpOutx64.dll");

        string last = "";
        foreach (var path in candidates)
        {
            if (!File.Exists(path)) continue;
            try
            {
                IntPtr lib = NativeLibrary.Load(path);
                _inp32 = Get<FnInp32>(lib, "Inp32");
                _out32 = Get<FnOut32>(lib, "Out32");
                _readUshort = Get<FnReadUshort>(lib, "DlPortReadPortUshort");
                _writeUshort = Get<FnWriteUshort>(lib, "DlPortWritePortUshort");
                _readUlong = Get<FnReadUlong>(lib, "DlPortReadPortUlong");
                _writeUlong = Get<FnWriteUlong>(lib, "DlPortWritePortUlong");
                _getPhysLong = Get<FnGetPhysLong>(lib, "GetPhysLong");
                _setPhysLong = Get<FnSetPhysLong>(lib, "SetPhysLong");
                _mapPhys = Get<FnMapPhysToLin>(lib, "MapPhysToLin");
                _unmap = Get<FnUnmapPhysicalMemory>(lib, "UnmapPhysicalMemory");
                _isOpen = Get<FnIsOpen>(lib, "IsInpOutDriverOpen");
                _lib = lib;
                DllPath = path;
                break;
            }
            catch (Exception ex) { last = $"{path}: {ex.Message}"; }
        }
        if (_lib == IntPtr.Zero)
        {
            Error = last.Length > 0 ? last : "未找到 InpOutx64.dll";
            return;
        }
        if (!IsOpen)
        {
            Shell.Sc("start", "inpoutx64");
            Thread.Sleep(400);
        }
        if (!IsOpen) Error = "InpOutX64 驱动未运行（服务 inpoutx64 未安装或启动失败）";
    }

    private static T? Get<T>(IntPtr lib, string name) where T : Delegate
    {
        if (!NativeLibrary.TryGetExport(lib, name, out IntPtr p) || p == IntPtr.Zero) return null;
        return Marshal.GetDelegateForFunctionPointer<T>(p);
    }

    public bool IsOpen
    {
        get
        {
            try { return _lib != IntPtr.Zero && _isOpen is not null && _isOpen() != 0; }
            catch { return false; }
        }
    }

    public void Reload()
    {
        if (_lib != IntPtr.Zero) { try { NativeLibrary.Free(_lib); } catch { } }
        Load();
    }

    /// <summary>在设置页关闭 InpOutX64：卸载 DLL 句柄并标记为“未启用”，不影响已启动的系统服务。</summary>
    public void Disable()
    {
        if (_lib != IntPtr.Zero) { try { NativeLibrary.Free(_lib); } catch { } }
        _lib = IntPtr.Zero;
        _inp32 = null; _out32 = null; _readUshort = null; _writeUshort = null;
        _readUlong = null; _writeUlong = null; _getPhysLong = null; _setPhysLong = null;
        _mapPhys = null; _unmap = null; _isOpen = null;
        DllPath = "";
        Error = "";
        _disabled = true;
    }

    private void RequireOpen()
    {
        if (!IsOpen) throw new InvalidOperationException(Error.Length > 0 ? Error : "InpOutX64 驱动不可用");
    }

    // ---------- 端口 I/O ----------

    public uint ReadPort(ushort port, int width)
    {
        RequireOpen();
        return width switch
        {
            1 => _inp32!(unchecked((short)port)),
            2 => _readUshort!(port),
            _ => _readUlong!(port),
        };
    }

    public void WritePort(ushort port, int width, uint value)
    {
        RequireOpen();
        switch (width)
        {
            case 1: _out32!(unchecked((short)port), (byte)(value & 0xFF)); break;
            case 2: _writeUshort!(port, (ushort)(value & 0xFFFF)); break;
            default: _writeUlong!(port, value); break;
        }
    }

    // ---------- 物理内存 ----------

    public byte[] ReadPhysical(ulong address, int length)
    {
        RequireOpen();
        length = Math.Max(1, Math.Min(4096, length));
        IntPtr ptr = _mapPhys!(unchecked((IntPtr)(long)address), (uint)length, out IntPtr handle);
        if (ptr != IntPtr.Zero)
        {
            try
            {
                var buf = new byte[length];
                Marshal.Copy(ptr, buf, 0, length);
                return buf;
            }
            finally
            {
                try { _unmap!(handle, ptr); } catch { }
            }
        }
        if (length >= 4 && _getPhysLong!(unchecked((IntPtr)(long)address), out uint value))
            return BitConverter.GetBytes(value);
        throw new InvalidOperationException("MapPhysToLin/GetPhysLong 读取失败（地址未对齐或被系统保护）");
    }

    public uint ReadPhysicalDword(ulong address)
    {
        RequireOpen();
        if (!_getPhysLong!(unchecked((IntPtr)(long)address), out uint value))
            throw new InvalidOperationException("GetPhysLong 失败");
        return value;
    }

    public void WritePhysicalDword(ulong address, uint value)
    {
        RequireOpen();
        if (!_setPhysLong!(unchecked((IntPtr)(long)address), value))
            throw new InvalidOperationException("SetPhysLong 失败");
    }

    public void WritePhysical(ulong address, byte[] data)
    {
        RequireOpen();
        if (data.Length == 0) return;
        IntPtr ptr = _mapPhys!(unchecked((IntPtr)(long)address), (uint)data.Length, out IntPtr handle);
        if (ptr == IntPtr.Zero) throw new InvalidOperationException("MapPhysToLin 写入失败（地址未对齐或被系统保护）");
        try { Marshal.Copy(data, 0, ptr, data.Length); }
        finally { try { _unmap!(handle, ptr); } catch { } }
    }

    public string StatusText()
    {
        if (_disabled) return "已在设置中关闭";
        if (_lib == IntPtr.Zero) return Error.Length > 0 ? Error : "未找到 InpOutx64.dll";
        return (IsOpen ? "驱动已打开" : "驱动未打开") + " · " + DllPath;
    }
}