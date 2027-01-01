param(
    [switch]$Publish,
    [switch]$PublishDev,
    [switch]$SelfTest,
    [string]$RenderDir = "",
    [string]$CompatDir = "",
    [string]$Theme = "light",
    [string]$Size = "1240x840",
    [string]$Lang = ""
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$proj = Join-Path $root "src\CoVolt.WinUI\CoVolt.WinUI.csproj"
$dotnet = Join-Path $env:USERPROFILE ".dotnet10\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

if ($Publish -or $PublishDev) {
    $outDir = Join-Path $root "dist\Co-Volt"
    # 首次从旧根目录布局迁移到 config\（Co-Volt.ini + profiles\）
    $legacyIni = Join-Path $outDir "Co-Volt.ini"
    $cfgDir = Join-Path $outDir "config"
    if ((Test-Path -LiteralPath $legacyIni) -and -not (Test-Path -LiteralPath (Join-Path $cfgDir "Co-Volt.ini"))) {
        New-Item -ItemType Directory -Path $cfgDir -Force | Out-Null
        Move-Item -LiteralPath $legacyIni -Destination (Join-Path $cfgDir "Co-Volt.ini") -Force
    }
    $legacyProfiles = Join-Path $outDir "profiles"
    if ((Test-Path -LiteralPath $legacyProfiles) -and -not (Test-Path -LiteralPath (Join-Path $cfgDir "profiles"))) {
        New-Item -ItemType Directory -Path $cfgDir -Force | Out-Null
        Move-Item -LiteralPath $legacyProfiles -Destination (Join-Path $cfgDir "profiles") -Force
    }

    # 发布时保留用户的 config\（Co-Volt.ini + profiles\）与 logs\（启动日志 + CSV 日志）
    $keep = Join-Path $env:TEMP ("covolt-winui-publish-keep-" + [guid]::NewGuid().ToString("N"))
    $hasConfig = Test-Path -LiteralPath (Join-Path $outDir "config")
    $hasLogs = Test-Path -LiteralPath (Join-Path $outDir "logs")
    if ($hasConfig -or $hasLogs) {
        New-Item -ItemType Directory -Path $keep -Force | Out-Null
        if ($hasConfig) { Copy-Item -LiteralPath (Join-Path $outDir "config") -Destination $keep -Recurse -Force }
        if ($hasLogs) { Copy-Item -LiteralPath (Join-Path $outDir "logs") -Destination $keep -Recurse -Force }
    }
    if (Test-Path -LiteralPath $outDir) { Remove-Item -LiteralPath $outDir -Recurse -Force }
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
    $args = @("publish", $proj, "-c", "Release", "-p:Platform=x64", "-r", "win-x64",
              "--self-contained", "false", "-v:q", "-nologo", "-o", $outDir)
    if ($PublishDev) { $args += "-p:DevManifest=true" } else { $args += "-p:DevManifest=false" }
    & $dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "publish failed" }
    # WinUI 3 的 dotnet publish -o 不会带出 .pri / .xbf（XAML 编译产物），缺了会在启动时 XamlParseException。
    # 从 Release 构建输出（win-x64）补齐这些文件。
    $relOut = Join-Path $root "src\CoVolt.WinUI\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64"
    if (Test-Path -LiteralPath $relOut) {
        foreach ($name in @("Co-Volt.pri", "App.xbf", "MainWindow.xbf")) {
            $src = Join-Path $relOut $name
            if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination $outDir -Force }
        }
        $views = Join-Path $relOut "Views"
        if (Test-Path -LiteralPath $views) {
            $dstViews = Join-Path $outDir "Views"
            if (-not (Test-Path -LiteralPath $dstViews)) { New-Item -ItemType Directory -Path $dstViews -Force | Out-Null }
            Copy-Item -Path (Join-Path $views "*") -Destination $dstViews -Force
        }
    }

    # 裁剪未使用的 Windows App SDK 组件，显著减小发布体积（约 46 MB）：
    # Windows AI / ONNX Runtime / DirectML / Widgets / Workloads / NPU 检测均未被本应用引用。
    $pruneFiles = @(
        "DirectML.dll", "onnxruntime.dll", "onnxruntime_providers_shared.dll", "Microsoft.ML.OnnxRuntime.dll",
        "Microsoft.Windows.Widgets.dll", "Microsoft.Windows.Widgets.Projection.dll", "Microsoft.Windows.Widgets.winmd",
        "Microsoft.Windows.Workloads.dll", "Microsoft.Windows.Workloads.Resources.dll",
        "Microsoft.Windows.Workloads.Resources_ec.dll", "Microsoft.Windows.Workloads.winmd",
        "Microsoft.Windows.Workloads.Projection.dll", "Microsoft.Windows.SemanticSearch.winmd",
        "Microsoft.Windows.Vision.winmd", "Microsoft.Windows.VisionInternal.winmd",
        "Microsoft.Windows.Internal.Vision.winmd", "Microsoft.Windows.Private.Workloads.SessionManager.winmd",
        "Microsoft.Windows.AI.ContentModerationInternal.winmd",
        "workloads.json", "workloads.365.json", "workloads.j32.json",
        "workloads.lnl.json", "workloads.qnn.json", "workloads.stx.json"
    )
    foreach ($f in $pruneFiles) {
        $p = Join-Path $outDir $f
        if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force }
    }
    foreach ($f in (Get-ChildItem -LiteralPath $outDir -File -Filter "Microsoft.Windows.AI.*" -ErrorAction SilentlyContinue)) {
        Remove-Item -LiteralPath $f.FullName -Force -ErrorAction SilentlyContinue
    }
    $npuDir = Join-Path $outDir "NpuDetect"
    if (Test-Path -LiteralPath $npuDir) { Remove-Item -LiteralPath $npuDir -Recurse -Force }

    # 卫星语言资源只保留简体中文与英文（界面语言），其余 84 个语言目录不随包分发
    foreach ($d in (Get-ChildItem -LiteralPath $outDir -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match "^[a-z]{2,3}(-[A-Za-z0-9]+)*$" -and $_.Name -notin @("zh-CN", "en-us") })) {
        Remove-Item -LiteralPath $d.FullName -Recurse -Force -ErrorAction SilentlyContinue
    }

    $zip = Join-Path $root "dist\Co-Volt-v2.0.0.zip"
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
    Compress-Archive -Path (Join-Path $outDir "*") -DestinationPath $zip -CompressionLevel Optimal
    # 压缩包只含程序文件，不打包个人配置与日志；发布目录恢复用户 config\ 与 logs\
    if ($hasConfig) { Copy-Item -LiteralPath (Join-Path $keep "config") -Destination $outDir -Recurse -Force }
    if ($hasLogs) { Copy-Item -LiteralPath (Join-Path $keep "logs") -Destination $outDir -Recurse -Force }
    if (Test-Path -LiteralPath $keep) { Remove-Item -LiteralPath $keep -Recurse -Force }

    # 每次发布程序时同步打包源码包（source\Co-Volt-v2.0.0-source.zip）：
    # 只包含 README.md、build.ps1、src\（排除 bin/obj/.vs）以及可阅读/可独立构建的说明文件。
    $srcStage = Join-Path $root "source\Co-Volt-v2.0.0-source"
    $srcZip = Join-Path $root "source\Co-Volt-v2.0.0-source.zip"
    if (Test-Path -LiteralPath $srcStage) { Remove-Item -LiteralPath $srcStage -Recurse -Force }
    if (Test-Path -LiteralPath $srcZip) { Remove-Item -LiteralPath $srcZip -Force }
    New-Item -ItemType Directory -Path $srcStage -Force | Out-Null
    foreach ($f in @("README.md", "build.ps1", "LICENSE")) {
        $p = Join-Path $root $f
        if (Test-Path -LiteralPath $p) { Copy-Item -LiteralPath $p -Destination $srcStage -Force }
    }
    $licDir = Join-Path $root "LICENSES"
    if (Test-Path -LiteralPath $licDir) { Copy-Item -LiteralPath $licDir -Destination (Join-Path $srcStage "LICENSES") -Recurse -Force }
    $instDir = Join-Path $root "installer\CoVolt.Setup"
    if (Test-Path -LiteralPath $instDir) {
        $dstInst = Join-Path $srcStage "installer\CoVolt.Setup"
        New-Item -ItemType Directory -Path $dstInst -Force | Out-Null
        foreach ($f in (Get-ChildItem -LiteralPath $instDir -File -Force | Where-Object { $_.Name -ne 'Payload.zip' })) {
            Copy-Item -LiteralPath $f.FullName -Destination $dstInst -Force
        }
    }
    $srcTree = Join-Path $root "src"
    $dstTree = Join-Path $srcStage "src"
    New-Item -ItemType Directory -Path $dstTree -Force | Out-Null
    $srcDirs = Get-ChildItem -LiteralPath $srcTree -Recurse -Directory -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '\\(bin|obj|\.vs)(\\|$)' }
    foreach ($d in $srcDirs) {
        $rel = $d.FullName.Substring($srcTree.Length).TrimStart('\')
        New-Item -ItemType Directory -Path (Join-Path $dstTree $rel) -Force | Out-Null
    }
    $srcFiles = Get-ChildItem -LiteralPath $srcTree -Recurse -File -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '\\(bin|obj|\.vs)(\\|$)' }
    foreach ($f in $srcFiles) {
        $rel = $f.FullName.Substring($srcTree.Length).TrimStart('\')
        Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $dstTree $rel) -Force
    }
    foreach ($doc in @("使用说明.txt", "UserGuide.txt")) {
        $p = Join-Path $srcTree "CoVolt.WinUI\Assets\resources\$doc"
        if (Test-Path -LiteralPath $p) { Copy-Item -LiteralPath $p -Destination $srcStage -Force }
    }
    Compress-Archive -Path (Join-Path $srcStage "*") -DestinationPath $srcZip -CompressionLevel Optimal
    $srcCount = (Get-ChildItem -LiteralPath $srcStage -Recurse -File | Measure-Object).Count
    Write-Host ("source package: {0} ({1} files, {2:N2} MB)" -f $srcZip, $srcCount, ((Get-Item $srcZip).Length / 1MB))

    $exe = Join-Path $outDir "Co-Volt.exe"
    $size = (Get-ChildItem $outDir -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
    Write-Host ("published: {0} (folder {1:N1} MB, zip {2:N1} MB, exe {3})" -f $outDir, $size, ((Get-Item $zip).Length / 1MB), (Test-Path $exe))
    exit 0
}

