@echo off
set PY=D:\Python\pythonw.exe
if not exist "%PY%" set PY=D:\Python\python.exe
start "" "%PY%" "%~dp0layout_editor.py"
