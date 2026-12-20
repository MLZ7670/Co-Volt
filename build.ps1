param(
    [string]$Python = "D:\Python\python.exe"
)

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$env:PYINSTALLER_CONFIG_DIR = "D:\Python\pyinstaller-cache"

Push-Location $root
try {
    Write-Host "Building Co-Volt.exe with $Python ..."
    & $Python -m PyInstaller `
        --noconfirm --clean --onefile --windowed --uac-admin `
        --name "Co-Volt" `
        --icon "$root\resources\CoVolt.ico" `
        --version-file "$root\resources\version_info.txt" `
        --add-data "$root\resources;resources" `
        --distpath "$root\dist" `
        --workpath "D:\Python\pyinstaller-build" `
        --specpath "D:\Python\pyinstaller-spec" `
        "$root\main.py"
    if ($LASTEXITCODE -ne 0) { throw "PyInstaller 失败，退出码 $LASTEXITCODE" }
    Write-Host "Done: $root\dist\Co-Volt.exe"
}
finally {
    Pop-Location
}
