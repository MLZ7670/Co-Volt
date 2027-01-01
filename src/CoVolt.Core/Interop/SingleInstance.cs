using System.IO.Pipes;
using System.Text;

namespace CoVolt.Core.Interop;

/// <summary>单实例校验：互斥量原子判定 + 命名管道转发指令（Python 版 QLocalServer 等价实现）。</summary>
public sealed class SingleInstance : IDisposable
{
    public static string AppId { get; private set; } = "CoVolt.MSR.Panel";
    public static string PipeName { get; private set; } = "CoVolt.MSR.Panel.Instance";
    public static string MutexName { get; private set; } = @"Local\CoVolt.MSR.Panel.Instance";
    public static readonly string[] Commands = { "show", "apply-unload", "ping" };

    private Mutex? _mutex;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;

    public event Action<string>? CommandReceived;

    public bool Acquire()
    {
        try
        {
            _mutex = new Mutex(initiallyOwned: false, MutexName, out bool createdNew);
            if (!createdNew)
            {
                _mutex.Dispose();
                _mutex = null;
                return false;
            }
            return true;
        }
        catch { return true; }
    }

    public void Release()
    {
        try { _mutex?.Dispose(); } catch { }
        _mutex = null;
    }

    public bool Send(string command, int timeoutMs = 500)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.Asynchronous);
            client.Connect(timeoutMs);
            byte[] payload = Encoding.UTF8.GetBytes(command);
            client.Write(payload, 0, payload.Length);
            client.Flush();
            return true;
        }
        catch { return false; }
    }

    public bool Listen()
    {
        try
        {
            _cts = new CancellationTokenSource();
            _listenTask = Task.Run(() => ListenLoop(_cts.Token));
            return true;
        }
        catch { return false; }
    }

    private async Task ListenLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 4,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                using var reader = new StreamReader(server, Encoding.UTF8);
                string data = (await reader.ReadToEndAsync(ct).ConfigureAwait(false)).Trim();
                if (Commands.Contains(data)) CommandReceived?.Invoke(data);
            }
            catch (OperationCanceledException) { break; }
            catch { Thread.Sleep(100); }
        }
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        Release();
    }
}

/// <summary>启动日志：logs\Co-Volt-startup.log，每次启动清空并写入本次启动的后台运行记录。</summary>
public static class AppLog
{
    private static readonly object Gate = new();
    private static string _path = "";

    /// <summary>reset=false 时只追加日志、不截断，供单实例转发进程使用，避免覆盖正在运行主进程的启动日志。</summary>
    public static void Init(string baseDir, bool reset = true)
    {
        string logsDir = CoVolt.Core.AppPaths.LogsDir;
        // 旧版根目录若有启动日志，迁移到 logs\ 后由本次启动重新初始化
        if (reset)
        {
            try
            {
                string legacy = Path.Combine(baseDir, "Co-Volt-startup.log");
                if (File.Exists(legacy)) File.Delete(legacy);
            }
            catch { }
        }
        _path = Path.Combine(logsDir, "Co-Volt-startup.log");
        if (!reset) return;
        try
        {
            File.WriteAllText(_path,
                $"===== Co-Volt 本次启动 {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} =====\n",
                Encoding.UTF8);
        }
        catch { }
    }

    public static void Write(string text)
    {
        if (_path.Length == 0) return;
        lock (Gate)
        {
            try { File.AppendAllText(_path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {text}\n", Encoding.UTF8); }
            catch { }
        }
    }

    /// <summary>只追加、不随每次启动清空的启动历史（logs\Co-Volt-launch.log），用于诊断开机自启进程是否真的起来了。</summary>
    public static void History(string text)
    {
        try
        {
            string logsDir = CoVolt.Core.AppPaths.LogsDir;
            Directory.CreateDirectory(logsDir);
            File.AppendAllText(Path.Combine(logsDir, "Co-Volt-launch.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {text}\n", Encoding.UTF8);
        }
        catch { }
    }
}