using System.Text.Json;
using Microsoft.Win32;

namespace CoVolt.Core.Hardware;

/// <summary>整机信息采集：PowerShell CIM + 注册表 SMBIOS + OEMInformation。</summary>
public static class MachineInfo
{
    private const string PsScript = """
        param([string]$OutPath = '')
        $ErrorActionPreference = 'SilentlyContinue'
        $cs  = Get-CimInstance Win32_ComputerSystem
        $cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
        $bb  = Get-CimInstance Win32_BaseBoard | Select-Object -First 1
        $bios= Get-CimInstance Win32_BIOS
        $os  = Get-CimInstance Win32_OperatingSystem
        $gpuBad = 'Virtual|GameViewer|MuMu|Todesk|ToDesk|AnyDesk|TeamViewer|Parsec|Sunshine|Citrix|VMware|VirtualBox|Hyper-V|QXL|VirtIO|Remote Display|Basic Display|Indirect Display|Mirror|Dummy|RDP|WDDM|vGPU|虚拟|远程|镜像'
        $gpuLines = @(Get-CimInstance Win32_VideoController | Where-Object {
            "$($_.Name)" -notmatch $gpuBad -and "$($_.PNPDeviceID)" -match '^PCI\\'
        } | ForEach-Object { "$($_.Name)".Trim() } | Where-Object { $_ } | Sort-Object -Unique)
        if ($gpuLines.Count -eq 0) {
            $gpuLines = @(Get-CimInstance Win32_VideoController | Where-Object {
                "$($_.Name)" -notmatch $gpuBad
            } | ForEach-Object { "$($_.Name)".Trim() } | Where-Object { $_ } | Sort-Object -Unique)
        }
        $gpu = $gpuLines -join ' + '
        $netBad = 'Bluetooth|Virtual|VMware|VirtualBox|Hyper-V|vEthernet|TAP|TUN|Loopback|WSL|VPN|Wi-Fi Direct|WAN Miniport|Kernel Debug|Pseudo|Npcap|Tailscale|ZeroTier|WireGuard|OpenVPN|WWAN|Mobile Broadband|Cellular'
        $netAdapters = @(Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object {
            $_.InterfaceDescription -notmatch $netBad -and $_.Name -notmatch $netBad
        })
        if ($netAdapters.Count -gt 0) {
            $netLines = @($netAdapters | ForEach-Object { "$($_.InterfaceDescription)".Trim() } | Where-Object { $_ } | Sort-Object -Unique)
        } else {
            $netLines = @(Get-CimInstance Win32_NetworkAdapter -Filter "PhysicalAdapter=True" | Where-Object {
                $_.PNPDeviceID -notmatch '^(ROOT|SWD)\\' -and $_.Name -notmatch $netBad
            } | ForEach-Object { "$($_.Name)".Trim() } | Where-Object { $_ } | Sort-Object -Unique)
        }
        $net = $netLines -join ' / '
        $netList = $netLines -join "`n"
        $mem = Get-CimInstance Win32_PhysicalMemory
        $memLines = @($mem | ForEach-Object {
            $parts = @()
            $man = "$($_.Manufacturer)".Trim()
            if ($man) { $parts += $man }
            $cap = [math]::Round($_.Capacity/1GB)
            if ($cap -gt 0) { $parts += "$cap GB" }
            if ($_.Speed) { $parts += "$($_.Speed) MHz" }
            $pn = "$($_.PartNumber)".Trim()
            if ($pn) { $parts += $pn }
            ($parts -join ' · ')
        })
        $memText = ($memLines -join '; ')
        $memList = ($memLines -join "`n")
        $memTotal = [math]::Round((($mem | Measure-Object -Property Capacity -Sum).Sum)/1GB)
        $memSpeed = ($mem | Select-Object -First 1).Speed
        $memType = ($mem | Select-Object -First 1).SMBIOSMemoryType
        $obj = [pscustomobject]@{
          computer = $env:COMPUTERNAME
          manufacturer = $cs.Manufacturer
          model = $cs.Model
          cpu = $cpu.Name
          cores = $cpu.NumberOfCores
          threads = $cpu.NumberOfLogicalProcessors
          gpu = $gpu
          net = $net
          net_list = $netList
          mem_text = $memText
          mem_list = $memList
          mem_total = $memTotal
          mem_speed = $memSpeed
          mem_type = $memType
          board = "$($bb.Manufacturer) $($bb.Product)".Trim()
          board_product = $bb.Product
          bios = $bios.SMBIOSBIOSVersion
          bios_date = $bios.ReleaseDate
          os = "$($os.Caption) $($os.Version) Build $($os.BuildNumber)"
        }
        $json = $obj | ConvertTo-Json -Compress
        if ($OutPath) {
            # Windows PowerShell 5.1 重定向 stdout 使用 OEM/GBK 编码，中文会被按 UTF-8 解码成乱码；
            # 直接由脚本写 UTF-8（无 BOM）文件，C# 端读文件即可保证中文系统信息正确。
            [System.IO.File]::WriteAllText($OutPath, $json, (New-Object System.Text.UTF8Encoding($false)))
        } else {
            [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
            [Console]::Out.Write($json)
        }
        """;

