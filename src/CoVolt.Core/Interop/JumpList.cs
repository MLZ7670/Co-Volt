using System.Runtime.InteropServices;

namespace CoVolt.Core.Interop;

/// <summary>
/// 任务栏右键菜单（Jump List）任务项（Python 版 jumplist.py 的 C# 移植）。
/// 直接通过 Shell COM 接口 ICustomDestinationList / IObjectCollection / IShellLinkW 写入，不依赖额外 NuGet 包。
/// </summary>
public static class JumpList
{
    private const uint CLSCTX_INPROC_SERVER = 1;
    private const int COINIT_APARTMENTTHREADED = 0x2;

    private static readonly Guid CLSID_DestinationList = new("77f10cf0-3db5-4966-b520-b7c54fd35ed6");
    private static readonly Guid IID_ICustomDestinationList = new("6332debf-87b5-4670-90c0-5e57b408a49e");
    private static readonly Guid CLSID_ShellLink = new("00021401-0000-0000-c000-000000000046");
    private static readonly Guid IID_IShellLinkW = new("000214f9-0000-0000-c000-000000000046");
    private static readonly Guid CLSID_ObjectCollection = new("2d3468c1-36a7-43b6-ac24-d3f02fd9607a");
    private static readonly Guid IID_IObjectCollection = new("5632b1a4-e38a-400a-928a-d4cd63230295");
    private static readonly Guid IID_IObjectArray = new("92ca9dcd-5622-4bba-a805-5e9f541bd8c9");
    private static readonly Guid IID_IPropertyStore = new("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99");
    private static readonly Guid PKEY_TitleFmtid = new("f29f85e0-4ff9-1068-ab91-08002b27b3d9");

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);
    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();
    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort vt, r1, r2, r3;
        public IntPtr pwszVal;
    }

    // ---- vtable 调用委托（stdcall，返回 HRESULT） ----
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FnRelease(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FnSetAppId(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string appId);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FnBeginList(IntPtr self, out uint minSlots, ref Guid iid, out IntPtr removed);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FnAddUserTasks(IntPtr self, IntPtr collection);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FnCommit(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FnAbort(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FnAddObject(IntPtr self, IntPtr obj);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FnSetStr(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FnSetIcon(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string path, int index);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FnSetValue(IntPtr self, ref PropertyKey key, ref PropVariant value);

    private static T Vt<T>(IntPtr ptr, int index) where T : Delegate
    {
        IntPtr vtable = Marshal.ReadIntPtr(ptr);
        IntPtr fn = Marshal.ReadIntPtr(vtable, index * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<T>(fn);
    }

    private static void Release(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        try { Vt<FnRelease>(ptr, 2)(ptr); } catch { }
    }

    private static IntPtr Create(Guid clsid, Guid iid)
    {
        int hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out IntPtr ptr);
        return hr == 0 && ptr != IntPtr.Zero ? ptr : IntPtr.Zero;
    }

    private static void SetTitle(IntPtr link, string title)
    {
        Guid iid = IID_IPropertyStore;
        IntPtr store = IntPtr.Zero;
        try
        {
            if (Marshal.QueryInterface(link, in iid, out store) != 0 || store == IntPtr.Zero) return;
            var key = new PropertyKey { fmtid = PKEY_TitleFmtid, pid = 2 };
            IntPtr str = Marshal.StringToHGlobalUni(title);
            try
            {
                var v = new PropVariant { vt = 31, pwszVal = str }; // VT_LPWSTR
                Vt<FnSetValue>(store, 6)(store, ref key, ref v);
                Vt<FnCommit>(store, 7)(store);
            }
            finally { Marshal.FreeHGlobal(str); }
        }
        catch { }
        finally { Release(store); }
    }

    /// <summary>把任务写入任务栏右键菜单；tasks = [(显示名称, 命令行参数)]，失败返回 false。</summary>
    public static bool SetTasks(string appId, params (string Title, string Args)[] tasks)
    {
        string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Co-Volt.exe");
        string workDir = AppContext.BaseDirectory;
        int initHr = CoInitializeEx(IntPtr.Zero, COINIT_APARTMENTTHREADED);
        IntPtr listPtr = IntPtr.Zero, collPtr = IntPtr.Zero;
        try
        {
            listPtr = Create(CLSID_DestinationList, IID_ICustomDestinationList);
            if (listPtr == IntPtr.Zero) return false;
            Vt<FnSetAppId>(listPtr, 3)(listPtr, appId); // SetAppID

            Guid iidArray = IID_IObjectArray;
            int hr = Vt<FnBeginList>(listPtr, 4)(listPtr, out _, ref iidArray, out IntPtr removed);
            if (removed != IntPtr.Zero) Release(removed);
            if (hr < 0) return false;

            collPtr = Create(CLSID_ObjectCollection, IID_IObjectCollection);
            if (collPtr == IntPtr.Zero) { Vt<FnAbort>(listPtr, 11)(listPtr); return false; }

            foreach (var (title, args) in tasks)
            {
                IntPtr link = Create(CLSID_ShellLink, IID_IShellLinkW);
                if (link == IntPtr.Zero) continue;
                try
                {
                    Vt<FnSetStr>(link, 20)(link, exe);       // SetPath
                    Vt<FnSetStr>(link, 9)(link, workDir);    // SetWorkingDirectory
                    Vt<FnSetStr>(link, 11)(link, args);      // SetArguments
                    Vt<FnSetStr>(link, 7)(link, title);      // SetDescription
                    Vt<FnSetIcon>(link, 17)(link, exe, 0);   // SetIconLocation
                    SetTitle(link, title);
                    Vt<FnAddObject>(collPtr, 5)(collPtr, link);
                }
                finally { Release(link); }
            }

            if (Vt<FnAddUserTasks>(listPtr, 7)(listPtr, collPtr) < 0)
            {
                Vt<FnAbort>(listPtr, 11)(listPtr);
                return false;
            }
            bool ok = Vt<FnCommit>(listPtr, 8)(listPtr) >= 0; // CommitList
            if (!ok) Vt<FnAbort>(listPtr, 11)(listPtr);
            return ok;
        }
        catch
        {
            try { if (listPtr != IntPtr.Zero) Vt<FnAbort>(listPtr, 11)(listPtr); } catch { }
            return false;
        }
        finally
        {
            Release(collPtr);
            Release(listPtr);
            if (initHr is 0 or 1) CoUninitialize();
        }
    }

    /// <summary>Co-Volt 默认跳转列表任务（与 Python 版 main.py 的 JUMP_TASKS 相同）。</summary>
    public static bool SetDefaultTasks() =>
        SetTasks(SingleInstance.AppId, ("应用全部并卸载驱动", "--apply-unload"));
}