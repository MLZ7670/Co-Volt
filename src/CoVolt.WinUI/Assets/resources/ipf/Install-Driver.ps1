#Requires -RunAsAdministrator
<#
  Intel IPF 驱动“仅驱动共存”安装 / 启动脚本（Ultra 200S/HX 套件）
  设计目标：
    * 不安装、不运行原厂调校程序，不创建任何原厂调校服务；
    * 已有 Intel IPF 服务（ipfsvc + ipf_cpu）时只启动/复用，不覆盖现有驱动包；
    * 干净机器没有 IPF 服务时，用 pnputil /add-driver 随包官方 IPF 驱动包（ipf_cpu.inf）安装，
      再验证 ipfsvc / ipf_cpu 正常运行；不修改驱动二进制。
#>
$ErrorActionPreference = "Stop"
$driverDir = Join-Path $PSScriptRoot "driver"
$inf = Join-Path $driverDir "ipf_cpu.inf"
$cat = Join-Path $driverDir "ipf_cpu.cat"
$sys = Join-Path $driverDir "ipf_cpu.sys"

Write-Host "=== Intel IPF driver-only setup ==="

$hasSvc = [bool](Get-Service -Name "ipfsvc" -ErrorAction SilentlyContinue)
$hasCpu = [bool](Get-Service -Name "ipf_cpu" -ErrorAction SilentlyContinue)
$hasLf  = [bool](Get-Service -Name "ipf_lf" -ErrorAction SilentlyContinue)

if ($hasSvc -or $hasCpu -or $hasLf) {
    if (-not ($hasSvc -and $hasCpu)) {
        throw "检测到不完整的 Intel IPF 服务注册（ipfsvc/ipf_cpu 未同时存在）。为避免覆盖现有厂商驱动，本脚本不自动重装；请修复/重新安装主板或厂商 IPF 驱动包。"
    }
    Write-Host "Intel IPF services already exist. Reusing existing driver packages (nothing overwritten)."
    foreach ($name in @("ipfsvc", "ipf_cpu")) {
        $s = Get-Service -Name $name -ErrorAction SilentlyContinue
        if ($s -and $s.Status -ne "Running") {
            Write-Host "Starting $name ..."
            & sc.exe start $name | ForEach-Object { Write-Host $_ }
        }
    }
    Start-Sleep -Milliseconds 1500
    $s1 = Get-Service -Name "ipfsvc" -ErrorAction SilentlyContinue
    $s2 = Get-Service -Name "ipf_cpu" -ErrorAction SilentlyContinue
    if ($s1 -and $s2 -and $s1.Status -eq "Running" -and $s2.Status -eq "Running") {
        Write-Host "Done: Intel IPF is ready (reused existing services; no vendor tuning service created)."
        exit 0
    }
    throw "Intel IPF 服务已存在但未能全部启动到 Running（ipfsvc=$($s1.Status), ipf_cpu=$($s2.Status)）。未覆盖现有驱动；请重启或检查厂商 IPF 安装。"
}

foreach ($f in @($inf, $cat, $sys)) {
    if (!(Test-Path -LiteralPath $f)) { throw "IPF driver file not found: $f" }
}

Write-Host "Installing bundled official IPF driver package (pnputil /add-driver) ..."
$out = & pnputil.exe /add-driver $inf /install 2>&1
$out | ForEach-Object { Write-Host $_ }
$code = $LASTEXITCODE
if ($code -ne 0) {
    Write-Warning "pnputil exit code=$code. 若本机无匹配的 Intel IPF 设备或系统策略拦截，安装可能失败；请查看上方输出。"
    exit 1
}

foreach ($name in @("ipf_cpu", "ipfsvc")) {
    $s = Get-Service -Name $name -ErrorAction SilentlyContinue
    if ($s -and $s.Status -ne "Running") {
        Write-Host "Starting $name ..."
        & sc.exe start $name | Out-Null
    }
}
for ($i = 0; $i -lt 20; $i++) {
    $s1 = Get-Service -Name "ipfsvc" -ErrorAction SilentlyContinue
    $s2 = Get-Service -Name "ipf_cpu" -ErrorAction SilentlyContinue
    if ($s1 -and $s2 -and $s1.Status -eq "Running" -and $s2.Status -eq "Running") {
        Write-Host "Done: Intel IPF registered and running (driver-only, no vendor tuning application installed)."
        exit 0
    }
    Start-Sleep -Milliseconds 300
}
$s1 = Get-Service -Name "ipfsvc" -ErrorAction SilentlyContinue
$s2 = Get-Service -Name "ipf_cpu" -ErrorAction SilentlyContinue
throw "IPF 驱动包已调用 pnputil，但服务未就绪（ipfsvc=$($s1.Status), ipf_cpu=$($s2.Status)）。可能需要重启系统，或该驱动包不匹配本机平台。"