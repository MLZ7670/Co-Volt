namespace CoVolt.Core;

/// <summary>MSR 后端异常。</summary>
public class MsrException : Exception
{
    public MsrException(string message) : base(message) { }
    public MsrException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>数据通道类型，用于按通道选择各自的指令路径。</summary>
public enum ChannelKind
{
    WinRing0,
    PawnIO,
    Iocbios2,
    Ipf,
}

/// <summary>MSR / OC Mailbox 后端统一抽象。所有实现必须线程安全（调用方自行串行化）。</summary>
public abstract class MsrBackendBase : IDisposable
{
    public abstract string Name { get; }

    /// <summary>当前数据通道类型；各页面按它选择对应的 MSR / OC Mailbox / IPF 命令。</summary>
    public virtual ChannelKind Kind => ChannelKind.WinRing0;

    /// <summary>后端初始化附带的说明（服务状态、回退提示等）。</summary>
    public virtual string Note { get; protected set; } = "";

    /// <summary>是否走 OC Mailbox 通道（iocbios2 / IPF）。</summary>
    public virtual bool IsOcmb => false;

    /// <summary>读 MSR；失败返回 null。</summary>
    public abstract ulong? Read(uint msr);

    /// <summary>写 MSR；返回是否成功。</summary>
    public abstract bool Write(uint msr, ulong value);

    /// <summary>带核心掩码的逐核写（仅 OC Mailbox 通道支持）。</summary>
    public virtual bool WriteMultiMsr(uint msr, ulong g0, ulong g1, ulong andMask, ulong orMask) => false;

    /// <summary>OC Mailbox 整条命令（互斥 + 等 ready + 写 + 等完成 + 读响应）。</summary>
    public virtual (bool Ok, uint OutData, byte Status) MailboxCommand(uint cmd, uint p1, uint p2, uint data)
        => (false, 0, 0xFF);

    /// <summary>指定核心集上执行 OC Mailbox 命令（逐核写必须走这条时序）。</summary>
    public virtual (bool Ok, uint OutData, byte Status) MailboxCommandOnCore(uint cmd, ulong g0, ulong g1,
        uint p1, uint p2, uint data) => (false, 0, 0xFF);

    public virtual byte? MemoryMask() => null;

    public virtual (byte[]? Spd, byte[]? Valid)? ReadSpd(int slot) => null;

    public virtual bool WriteXmp(int slot, int profile, byte[] data) => false;

    public virtual void Dispose() { }

    /// <summary>把当前线程临时绑定到指定逻辑核，返回旧掩码（用于恢复）。</summary>
    public static UIntPtr PinCpu(int cpu)
    {
        if (cpu < 0 || cpu >= 64) return UIntPtr.Zero;
        return Interop.NativeMethods.SetThreadAffinityMask(Interop.NativeMethods.GetCurrentThread(), (UIntPtr)(1UL << cpu));
    }

    public static void RestoreAffinity(UIntPtr old)
    {
        if (old != UIntPtr.Zero)
            Interop.NativeMethods.SetThreadAffinityMask(Interop.NativeMethods.GetCurrentThread(), old);
    }
}

/// <summary>应用目录 / 资源定位。</summary>
public static class AppPaths
{
    public static string BaseDir { get; set; } = AppContext.BaseDirectory;

    /// <summary>配置目录：config\（Co-Volt.ini 与 profiles\ 均在此）。</summary>
    public static string ConfigDir
    {
        get
        {
            string p = Path.Combine(BaseDir, "config");
            try { Directory.CreateDirectory(p); } catch { }
            return p;
        }
    }

    /// <summary>日志目录：logs\（Co-Volt-startup.log 与 Co-Volt-log-YYYYMMDD.csv 均在此）。</summary>
    public static string LogsDir
    {
        get
        {
            string p = Path.Combine(BaseDir, "logs");
            try { Directory.CreateDirectory(p); } catch { }
            return p;
        }
    }

    public static string ResourceDir => Path.Combine(BaseDir, "resources");

    public static string Resource(string name)
    {
        var candidates = new[]
        {
            Path.Combine(ResourceDir, name),
            Path.Combine(BaseDir, "res", name),
        };
        foreach (var p in candidates)
            if (File.Exists(p)) return p;
        throw new MsrException($"缺少资源文件：{name}");
    }

    public static string ProgramDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Co-Volt");

    public static string LocalAppDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Co-Volt");
}