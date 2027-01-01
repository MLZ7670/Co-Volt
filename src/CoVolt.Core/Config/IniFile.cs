using System.Text;

namespace CoVolt.Core.Config;

/// <summary>INI 配置（与 Python 版 ConfigParser 读写格式兼容，节名大小写不敏感）。</summary>
public sealed class IniFile
{
    private readonly Dictionary<string, Dictionary<string, string>> _sections = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _sectionOrder = new();
    public string Path { get; }

    public IniFile(string? path = null)
    {
        Path = path ?? "";
        if (Path.Length > 0 && File.Exists(Path))
        {
            try { Load(File.ReadAllText(Path, Encoding.UTF8)); } catch { }
        }
    }

    private void Load(string text)
    {
        string? current = null;
        foreach (var rawLine in text.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith(';')) continue;
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                current = trimmed[1..^1].Trim();
                if (!_sections.ContainsKey(current)) { _sections[current] = new(StringComparer.OrdinalIgnoreCase); _sectionOrder.Add(current); }
                continue;
            }
            if (current is null) continue;
            int idx = line.IndexOf('=');
            if (idx <= 0) continue;
            string key = line[..idx].Trim();
            string value = line[(idx + 1)..].Trim();
            _sections[current][key] = value;
        }
    }

    public bool HasSection(string section) => _sections.ContainsKey(section);

    public void RemoveSection(string section)
    {
        if (_sections.Remove(section)) _sectionOrder.Remove(section);
    }

    public IEnumerable<string> EnumerateSections() => _sectionOrder.ToList();

    public IEnumerable<string> EnumerateKeys(string section) =>
        _sections.TryGetValue(section, out var sec) ? sec.Keys.ToList() : Enumerable.Empty<string>();

    public string Get(string section, string key, string defaultValue = "")
    {
        if (_sections.TryGetValue(section, out var sec) && sec.TryGetValue(key, out var v)) return v;
        return defaultValue;
    }

    public int GetInt(string section, string key, int defaultValue = 0) =>
        int.TryParse(Get(section, key, defaultValue.ToString()), out int v) ? v : defaultValue;

    public double GetDouble(string section, string key, double defaultValue = 0.0) =>
        double.TryParse(Get(section, key, defaultValue.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : defaultValue;

    public bool GetBool(string section, string key, bool defaultValue = false)
    {
        string value = Get(section, key, defaultValue ? "1" : "0").Trim().ToLowerInvariant();
        if (value is "1" or "true" or "yes" or "on") return true;
        if (value is "0" or "false" or "no" or "off") return false;
        return defaultValue;
    }

    public void Set(string section, string key, string value, bool defer = false)
    {
        if (!_sections.ContainsKey(section))
        {
            _sections[section] = new(StringComparer.OrdinalIgnoreCase);
            _sectionOrder.Add(section);
        }
        _sections[section][key] = value;
        if (!defer) Save();
    }

    public void Set(string section, string key, bool value, bool defer = false) => Set(section, key, value ? "1" : "0", defer);

    public void Set(string section, string key, int value, bool defer = false) => Set(section, key, value.ToString(), defer);

    public void Set(string section, string key, double value, bool defer = false) =>
        Set(section, key, value.ToString("G6", System.Globalization.CultureInfo.InvariantCulture), defer);

    /// <summary>兼容撤除按通道分节前的历史配置：将 [通道.节] 合并回无前缀全局节，使一份配置跨通道生效。</summary>
    public void MigrateScopedToBase()
    {
        var tuningSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "PL", "PL4", "UV", "HWP", "ICC", "RATIO", "VF", "SW", "TEMP", "MULT" };
        bool changed = false;
        foreach (var section in EnumerateSections().ToList())
        {
            int dot = section.IndexOf('.');
            if (dot <= 0) continue;
            string baseName = section[(dot + 1)..];
            if (!tuningSections.Contains(baseName)) continue;
            foreach (var key in EnumerateKeys(section))
            {
                if (Get(baseName, key, "__covolt_missing__") == "__covolt_missing__")
                    Set(baseName, key, Get(section, key), defer: true);
            }
            RemoveSection(section);
            changed = true;
        }
        if (changed) Save();
    }

    public void Save()
    {
        if (Path.Length == 0) return;
        SaveTo(Path);
    }

    /// <summary>序列化当前所有节与键值（与 Save 写入磁盘的文本一致），供“应用但不保存”时快照内存配置。</summary>
    public string SnapshotText()
    {
        var sb = new StringBuilder();
        foreach (var section in _sectionOrder)
        {
            if (!_sections.TryGetValue(section, out var sec)) continue;
            sb.Append('[').Append(section).Append("]\r\n");
            foreach (var kv in sec) sb.Append(kv.Key).Append(" = ").Append(kv.Value).Append("\r\n");
            sb.Append("\r\n");
        }
        return sb.ToString();
    }

    /// <summary>用快照文本整体还原内存中的节/键/值（不写盘、不触发 ConfigReloaded）。</summary>
    public void RestoreSnapshotText(string snapshot)
    {
        _sections.Clear();
        _sectionOrder.Clear();
        Load(snapshot);
    }

    private void SaveTo(string path)
    {
        string text = SnapshotText();
        try
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) { try { CoVolt.Core.Interop.AppLog.Write("config save failed: " + path + ": " + ex.Message); } catch { } }
    }
}

