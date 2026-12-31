using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using CoVolt.Core.Msr;

namespace CoVolt.Core;

/// <summary>
/// IPF 独立通道（实验性功能）：仅适用于 Ultra 200S/HX（含 Plus），通过 Intel IPF 服务与
/// IPF 运行库（ClientApi.dll 与提供程序 DLL）访问 Platform.SOC.* 节点与 OC Mailbox（MailboxAction）。
/// 本程序在 resources\ipf 随包附带运行库与官方驱动包：已有服务直接启动复用，
/// 干净机器首次使用自动调用 pnputil 仅安装 IPF 驱动并注册服务。
/// </summary>
public sealed class IpfBackend : MsrBackendBase
{
    public override string Name => "IPF 独立通道（实验性功能）";
    public override ChannelKind Kind => ChannelKind.Ipf;
    public override bool IsOcmb => true;

    private const string MailboxPath = "Platform.SOC.Overclocking";
    private const string ProviderConfig =
        "{\"schema_type\":\"provider_config\",\"schema_revision\":1," +
        "\"body\":{\"local_providers\":[\"XtuProvider.dll\"]}}";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ResultCallback(IntPtr ptr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int IpfCreateFn(IntPtr config, out IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void IpfDestroyFn(IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int IpfGetValueFn(IntPtr handle, IntPtr path, ResultCallback callback);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int IpfExecuteFn(IntPtr handle, IntPtr path, IntPtr payload, ResultCallback callback);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int IpfSetIntFn(IntPtr handle, IntPtr path, long value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int IpfSetStringFn(IntPtr handle, IntPtr path, IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr IpfGetLastErrorFn();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectoryW(string lpPathName);

    private IntPtr _library;
    private IntPtr _handle;
    private IpfCreateFn? _create;
    private IpfDestroyFn? _destroy;
    private IpfGetValueFn? _getValue;
    private IpfExecuteFn? _execute;
    private IpfSetIntFn? _setInt;
    private IpfSetStringFn? _setString;
    private IpfGetLastErrorFn? _getLastError;
    private ResultCallback? _callback;
    private string _lastResult = "";
    private readonly object _ioLock = new();

    private ulong _result;
    private readonly Dictionary<uint, uint> _iccVr = new() { [0] = 0, [1] = 1 };

    public IpfBackend()
    {
        try
        {
            string runtime = FindRuntimeDir()
                ?? throw new MsrException(
                    "未找到 IPF 运行库（ClientApi.dll / XtuProvider.dll）。请确认程序包 resources\\ipf\\runtime 完整，" +
                    "或把运行库放到该目录，也可用环境变量 COVOLT_IPF_RUNTIME 指定运行库目录后重试。");
            EnsureServices();
            LoadRuntime(runtime);
            CreateClient();

            JsonElement? supported;
            try { supported = GetNode("Platform.SOC.Overclocking.Performance.TurboRatio"); }
            catch (MsrException ex)
            {
                throw new MsrException($"当前平台不是 Ultra 200S/HX（含 Plus），或 BIOS 未开放 OCMB；IPF 独立通道不可用。（{ex.Message}）");
            }
            if (supported is null)
                throw new MsrException("当前平台不是 Ultra 200S/HX（含 Plus），或 BIOS 未开放 OCMB；IPF 独立通道不可用。");

            var (cc, vr) = Mailbox(0x04, 0, 0, 0);
            if (cc == 0)
            {
                _iccVr[0] = (vr >> 8) & 0xF;
                _iccVr[1] = (vr >> 13) & 0xF;
            }
            Note = "Intel IPF 提供程序（实验性功能，Ultra 200S/HX，仅支持 IPF 开放的功能）";
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // ---------------- 运行库与服务发现 ----------------

    private static bool HasRuntime(string? dir)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(dir)
                && File.Exists(Path.Combine(dir, "ClientApi.dll"))
                && File.Exists(Path.Combine(dir, "XtuProvider.dll"));
        }
        catch { return false; }
    }

    private static string? FindRuntimeDir()
    {
        var direct = new List<string>();
        string? env = Environment.GetEnvironmentVariable("COVOLT_IPF_RUNTIME");
        if (!string.IsNullOrWhiteSpace(env)) direct.Add(env);
        direct.Add(Path.Combine(AppPaths.BaseDir, "resources", "ipf", "runtime"));
        direct.Add(Path.Combine(AppPaths.ProgramDataDir, "ipf", "runtime"));
        direct.Add(Path.Combine(AppPaths.LocalAppDataDir, "ipf", "runtime"));
        foreach (var d in direct)
            if (HasRuntime(d)) return Path.GetFullPath(d);

        // 旧版本可能已把 IPF 运行库放在 Co-Volt 数据目录的子目录中：直接按文件名查找，不依赖旧目录名。
        foreach (var root in new[] { AppPaths.ProgramDataDir, AppPaths.LocalAppDataDir })
        {
            string? found = FindRuntimeUnder(root, 4);
            if (found is not null) return found;
        }

        // 本机已安装的 Intel 调校程序通常自带 IPF 运行库；只读取，不复制、不改动原目录。
        foreach (var root in new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Intel"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Intel"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Intel"),
        })
        {
            string? found = FindRuntimeUnder(root, 6);
            if (found is not null) return found;
        }
        return null;
    }

    private static string? FindRuntimeUnder(string? root, int maxDepth)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return null;
        try
        {
            var queue = new Queue<(string Path, int Depth)>();
            queue.Enqueue((root, 0));
            while (queue.Count > 0)
            {
                var (dir, depth) = queue.Dequeue();
                if (HasRuntime(dir)) return Path.GetFullPath(dir);
                if (depth >= maxDepth) continue;
                IEnumerable<string> subs;
                try { subs = Directory.EnumerateDirectories(dir); }
                catch { continue; }
                foreach (var sub in subs) queue.Enqueue((sub, depth + 1));
            }
        }
        catch { }
        return null;
    }

    private static bool ServiceExists(string name)
        => Shell.Sc("query", name).Code == 0;

    private static bool ServiceRunning(string name)
    {
        var (code, output) = Shell.Sc("query", name);
        return code == 0 && output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
    }

    private static void EnsureServices()
    {
        bool svc = ServiceExists("ipfsvc");
        bool cpu = ServiceExists("ipf_cpu");
        if (!svc && !cpu)
        {
            // 本程序随包附带官方 IPF 驱动包 + 安装脚本：干净机器仅调用 pnputil 安装驱动并注册服务。
            InstallBundledDriver();
            svc = ServiceExists("ipfsvc");
            cpu = ServiceExists("ipf_cpu");
            if (!svc && !cpu)
                throw new MsrException("已运行随包 IPF 驱动安装脚本，但仍未找到 ipfsvc / ipf_cpu 服务；请查看启动日志或重启系统后重试。");
        }
        if (svc != cpu)
            throw new MsrException("检测到不完整的 Intel IPF 服务（ipfsvc / ipf_cpu）；请重新安装官方 IPF 驱动后重试。");

        if (!ServiceRunning("ipfsvc") || !ServiceRunning("ipf_cpu"))
        {
            if (!ServiceRunning("ipf_cpu")) Shell.Sc("start", "ipf_cpu");
            if (!ServiceRunning("ipfsvc")) Shell.Sc("start", "ipfsvc");
            for (int i = 0; i < 20; i++)
            {
                if (ServiceRunning("ipfsvc") && ServiceRunning("ipf_cpu")) return;
                Thread.Sleep(150);
            }
            throw new MsrException("检测到 Intel IPF 服务（ipfsvc / ipf_cpu），但未能启动到 Running；请检查厂商 IPF 安装。");
        }
    }

    private static void InstallBundledDriver()
    {
        string srcRoot = Path.Combine(AppPaths.ResourceDir, "ipf");
        string scriptSrc = Path.Combine(srcRoot, "Install-Driver.ps1");
        string driverSrc = Path.Combine(srcRoot, "driver");
        if (!File.Exists(scriptSrc) || !Directory.Exists(driverSrc)
            || !File.Exists(Path.Combine(driverSrc, "ipf_cpu.inf"))
            || !File.Exists(Path.Combine(driverSrc, "ipf_cpu.cat"))
            || !File.Exists(Path.Combine(driverSrc, "ipf_cpu.sys")))
            throw new MsrException("缺少随包 IPF 驱动文件（resources\\ipf\\Install-Driver.ps1 或 driver\\ipf_cpu.*）；请确认程序包完整。");

        string? script = null;
        string lastErr = "";
        foreach (var workRoot in new[]
        {
            Path.Combine(AppPaths.ProgramDataDir, "ipf"),
            Path.Combine(AppPaths.LocalAppDataDir, "ipf"),
        })
        {
            try
            {
                Directory.CreateDirectory(workRoot);
                File.Copy(scriptSrc, Path.Combine(workRoot, "Install-Driver.ps1"), overwrite: true);
                string dstDriver = Path.Combine(workRoot, "driver");
                Directory.CreateDirectory(dstDriver);
                foreach (var f in Directory.EnumerateFiles(driverSrc))
                    File.Copy(f, Path.Combine(dstDriver, Path.GetFileName(f)), overwrite: true);
                script = Path.Combine(workRoot, "Install-Driver.ps1");
                break;
            }
            catch (Exception ex) { lastErr = ex.Message; }
        }
        if (script is null)
            throw new MsrException($"释放随包 IPF 驱动失败：{lastErr}");

        var (code, output) = Shell.PowerShell($"-File \"{script}\"", 180000);
        if (code != 0)
            throw new MsrException($"随包 IPF 驱动安装失败（exit={code}）：{Tail(output)}");
    }

    private static string Tail(string text, int max = 600)
    {
        text = (text ?? "").Trim();
        return text.Length <= max ? text : text[^max..];
    }

    private void LoadRuntime(string runtime)
    {
        SetDllDirectoryW(runtime);
        _library = NativeLibrary.Load(Path.Combine(runtime, "ClientApi.dll"));
        _create = GetExport<IpfCreateFn>("IpfCreate");
        _destroy = GetExport<IpfDestroyFn>("IpfDestroy");
        _getValue = GetExport<IpfGetValueFn>("IpfGetValueWithCallback");
        _execute = GetExport<IpfExecuteFn>("IpfExecuteCommandWithCallback");
        _setInt = GetExport<IpfSetIntFn>("IpfSetValue_int");
        _setString = GetExport<IpfSetStringFn>("IpfSetValue_string");
        _getLastError = GetExport<IpfGetLastErrorFn>("IpfGetLastErrorMessage");
        _callback = OnResult;
    }

    private T GetExport<T>(string name) where T : Delegate
    {
        if (!NativeLibrary.TryGetExport(_library, name, out var addr))
            throw new MsrException($"IPF 运行库缺少导出函数 {name}；请确认 ClientApi.dll 版本匹配。");
        return Marshal.GetDelegateForFunctionPointer<T>(addr);
    }

    private void CreateClient()
    {
        IntPtr cfg = Marshal.StringToCoTaskMemUTF8(ProviderConfig);
        try
        {
            int rc = _create!(cfg, out _handle);
            if (rc != 0 || _handle == IntPtr.Zero)
                throw new MsrException($"IpfCreate 失败 rc={rc}：{ErrorText()}");
        }
        finally { Marshal.FreeCoTaskMem(cfg); }
    }

    // ---------------- IPF 调用封装 ----------------

    private void OnResult(IntPtr ptr)
    {
        _lastResult = ptr == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(ptr) ?? "";
    }

    private string ErrorText()
    {
        try
        {
            IntPtr ptr = _getLastError!();
            return ptr == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(ptr) ?? "";
        }
        catch { return ""; }
    }

    private static void Check(int rc, string op, string message)
    {
        if (rc != 0) throw new MsrException($"IPF {op} 失败 rc={rc}：{message}");
    }

    private string GetValueRaw(string path)
    {
        lock (_ioLock)
        {
            IntPtr p = Marshal.StringToCoTaskMemUTF8(path);
            try
            {
                _lastResult = "";
                int rc = _getValue!(_handle, p, _callback!);
                Check(rc, "GetValue", ErrorText());
                return _lastResult;
            }
            finally { Marshal.FreeCoTaskMem(p); }
        }
    }

    private string ExecuteRaw(string path, string payloadJson)
    {
        lock (_ioLock)
        {
            IntPtr p = Marshal.StringToCoTaskMemUTF8(path);
            IntPtr payload = Marshal.StringToCoTaskMemUTF8(payloadJson);
            try
            {
                _lastResult = "";
                int rc = _execute!(_handle, p, payload, _callback!);
                Check(rc, "Execute", ErrorText());
                return _lastResult;
            }
            finally
            {
                Marshal.FreeCoTaskMem(p);
                Marshal.FreeCoTaskMem(payload);
            }
        }
    }

    private void SetInt(string path, long value)
    {
        lock (_ioLock)
        {
            IntPtr p = Marshal.StringToCoTaskMemUTF8(path);
            try
            {
                int rc = _setInt!(_handle, p, value);
                Check(rc, "SetInt", ErrorText());
            }
            finally { Marshal.FreeCoTaskMem(p); }
        }
    }

    private void SetString(string path, string value)
    {
        lock (_ioLock)
        {
            IntPtr p = Marshal.StringToCoTaskMemUTF8(path);
            IntPtr v = Marshal.StringToCoTaskMemUTF8(value);
            try
            {
                int rc = _setString!(_handle, p, v);
                Check(rc, "SetString", ErrorText());
            }
            finally
            {
                Marshal.FreeCoTaskMem(p);
                Marshal.FreeCoTaskMem(v);
            }
        }
    }

    // ---------------- JSON 节点辅助 ----------------

    private JsonElement? GetNode(string path)
    {
        try
        {
            string raw = GetValueRaw(path);
            if (string.IsNullOrWhiteSpace(raw)) return null;
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("value", out var v)
                && v.ValueKind != JsonValueKind.Null)
                return v.Clone();
            return null;
        }
        catch (MsrException) { throw; }
        catch { return null; }
    }

    private static double? AsDouble(JsonElement? e)
    {
        if (e is null) return null;
        var v = e.Value;
        try
        {
            return v.ValueKind switch
            {
                JsonValueKind.Number => v.GetDouble(),
                JsonValueKind.String => double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null,
                JsonValueKind.True => 1,
                JsonValueKind.False => 0,
                _ => null,
            };
        }
        catch { return null; }
    }

    private static long? AsLong(JsonElement? e)
    {
        double? d = AsDouble(e);
        return d is null ? null : (long)Math.Round(d.Value);
    }

    private static bool AsBool(JsonElement? e)
    {
        if (e is null) return false;
        var v = e.Value;
        if (v.ValueKind == JsonValueKind.True) return true;
        if (v.ValueKind == JsonValueKind.False) return false;
        if (v.ValueKind == JsonValueKind.Number) return v.TryGetDouble(out var d) && d != 0;
        if (v.ValueKind == JsonValueKind.String)
        {
            string s = (v.GetString() ?? "").Trim().ToLowerInvariant();
            return s is "enabled" or "1" or "true";
        }
        return false;
    }

    // ---------------- IPF 业务封装 ----------------

    private (int Pu, int Tu) PowerUnit()
    {
        int pu = (int)(AsLong(GetNode("Platform.SOC.Power.PowerUnit")) ?? 4);
        int tu = (int)(AsLong(GetNode("Platform.SOC.Power.TimeUnit")) ?? 10);
        return (pu, tu);
    }

    private (byte Cc, uint Data) Mailbox(uint cmd, uint p1, uint p2, uint data)
    {
        var payload = new
        {
            MailboxAction = new
            {
                version = 1,
                cmd = (int)cmd,
                param1 = (int)p1,
                param2 = (int)p2,
                ocmb_affinity_data = new[]
                {
                    new { group = 0, affinity_mask = 0, data = (long)data },
                },
            },
        };
        string raw = ExecuteRaw(MailboxPath, JsonSerializer.Serialize(payload));
        if (string.IsNullOrWhiteSpace(raw)) return (0xFF, 0);
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("MailboxAction", out var action)
                || action.ValueKind != JsonValueKind.Object
                || !action.TryGetProperty("response", out var resp)
                || resp.ValueKind != JsonValueKind.Array
                || resp.GetArrayLength() == 0
                || resp[0].ValueKind != JsonValueKind.Object)
                return (0xFF, 0);
            var item = resp[0];
            int cc = 0xFF;
            if (item.TryGetProperty("completion_code", out var ccEl))
                cc = (int)(AsLong(ccEl) ?? 0xFF);
            uint outData = item.TryGetProperty("data", out var dataEl)
                ? unchecked((uint)(AsLong(dataEl) ?? 0))
                : 0u;
            return ((byte)cc, outData);
        }
        catch { return (0xFF, 0); }
    }

