$ErrorActionPreference = 'Continue'
& 'D:\Python\python.exe' (Join-Path $PSScriptRoot 'ringbin_test.py')
Write-Host ''
Read-Host '按回车键退出'
