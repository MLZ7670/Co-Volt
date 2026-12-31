using CoVolt.Core.Interop;

namespace CoVolt.Core.Msr;

/// <summary>
/// 与 Intel XTU 服务共用的 OC Mailbox 全局互斥锁。
/// XTU7 OcMailboxService.SubmitMailboxCommand 在每次读写 MSR 0x150 期间持有
/// Global\Access_Intel_OC_Mailbox；WinRing0 / PawnIO 直写 0x150 也必须持同名锁，
/// 否则与 XTU 并发时会出现逐核写入丢失、回读中间态，导致各核偏移不一致（XTU 显示 Multiple）。
/// </summary>
public static class OcMailboxMutex
{
    private const string Name = @"Global\Access_Intel_OC_Mailbox";
    private static readonly IntPtr Handle = NativeMethods.CreateMutexW(IntPtr.Zero, false, Name);

    /// <summary>获取全局锁；返回 true 表示已持有，调用方必须在 finally 中调用 <see cref="Release"/>。</summary>
    public static bool Acquire(int timeoutMs = 5000)
    {
        if (Handle == IntPtr.Zero || Handle == NativeMethods.INVALID_HANDLE_VALUE) return false;
        uint wait = NativeMethods.WaitForSingleObject(Handle, (uint)timeoutMs);
        return wait == 0 || wait == 0x80; // WAIT_OBJECT_0 / WAIT_ABANDONED
    }

    public static void Release()
    {
        if (Handle != IntPtr.Zero && Handle != NativeMethods.INVALID_HANDLE_VALUE)
            NativeMethods.ReleaseMutex(Handle);
    }
}