    private (byte Cc, uint Data) MailboxMapped(uint cmd, uint p1, uint p2, uint data)
    {
        if (cmd is 0x16 or 0x17)
        {
            if (!_iccVr.TryGetValue(p1, out uint vr)) return (6, 0);
            return Mailbox(cmd, vr, p2, data);
        }
        return Mailbox(cmd, p1, p2, data);
    }

    /// <summary>
    /// XTU10 TVB Settable 判据（对应 CflTurboRatioControls.PopulateHardwareAccessInfo 的 flag3）：
    /// 仅在明确读到锁定/不可写节点时返回 false；节点读不到时保守返回 true，避免误隐藏。
    /// </summary>
    public bool IsTvbWritable()
    {
        try
        {
            if (AsLong(GetNode("Platform.SOC.Overclocking.Info.OverclockingLockEnabled")) == 1) return false;
            if (AsLong(GetNode("Platform.SOC.Info.ProgrammableRatioLimit")) == 0) return false;
            if (AsLong(GetNode("Platform.SOC.Info.TurboModeDisable")) == 1) return false;
            if (AsLong(GetNode("Platform.SOC.Overclocking.Info.OverclockingBinsSupported")) == 0) return false;
            return true;
        }
        catch { return true; }
    }

    public const uint CoreParked = 0;
    public const uint CoreUnParked = 1;
    public const uint CoreParkUnknown = 0xDEADBEEFu;