/// <summary>应用配置 / 配置文件（profiles） / 开机自启（计划任务）。</summary>
public static class AppConfig
{
    public const string AppName = "Co-Volt";
    public const string TaskName = "Co-Volt Autostart";
    public const string ConfigName = "Co-Volt.ini";

    public static string DefaultConfigPath()
    {
        string p = Path.Combine(AppPaths.ConfigDir, ConfigName);
        try
        {
            // 从旧版 exe 同级目录自动迁移 Co-Volt.ini，避免升级后配置丢失
            string legacy = Path.Combine(AppPaths.BaseDir, ConfigName);
            if (!File.Exists(p) && File.Exists(legacy))
            {
                try { File.Move(legacy, p); } catch { }
            }
            using (File.Open(p, FileMode.OpenOrCreate, FileAccess.ReadWrite)) { }
            return p;
        }
        catch
        {
            string baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName, "config");
            Directory.CreateDirectory(baseDir);
            return Path.Combine(baseDir, ConfigName);
        }
    }

    public static string ProfilesDir()
    {
        string path = Path.Combine(AppPaths.ConfigDir, "profiles");
        try
        {
            // 从旧版 exe 同级目录自动迁移 profiles\
            string legacy = Path.Combine(AppPaths.BaseDir, "profiles");
            if (!Directory.Exists(path) && Directory.Exists(legacy))
            {
                try { Directory.Move(legacy, path); } catch { }
            }
            Directory.CreateDirectory(path);
        }
        catch { }
        return path;
    }

    public static string ProfilePath(string name) => Path.Combine(ProfilesDir(), name + ".ini");

    public static List<string> ListProfiles()
    {
        try
        {
            return Directory.EnumerateFiles(ProfilesDir(), "*.ini")
                .Select(f => Path.GetFileNameWithoutExtension(f))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch { return new List<string>(); }
    }

    // ---------------- 开机自启（计划任务，最高权限） ----------------

    public static (bool Ok, string Message) SetAutostart(bool enabled, string exePath, string args = "--minimized")
    {
        RemoveRunValue(AppName);
        if (enabled)
        {
            string cmd = exePath.Trim();
            if (!cmd.StartsWith('"')) cmd = $"\"{cmd}\"";
            var (code, output) = Shell.Schtasks("/Create", "/TN", TaskName, "/TR", $"{cmd} {args}".Trim(),
                "/SC", "ONLOGON", "/RL", "HIGHEST", "/F");
            if (code != 0) return (false, output.Length > 0 ? output : $"schtasks 返回 {code}");
            RelaxTaskLimits();
            if (!IsAutostartEnabled()) return (false, "计划任务已创建但查询不到，请检查任务计划程序");
            return (true, "");
        }
        var (delCode, delOutput) = Shell.Schtasks("/Delete", "/TN", TaskName, "/F");
        // 任务本来就不存在（本来就没启用自启）视为已关闭；删除失败且任务仍在才算失败
        // （例如权限不足或被任务计划程序占用），此时把 schtasks 的原始输出抛给界面提示。
        if (delCode != 0 && IsAutostartEnabled())
            return (false, delOutput.Length > 0 ? delOutput : $"schtasks 返回 {delCode}");
        return (true, "");
    }

    public static bool IsAutostartEnabled() => Shell.Schtasks("/Query", "/TN", TaskName).Code == 0;

    private static void RelaxTaskLimits()
    {
        string ps = $"$t = Get-ScheduledTask -TaskName '{TaskName}' -ErrorAction Stop; " +
                    "$t.Settings.DisallowStartIfOnBatteries = $false; " +
                    "$t.Settings.StopIfGoingOnBatteries = $false; " +
                    "$t.Settings.StartWhenAvailable = $true; " +
                    "$t.Settings.ExecutionTimeLimit = 'PT0S'; " +
                    "$t.Settings.Priority = 4; " +
                    $"Set-ScheduledTask -TaskName '{TaskName}' -Settings $t.Settings | Out-Null";
        Shell.PowerShell("-Command \"" + ps.Replace("\"", "\\\"") + "\"", 30000);
    }

    /// <summary>
    /// 把已有自启任务的优先级从 schtasks 默认的 7（BELOW_NORMAL：低 CPU/低 IO/低内存优先级）
    /// 修正为 4（NORMAL）。task 优先级 7 会让自启进程整场运行都处于降级优先级，表现为界面持续发肉。
    /// 静默执行；任务不存在时自然失败。
    /// </summary>
    public static void FixAutostartTaskPriority()
    {
        try
        {
            string ps = $"try {{ $t = Get-ScheduledTask -TaskName '{TaskName}' -ErrorAction Stop; " +
                        "if ($t.Settings.Priority -ne 4) { $t.Settings.Priority = 4; Set-ScheduledTask -TaskName '" + TaskName + "' -Settings $t.Settings | Out-Null } } catch { }";
            Shell.PowerShell("-Command \"" + ps.Replace("\"", "\\\"") + "\"", 30000);
        }
        catch { }
    }

    private static void RemoveRunValue(string name)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            key?.DeleteValue(name, throwOnMissingValue: false);
        }
        catch { }
    }
}