    public sealed class MachineData
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
        public string this[string key]
        {
            get => _values.TryGetValue(key, out var v) ? v : "";
            set => _values[key] = value ?? "";
        }
        public bool Has(string key) => _values.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v);
        public IEnumerable<KeyValuePair<string, string>> All => _values;
    }

    public static MachineData Collect()
    {
        var data = new MachineData();
        string tag = Environment.ProcessId.ToString();
        string scriptPath = Path.Combine(Path.GetTempPath(), $"covolt_machine_{tag}.ps1");
        string jsonPath = Path.Combine(Path.GetTempPath(), $"covolt_machine_{tag}.json");
        try
        {
            // 脚本含中文注释，必须带 UTF-8 BOM，否则 Windows PowerShell 5.1 会按系统 ANSI 代码页解析而失败
            File.WriteAllText(scriptPath, PsScript, new System.Text.UTF8Encoding(true));
            try { if (File.Exists(jsonPath)) File.Delete(jsonPath); } catch { }
            var (code, output) = Shell.Run(Shell.System32(@"WindowsPowerShell\v1.0\powershell.exe"),
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{scriptPath}\" -OutPath \"{jsonPath}\"", 20000);
            string? json = null;
            if (File.Exists(jsonPath))
            {
                try { json = File.ReadAllText(jsonPath, System.Text.Encoding.UTF8); } catch { }
            }
            if (string.IsNullOrWhiteSpace(json) && code == 0 && output.TrimStart().StartsWith('{')) json = output;
            if (!string.IsNullOrWhiteSpace(json) && json.TrimStart().StartsWith('{'))
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in doc.RootElement.EnumerateObject())
                        data[prop.Name] = prop.Value.ValueKind == JsonValueKind.Null ? "" : prop.Value.ToString();
                }
            }
        }
        catch { }
        finally
        {
            try { if (File.Exists(scriptPath)) File.Delete(scriptPath); } catch { }
            try { if (File.Exists(jsonPath)) File.Delete(jsonPath); } catch { }
        }

        MergeRegistry(data, @"HARDWARE\DESCRIPTION\System\BIOS", new Dictionary<string, string>
        {
            ["system_family"] = "SystemFamily", ["system_version"] = "SystemVersion", ["system_sku"] = "SystemSKU",
            ["system_product"] = "SystemProductName", ["system_manufacturer"] = "SystemManufacturer",
            ["baseboard_product"] = "BaseBoardProduct", ["baseboard_manufacturer"] = "BaseBoardManufacturer",
            ["bios_version"] = "BIOSVersion",
        });
        MergeRegistry(data, @"SOFTWARE\Microsoft\Windows\CurrentVersion\OEMInformation",
            new Dictionary<string, string> { ["oem_model"] = "Model" });
        return data;
    }

    private static void MergeRegistry(MachineData data, string subKey, Dictionary<string, string> mapping)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(subKey);
            if (key is null) return;
            foreach (var (field, name) in mapping)
            {
                if (data.Has(field)) continue;
                if (key.GetValue(name) is string s && s.Trim().Length > 0) data[field] = s.Trim();
            }
        }
        catch { }
    }
}