    private static uint ParseCoreParkStatus(string? s) => (s ?? "").Trim().ToLowerInvariant() switch
    {
        "parked" => CoreParked,
        "unparked" => CoreUnParked,
        _ => CoreParkUnknown,
    };

    /// <summary>XTU10 CoreParkAction：按 class_type 0/1/2/3 分别读 CoreParkStatus 并按 XTU 规则合并。</summary>
    public uint[]? ReadCoreParkingStatus(IReadOnlyList<uint> hgsIndices)
    {
        if (hgsIndices.Count == 0) return Array.Empty<uint>();
        uint[]? merged = null;
        try
        {
            foreach (uint cls in new uint[] { 0, 1, 2, 3 })
            {
                var payload = new
                {
                    CoreParkAction = new
                    {
                        version = 1,
                        FeatureName = "CoreParkStatus",
                        core_count = hgsIndices.Count,
                        core_parking_info = hgsIndices.Select(h => new { hgs_index = h, class_type = cls }).ToArray(),
                    },
                };
                string raw = ExecuteRaw(MailboxPath, JsonSerializer.Serialize(payload));
                using var doc = JsonDocument.Parse(raw);
                if (!doc.RootElement.TryGetProperty("CoreParkAction", out var act)) return null;
                if (act.TryGetProperty("Success", out var ok) && ok.ValueKind == JsonValueKind.False) return null;
                if (!act.TryGetProperty("Status", out var st) || st.ValueKind != JsonValueKind.Array
                    || st.GetArrayLength() < hgsIndices.Count) return null;
                var cur = new uint[hgsIndices.Count];
                for (int i = 0; i < cur.Length; i++)
                    cur[i] = ParseCoreParkStatus(st[i].ValueKind == JsonValueKind.String ? st[i].GetString() : null);
                if (merged is null) merged = cur;
                else
                {
                    for (int i = 0; i < merged.Length; i++)
                        merged[i] = cur[i] == CoreParkUnknown ? CoreParkUnknown
                                  : (merged[i] == cur[i] ? merged[i] : CoreUnParked);
                }
            }
            return merged;
        }
        catch { return null; }
    }

