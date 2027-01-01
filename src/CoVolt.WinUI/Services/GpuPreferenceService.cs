using System.Runtime.InteropServices;
using CoVolt.Core.Interop;
using Microsoft.Win32;

namespace CoVolt.WinUI.Services;

/// <summary>
/// 混合显卡机型上「显示输出接在独显」（独显直连 / MUX 独显模式）时：
/// 开机瞬间由自启计划任务拉起的进程可能早于独显就绪，XAML/D3D 会绑到核显，
/// 整场通过核显渲染→独显输出的跨显卡路径呈现，被压到约 30fps（表现为整场发肉）；
/// 之后手动重开的进程绑到独显即可恢复 140+fps。
///
/// 判断不按厂商、也不按显存容量猜「谁是不是独显」（核显在 BIOS 里分配 2GB UMA 时
/// DedicatedVideoMemory 也会报 2GB，会被误判），而是直接用 Windows 自己的分类：
/// IDXGIFactory6::EnumAdapterByGpuPreference(0, HIGH_PERFORMANCE) 与 (0, MINIMUM_POWER)
/// 返回的适配器 LUID 不同 ⇒ 系统确认存在「高性能 / 省电」两块 GPU；
/// 再看带显示输出的那块适配器是不是 HIGH_PERFORMANCE 那一块。
/// 只有同时满足下面三条才写 Windows 图形首选项「高性能」
/// （HKCU\Software\Microsoft\DirectX\UserGpuPreferences，值名 = exe 完整路径，数据 GpuPreference=2;）：
///   1) 系统给出两块不同 GPU（高性能 ≠ 省电），单 GPU 机器无跨显卡问题；
///   2) 恰好只有一块适配器连接显示输出（多屏各接一块时情况不明，保守不动）；
///   3) 这块带输出的适配器就是系统的「高性能」适配器。
/// 显示输出接在「省电（核显）」上的 Optimus 混合机型、纯核显、纯独显无核显等一律不做任何修改。
/// </summary>
public static class GpuPreferenceService
{
    private const string PrefKey = @"Software\Microsoft\DirectX\UserGpuPreferences";
    private const string HighPerformance = "GpuPreference=2;";
    private const int PreferenceHighPerformance = 2;
    private const int PreferenceMinimumPower = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public long AdapterLuid;
        public uint Flags;
    }

    private delegate int EnumAdapters1Delegate(IntPtr factory, uint index, out IntPtr adapter);
    private delegate int EnumOutputsDelegate(IntPtr adapter, uint index, out IntPtr output);
    private delegate int GetDesc1Delegate(IntPtr adapter, ref DXGI_ADAPTER_DESC1 desc);
    private delegate int EnumAdapterByGpuPreferenceDelegate(IntPtr factory, uint adapter, int preference, ref Guid riid, out IntPtr ppvAdapter);

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

    private readonly struct AdapterInfo
    {
        public readonly uint VendorId;
        public readonly ulong DedicatedBytes;
        public readonly bool HasOutput;
        public readonly long Luid;
        public AdapterInfo(uint vendorId, ulong dedicatedBytes, bool hasOutput, long luid)
        {
            VendorId = vendorId; DedicatedBytes = dedicatedBytes; HasOutput = hasOutput; Luid = luid;
        }
    }

    private static string VendorName(uint id) => id switch
    {
        0x10DE => "NVIDIA",
        0x1002 or 0x1022 => "AMD",
        0x8086 => "Intel",
        _ => "other"
    };

    /// <summary>枚举全部硬件适配器（跳过 Basic Render Driver 等软件适配器）；失败返回 null。</summary>
    private static List<AdapterInfo>? EnumerateHardwareAdapters(IntPtr factory)
    {
        // IDXGIFactory1 / IDXGIAdapter1 虚表槽位（x64 与 x86 一致）：
        // IDXGIFactory1::EnumAdapters1 = 12；IDXGIAdapter::EnumOutputs = 7；IDXGIAdapter1::GetDesc1 = 10。
        var list = new List<AdapterInfo>();
        IntPtr fvt = Marshal.ReadIntPtr(factory);
        var enumAdapters1 = Marshal.GetDelegateForFunctionPointer<EnumAdapters1Delegate>(Marshal.ReadIntPtr(fvt, 12 * IntPtr.Size));
        for (uint i = 0; i < 16; i++)
        {
            if (enumAdapters1(factory, i, out IntPtr adapter) != 0 || adapter == IntPtr.Zero) break;
            try
            {
                IntPtr avt = Marshal.ReadIntPtr(adapter);
                var getDesc1 = Marshal.GetDelegateForFunctionPointer<GetDesc1Delegate>(Marshal.ReadIntPtr(avt, 10 * IntPtr.Size));
                var desc = new DXGI_ADAPTER_DESC1();
                if (getDesc1(adapter, ref desc) != 0) continue;
                if ((desc.Flags & 2) != 0) continue; // DXGI_ADAPTER_FLAG_SOFTWARE（Basic Render Driver）
                var enumOutputs = Marshal.GetDelegateForFunctionPointer<EnumOutputsDelegate>(Marshal.ReadIntPtr(avt, 7 * IntPtr.Size));
                bool hasOutput;
                if (enumOutputs(adapter, 0, out IntPtr output) == 0)
                {
                    if (output != IntPtr.Zero) Marshal.Release(output);
                    hasOutput = true;
                }
                else hasOutput = false;
                list.Add(new AdapterInfo(desc.VendorId, desc.DedicatedVideoMemory.ToUInt64(), hasOutput, desc.AdapterLuid));
            }
            finally { Marshal.Release(adapter); }
        }
        return list;
    }

    /// <summary>用 Windows 自己的分类取某偏好下的首选适配器 LUID；不支持该接口时返回 null。</summary>
    private static long? QueryPreferredAdapterLuid(IntPtr factory, int preference)
    {
        // IDXGIFactory6::EnumAdapterByGpuPreference = 29（IDXGIFactory5 之后的新槽位）。
        Guid iidFactory6 = new("C1B6694F-FF09-44A9-B03C-77900A0A1D17");
        Guid iidAdapter1 = new("29038F61-3839-4626-91FD-086879011A05");
        IntPtr pFactory6 = IntPtr.Zero;
        try
        {
            Guid iidSelf = iidFactory6;
            if (Marshal.QueryInterface(factory, ref iidSelf, out pFactory6) != 0 || pFactory6 == IntPtr.Zero) return null;
            IntPtr vt = Marshal.ReadIntPtr(pFactory6);
            var enumByPref = Marshal.GetDelegateForFunctionPointer<EnumAdapterByGpuPreferenceDelegate>(Marshal.ReadIntPtr(vt, 29 * IntPtr.Size));
            Guid riid = iidAdapter1;
            if (enumByPref(pFactory6, 0, preference, ref riid, out IntPtr adapter) != 0 || adapter == IntPtr.Zero) return null;
            try
            {
                IntPtr avt = Marshal.ReadIntPtr(adapter);
                var getDesc1 = Marshal.GetDelegateForFunctionPointer<GetDesc1Delegate>(Marshal.ReadIntPtr(avt, 10 * IntPtr.Size));
                var desc = new DXGI_ADAPTER_DESC1();
                if (getDesc1(adapter, ref desc) != 0) return null;
                return desc.AdapterLuid;
            }
            finally { Marshal.Release(adapter); }
        }
        finally
        {
            if (pFactory6 != IntPtr.Zero) Marshal.Release(pFactory6);
        }
    }

    /// <summary>启动时调用（后台线程即可）：仅在「显示输出接在系统认定的高性能 GPU、且另有一块省电 GPU」时写入本 exe 的高性能显卡首选项。</summary>
    public static void EnsureForDiscreteDisplay()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            Guid iidFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
            if (CreateDXGIFactory1(ref iidFactory1, out IntPtr factory) != 0 || factory == IntPtr.Zero)
            {
                AppLog.Write("gpu pref: create DXGI factory failed, skip");
                return;
            }
            try
            {
                var adapters = EnumerateHardwareAdapters(factory);
                string summary = string.Join("+", adapters.Select(a =>
                    $"0x{a.VendorId:X4}({VendorName(a.VendorId)})/{(a.HasOutput ? "output" : "no-output")}/{a.DedicatedBytes / (1024 * 1024)}MB/luid=0x{a.Luid:X}"));

                int displayCount = 0;
                AdapterInfo display = default;
                foreach (var a in adapters)
                {
                    if (!a.HasOutput) continue;
                    displayCount++;
                    display = a;
                }

                long? highPerfLuid = QueryPreferredAdapterLuid(factory, PreferenceHighPerformance);
                long? minPowerLuid = QueryPreferredAdapterLuid(factory, PreferenceMinimumPower);
                if (!highPerfLuid.HasValue || !minPowerLuid.HasValue)
                {
                    AppLog.Write($"gpu pref: EnumAdapterByGpuPreference unavailable, skip [{summary}]");
                    return;
                }

                // 1) 系统认为高性能和省电是同一块 → 单 GPU 机器，不存在跨显卡呈现
                if (highPerfLuid.Value == minPowerLuid.Value)
                {
                    AppLog.Write($"gpu pref: single GPU (highPerf=minPower=0x{highPerfLuid.Value:X}), skip [{summary}]");
                    return;
                }
                // 2) 多块适配器都接显示输出（如多屏各接一块）或都没有输出：情况不明，保守不动
                if (displayCount != 1)
                {
                    AppLog.Write($"gpu pref: {displayCount} display adapter(s), ambiguous, skip [{summary}]");
                    return;
                }
                // 3) 显示输出接在省电（核显）上（Optimus / 混合输出）：保持默认，不做修改
                if (display.Luid != highPerfLuid.Value)
                {
                    AppLog.Write($"gpu pref: display on non-high-performance GPU 0x{display.Luid:X} (highPerf=0x{highPerfLuid.Value:X}), skip [{summary}]");
                    return;
                }

                using var key = Registry.CurrentUser.CreateSubKey(PrefKey);
                if (key is null) return;
                if (key.GetValue(exe) as string == HighPerformance) return;
                key.SetValue(exe, HighPerformance, RegistryValueKind.String);
                AppLog.Write($"gpu pref: set high-performance GPU for {exe} (display=highPerf=0x{display.Luid:X}, minPower=0x{minPowerLuid.Value:X}, [{summary}])");
            }
            finally { Marshal.Release(factory); }
        }
        catch (Exception ex) { AppLog.Write("gpu pref error: " + ex.Message); }
    }
}
