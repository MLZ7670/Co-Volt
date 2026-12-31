#Requires -RunAsAdministrator
<#
  iocbios2 驱动“仅驱动共存”安装 / 启动脚本

  设计目标：
    * 不安装、不运行原厂调校程序，不创建原厂调校服务；
    * 如果系统已有 iocbios2 内核服务，只复用/启动它，不覆盖现有文件；
    * 干净机器没有 iocbios2 内核服务时：注册随包签名 catalog（xtucomponent.cat），
      复制 iocbios2.sys，仅创建内核服务 iocbios2 并启动；失败时回滚刚创建的服务与文件。

  注意：iocbios2.sys 是 Catalog 签名；干净机器不能只复制 sys，否则可能报 577。
#>
$ErrorActionPreference = "Stop"

$serviceName = "XTUComponent"
$driverDir = Join-Path $PSScriptRoot "driver"
$sysSrc = Join-Path $driverDir "iocbios2.sys"
$catSrc = Join-Path $driverDir "xtucomponent.cat"
$sysDst = Join-Path $env:SystemRoot "System32\drivers\iocbios2.sys"

Write-Host "=== iocbios2 driver-only setup ==="

# 1) 已有 iocbios2 内核服务：只启动，不修改任何驱动文件/服务配置。
$svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($svc) {
    Write-Host "Service $serviceName already exists (status: $($svc.Status)). Keeping existing driver/files untouched."
    if ($svc.Status -ne "Running") {
        Write-Host "Starting $serviceName ..."
        & sc.exe start $serviceName | ForEach-Object { Write-Host $_ }
        Start-Sleep -Milliseconds 900
        $svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
    }
    if ($svc -and $svc.Status -eq "Running") {
        Write-Host "Done: iocbios2 driver is ready (reused existing service)."
        exit 0
    }
    throw "Service $serviceName exists but is not running. Existing driver was NOT modified to avoid conflicting with the existing driver. Check sc.exe output above."
}

if (!(Test-Path -LiteralPath $sysSrc)) { throw "Driver file not found: $sysSrc" }
if (!(Test-Path -LiteralPath $catSrc)) { throw "Catalog file not found: $catSrc (iocbios2.sys is catalog-signed and needs xtucomponent.cat on a clean machine)" }

# 2) 通过 Windows CryptoAPI 注册驱动 catalog 到 CatRoot（不依赖 INF 里的其它组件）。
if (-not ("IocbiosCatalogInstaller" -as [type])) {
Add-Type -TypeDefinition @"
using System;
using System.IO;
using System.Runtime.InteropServices;
public static class IocbiosCatalogInstaller
{
    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern bool CryptCATAdminAcquireContext(out IntPtr ph, ref Guid g, uint flags);
    [DllImport("wintrust.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CryptCATAdminAddCatalog(IntPtr h, string catalogFile, string selectBaseName, uint flags);
    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern bool CryptCATAdminReleaseCatalogContext(IntPtr h, IntPtr info, uint flags);
    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern bool CryptCATAdminReleaseContext(IntPtr h, uint flags);

    public static string Register(string catalogPath)
    {
        Guid g = new Guid("F750E6C3-38EE-11D1-85E5-00C04FC295EE");
        IntPtr h = IntPtr.Zero, info = IntPtr.Zero;
        try
        {
            if (!CryptCATAdminAcquireContext(out h, ref g, 0))
                return "AcquireContext failed, Win32=" + Marshal.GetLastWin32Error();
            info = CryptCATAdminAddCatalog(h, catalogPath, null, 0);
            if (info == IntPtr.Zero)
            {
                int e1 = Marshal.GetLastWin32Error();
                if (e1 == 183 || e1 == unchecked((int)0x800700B7)) return "OK";
                info = CryptCATAdminAddCatalog(h, catalogPath, Path.GetFileName(catalogPath), 0);
                if (info == IntPtr.Zero)
                {
                    int e2 = Marshal.GetLastWin32Error();
                    if (e2 == 183 || e2 == unchecked((int)0x800700B7)) return "OK";
                    return "AddCatalog failed, Win32=" + e1 + "/" + e2;
                }
            }
            return "OK";
        }
        catch (Exception ex) { return "Exception: " + ex.Message; }
        finally
        {
            if (info != IntPtr.Zero && h != IntPtr.Zero) CryptCATAdminReleaseCatalogContext(h, info, 0);
            if (h != IntPtr.Zero) CryptCATAdminReleaseContext(h, 0);
        }
    }
}
"@
}

Write-Host "Registering driver catalog ..."
$catResult = [IocbiosCatalogInstaller]::Register($catSrc)
if ($catResult -ne "OK") { throw "Catalog registration failed: $catResult" }

$sysExisted = Test-Path -LiteralPath $sysDst
$createdService = $false
try {
    # 3) 驱动文件到系统驱动目录：若已有文件则保留不覆盖。
    if (-not $sysExisted) {
        Write-Host "Preparing driver file $sysDst ..."
        Copy-Item -LiteralPath $sysSrc -Destination $sysDst -Force
    } else {
        Write-Host "Existing driver file kept (not overwritten): $sysDst"
    }

    # 4) 只创建 iocbios2 内核服务（不创建原厂调校服务）。
    Write-Host "Creating kernel service $serviceName ..."
    $createOut = & sc.exe create $serviceName type= kernel start= demand binPath= "\SystemRoot\System32\drivers\iocbios2.sys" DisplayName= "Intel iocbios2 Component driver" 2>&1
    $createOut | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -eq 0) { $createdService = $true }
    $createText = ($createOut | Out-String)
    if ($LASTEXITCODE -ne 0 -and $createText -notmatch "1073" -and $createText -notmatch "already exists") {
        throw "sc create failed (exit code $LASTEXITCODE)."
    }

    Write-Host "Starting $serviceName ..."
    $startOut = & sc.exe start $serviceName 2>&1
    $startOut | ForEach-Object { Write-Host $_ }
    Start-Sleep -Milliseconds 900

    $s = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
    if ($s -and $s.Status -eq "Running") {
        Write-Host "Done: iocbios2 kernel service registered and running (driver-only, no vendor tuning app installed)."
        exit 0
    }
    throw "Driver service failed to start. If sc.exe reports error 577, catalog registration was rejected or blocked by security policy."
}
catch {
    $err = $_
    Write-Warning "Driver-only setup failed; rolling back this run's changes..."
    if ($createdService) {
        & sc.exe stop $serviceName 2>$null | Out-Null
        & sc.exe delete $serviceName 2>$null | Out-Null
    }
    if (-not $sysExisted -and (Test-Path -LiteralPath $sysDst)) {
        Remove-Item -LiteralPath $sysDst -Force -ErrorAction SilentlyContinue
    }
    throw $err
}