    /// <summary>XTU10 CoreParkAction：停泊/解除停泊指定 hgs_index（class_type=15=ALL_CLASS）。</summary>
    public (bool Ok, string Error) SetCoreParking(IReadOnlyList<uint> hgsIndices, bool park)
    {
        if (hgsIndices.Count == 0) return (true, "");
        try
        {
            var payload = new
            {
                CoreParkAction = new
                {
                    version = 1,
                    core_count = hgsIndices.Count,
                    FeatureName = park ? "ParkCores" : "UnparkCores",
                    core_parking_info = hgsIndices.Select(h => new { hgs_index = h, class_type = 15 }).ToArray(),
                },
            };
            string raw = ExecuteRaw(MailboxPath, JsonSerializer.Serialize(payload));
            using var doc = JsonDocument.Parse(raw);
            if (!doc.RootElement.TryGetProperty("CoreParkAction", out var act))
                return (false, "CoreParkAction 响应缺失");
            bool ok = act.TryGetProperty("Success", out var s) && s.ValueKind == JsonValueKind.True;
            string err = act.TryGetProperty("ErrorMessage", out var e) ? (e.GetString() ?? "") : "";
            return ok ? (true, "") : (false, string.IsNullOrWhiteSpace(err) ? "CoreParkAction 失败" : err);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    private static int EncodeTimeWindow(double seconds, double timeUnit)
    {
        double value = Math.Max(0.0, seconds) / timeUnit;
        if (value <= 1.0) return 0;
        int y = Math.Min(0x1F, (int)Math.Floor(Math.Log(value, 2)));
        double frac = 4.0 * (value - Math.Pow(2.0, y)) / Math.Pow(2.0, y);
        int f = Math.Max(0, Math.Min(0x3, (int)frac));
        return (y & 0x1F) | ((f & 0x3) << 5);
    }

    private static double DecodeTimeWindow(int field, double timeUnit)
    {
        int f = field & 0x7F;
        int y = f & 0x1F;
        int frac = (f >> 5) & 0x3;
        return Math.Pow(2.0, y) * (1.0 + frac / 4.0) * timeUnit;
    }

    private ulong ReadPowerLimit()
    {
        var (puExp, tuExp) = PowerUnit();
        double powerUnit = Math.Pow(2.0, -puExp);
        double timeUnit = Math.Pow(2.0, -tuExp);
        double pl1Mw = AsDouble(GetNode("Platform.SOC.Power.PL1.Limit")) ?? 0;
        double pl2Mw = AsDouble(GetNode("Platform.SOC.Power.PL2.Limit")) ?? 0;
        double tau1Ms = AsDouble(GetNode("Platform.SOC.Power.PL1.TimeWindow")) ?? 0;
        double tau2Ms = AsDouble(GetNode("Platform.SOC.Power.PL2.TimeWindow")) ?? 0;
        long lockVal = AsLong(GetNode("Platform.SOC.Power.PowerLimitLock")) ?? 0;
        bool en1 = AsBool(GetNode("Platform.SOC.Power.PL1.Enable"));
        bool en2 = AsBool(GetNode("Platform.SOC.Power.PL2.Enable"));
        int v1 = Math.Max(0, Math.Min(0x7FFF, (int)Math.Round(pl1Mw / 1000.0 / powerUnit)));
        int v2 = Math.Max(0, Math.Min(0x7FFF, (int)Math.Round(pl2Mw / 1000.0 / powerUnit)));
        int t1 = EncodeTimeWindow(tau1Ms / 1000.0, timeUnit);
        int t2 = EncodeTimeWindow(tau2Ms / 1000.0, timeUnit);
        ulong raw = (uint)v1 | ((en1 ? 1UL : 0UL) << 15) | ((ulong)t1 << 17);
        raw |= ((ulong)v2 << 32) | ((en2 ? 1UL : 0UL) << 47) | ((ulong)t2 << 49);
        raw |= lockVal != 0 ? (1UL << 63) : 0;
        return raw;
    }

    private bool WritePowerLimit(ulong value)
    {
        try
        {
            var (puExp, tuExp) = PowerUnit();
            double powerUnit = Math.Pow(2.0, -puExp);
            double timeUnit = Math.Pow(2.0, -tuExp);
            int v1 = (int)(value & 0x7FFF);
            int v2 = (int)((value >> 32) & 0x7FFF);
            SetInt("Platform.SOC.Power.PL1.Limit", (long)Math.Round(v1 * powerUnit * 1000));
            SetInt("Platform.SOC.Power.PL2.Limit", (long)Math.Round(v2 * powerUnit * 1000));
            SetString("Platform.SOC.Power.PL1.Enable", ((value >> 15) & 1) != 0 ? "Enabled" : "Disabled");
            SetString("Platform.SOC.Power.PL2.Enable", ((value >> 47) & 1) != 0 ? "Enabled" : "Disabled");
            SetInt("Platform.SOC.Power.PL1.TimeWindow",
                (long)Math.Round(DecodeTimeWindow((int)((value >> 17) & 0x7F), timeUnit) * 1000));
            SetInt("Platform.SOC.Power.PL2.TimeWindow",
                (long)Math.Round(DecodeTimeWindow((int)((value >> 49) & 0x7F), timeUnit) * 1000));
            return true;
        }
        catch { return false; }
    }

    // ---------------- IPF Platform.SOC 节点读写（倍频 / Uncore 通道用） ----------------

    /// <summary>读取 Platform.SOC.Overclocking.Performance.* 数值节点（实验性功能）。</summary>
    public bool TryReadPerformanceNumber(string property, out double value)
    {
        value = 0;
        try
        {
            var node = GetNode("Platform.SOC.Overclocking.Performance." + property);
            var d = AsDouble(node);
            if (d is null) return false;
            value = d.Value;
            return true;
        }
        catch { return false; }
    }

    /// <summary>写入 Platform.SOC.Overclocking.Performance.* 整数节点（实验性功能）。</summary>
    public bool TryWritePerformanceInt(string property, long value)
    {
        try
        {
            SetInt("Platform.SOC.Overclocking.Performance." + property, value);
            return true;
        }
        catch { return false; }
    }

    // ---------------- MsrBackendBase ----------------

    public override ulong? Read(uint msr)
    {
        try
        {
            if (msr == MsrRegisters.FIVR) return _result;
            if (msr == MsrRegisters.RAPL_UNIT)
            {
                var (pu, tu) = PowerUnit();
                return (ulong)(((tu & 0xF) << 16) | (pu & 0xF));
            }
            if (msr == MsrRegisters.PKG_POWER_LIMIT) return ReadPowerLimit();
            return null;
        }
        catch { return null; }
    }

    public override bool Write(uint msr, ulong value)
    {
        if (msr == MsrRegisters.FIVR)
        {
            try
            {
                uint ifce = (uint)(value >> 32);
                uint cmd = ifce & 0xFF;
                uint p1 = (ifce >> 8) & 0xFF;
                uint p2 = (ifce >> 16) & 0xFF;
                uint data = (uint)(value & 0xFFFFFFFF);
                var (cc, outData) = MailboxMapped(cmd, p1, p2, data);
                _result = ((ulong)(cc & 0xFF) << 32) | outData;
                return true;
            }
            catch { return false; }
        }
        if (msr == MsrRegisters.PKG_POWER_LIMIT) return WritePowerLimit(value);
        return false;
    }

    public override (bool Ok, uint OutData, byte Status) MailboxCommand(uint cmd, uint p1, uint p2, uint data)
    {
        try
        {
            var (cc, outData) = MailboxMapped(cmd, p1, p2, data);
            return (true, outData, cc);
        }
        catch { return (false, 0, 0xFF); }
    }

    // IPF MailboxAction 在当前实现中只支持整包 affinity_mask=0 的命令，不提供逐核直写。
    public override (bool Ok, uint OutData, byte Status) MailboxCommandOnCore(uint cmd, ulong g0, ulong g1,
        uint p1, uint p2, uint data) => (false, 0, 0xFF);

    public override void Dispose()
    {
        try
        {
            if (_handle != IntPtr.Zero && _destroy is not null) _destroy(_handle);
        }
        catch { }
        _handle = IntPtr.Zero;
        try
        {
            if (_library != IntPtr.Zero) NativeLibrary.Free(_library);
        }
        catch { }
        _library = IntPtr.Zero;
        _create = null; _destroy = null; _getValue = null; _execute = null;
        _setInt = null; _setString = null; _getLastError = null; _callback = null;
    }
}