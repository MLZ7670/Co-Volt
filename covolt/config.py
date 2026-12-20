"""INI 配置与开机自启。"""
from __future__ import annotations

import configparser
import os
import subprocess
import sys
import winreg

APP_NAME = "Co-Volt"
TASK_NAME = "Co-Volt Autostart"
CONFIG_NAME = "Co-Volt.ini"
CREATE_NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)


def app_dir():
    if getattr(sys, "frozen", False):
        return os.path.dirname(os.path.abspath(sys.executable))
    return os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def profiles_dir():
    path = os.path.join(app_dir(), "profiles")
    try:
        os.makedirs(path, exist_ok=True)
    except OSError:
        pass
    return path


def profile_path(name):
    return os.path.join(profiles_dir(), f"{name}.ini")


def list_profiles():
    try:
        return sorted(os.path.splitext(f)[0] for f in os.listdir(profiles_dir())
                      if f.lower().endswith(".ini"))
    except OSError:
        return []


class Config:
    def __init__(self, path=None):
        self.path = path or self._default_path()
        self.cp = configparser.ConfigParser()
        try:
            self.cp.read(self.path, encoding="utf-8-sig")
        except Exception:
            pass

    @staticmethod
    def _default_path():
        p = os.path.join(app_dir(), CONFIG_NAME)
        try:
            with open(p, "a", encoding="utf-8"):
                pass
            return p
        except OSError:
            base = os.path.join(os.environ.get("APPDATA", os.path.expanduser("~")), APP_NAME)
            os.makedirs(base, exist_ok=True)
            return os.path.join(base, CONFIG_NAME)

    def get(self, section, key, default=""):
        return self.cp.get(section, key, fallback=str(default))

    def get_int(self, section, key, default=0):
        try:
            return int(self.get(section, key, default))
        except (TypeError, ValueError):
            return default

    def get_float(self, section, key, default=0.0):
        try:
            return float(self.get(section, key, default))
        except (TypeError, ValueError):
            return default

    def get_bool(self, section, key, default=False):
        value = self.get(section, key, "1" if default else "0").strip().lower()
        if value in ("1", "true", "yes", "on"):
            return True
        if value in ("0", "false", "no", "off"):
            return False
        return default

    def set(self, section, key, value, defer=False):
        """写入一个键值。defer=True 时只更新内存、不落盘，配合 save() 批量写。"""
        if not self.cp.has_section(section):
            self.cp.add_section(section)
        if isinstance(value, bool):
            text = "1" if value else "0"
        elif isinstance(value, float):
            text = f"{value:.6g}"
        else:
            text = str(value)
        self.cp.set(section, key, text)
        if not defer:
            self.save()

    def save(self):
        """把内存中的全部配置一次性写盘。"""
        try:
            with open(self.path, "w", encoding="utf-8") as fh:
                self.cp.write(fh)
        except OSError:
            pass


RUN_KEY = r"Software\Microsoft\Windows\CurrentVersion\Run"


def _run_schtasks(*args):
    proc = subprocess.run(["schtasks"] + list(args), capture_output=True, timeout=20,
                          creationflags=CREATE_NO_WINDOW)
    raw = (proc.stdout or b"") + (proc.stderr or b"")
    try:
        text = raw.decode("gbk", errors="replace").strip()
    except Exception:
        text = raw.decode("utf-8", errors="replace").strip()
    return proc.returncode, text


def _relax_task_limits():
    """计划任务默认“用电池时不启动/切换电池就停止”，笔记本上会导致自启无效。"""
    ps = (
        f"$t = Get-ScheduledTask -TaskName '{TASK_NAME}' -ErrorAction Stop; "
        "$t.Settings.DisallowStartIfOnBatteries = $false; "
        "$t.Settings.StopIfGoingOnBatteries = $false; "
        "$t.Settings.StartWhenAvailable = $true; "
        "$t.Settings.ExecutionTimeLimit = 'PT0S'; "
        f"Set-ScheduledTask -TaskName '{TASK_NAME}' -Settings $t.Settings | Out-Null"
    )
    try:
        subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", ps],
                       capture_output=True, timeout=30, creationflags=CREATE_NO_WINDOW)
    except Exception:
        pass


def _remove_run_value(name: str):
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, RUN_KEY, 0, winreg.KEY_SET_VALUE) as key:
            try:
                winreg.DeleteValue(key, name)
            except FileNotFoundError:
                pass
    except OSError:
        pass


def set_autostart(enabled: bool, exe_path: str, args: str = "--apply --minimized"):
    """用计划任务实现自启：最高权限、登录即启动，避免 HKCU Run 触发 UAC 失败。"""
    _remove_run_value(APP_NAME)

    if enabled:
        cmd = exe_path.strip()
        if not cmd.startswith('"'):
            cmd = f'"{cmd}"'
        code, out = _run_schtasks(
            "/Create", "/TN", TASK_NAME, "/TR", f"{cmd} {args}".strip(),
            "/SC", "ONLOGON", "/RL", "HIGHEST", "/F")
        if code != 0:
            raise RuntimeError(out or f"schtasks 返回 {code}")
        _relax_task_limits()
        if not is_autostart_enabled():
            raise RuntimeError("计划任务已创建但查询不到，请检查任务计划程序")
    else:
        _run_schtasks("/Delete", "/TN", TASK_NAME, "/F")


def is_autostart_enabled() -> bool:
    code, _out = _run_schtasks("/Query", "/TN", TASK_NAME)
    return code == 0