if ($SelfTest) {
    $cfg = if ($PublishDev) { "Release" } else { "Debug" }
    $args = @("build", $proj, "-c", $cfg, "-p:Platform=x64", "-p:DevManifest=true", "-v:q", "-nologo")
    & $dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "build failed" }
    $out = Join-Path $root "src\CoVolt.WinUI\bin\x64\$cfg\net10.0-windows10.0.19041.0"
    $exe = Join-Path $out "Co-Volt.exe"
    $a = @("--selftest", "--no-risk", "--render-size=$Size", "--preview-theme=$Theme")
    if ($Lang) { $a += "--preview-lang=$Lang" }
    if ($RenderDir) { $a += "--render=$RenderDir" }
    if ($CompatDir) { $a += "--compat=$CompatDir" }
    $p = Start-Process -FilePath $exe -ArgumentList $a -WorkingDirectory $out -PassThru
    $timeout = if ($CompatDir) { 240000 } else { 60000 }
    if (-not $p.WaitForExit($timeout)) { $p.Kill(); throw "selftest timeout" }
    Write-Host "selftest exit=$($p.ExitCode) log=$out\Co-Volt-startup.log"
    exit $p.ExitCode
}

& $dotnet build $proj -c Debug -p:Platform=x64 -p:DevManifest=true -v:q -nologo