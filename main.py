"""Co-Volt Python 版入口。"""
from __future__ import annotations

import ctypes
import os
import sys
import traceback
from datetime import datetime

from PySide6.QtCore import Qt, QTimer
from PySide6.QtGui import QColor, QFont
from PySide6.QtWidgets import QApplication, QDialogButtonBox, QGraphicsDropShadowEffect, QMessageBox

from covolt.config import Config
from covolt.instance import APP_ID, SingleInstance, notify_already_running
from covolt.jumplist import set_tasks
from covolt.theme import QSS, build_qss, resolve_background, ui_font
from covolt.ui import MainWindow, _app_icon
from covolt.widgets import FullHintingGuard, HoverTipManager, UiProxyStyle

# 任务栏右键菜单（Jump List）里的任务项
JUMP_TASKS = [
    ("停止并移除 Co-Volt 驱动", "--stop-driver"),
    ("应用全部并卸载驱动", "--apply-unload"),
]
CLI_COMMANDS = {"--stop-driver": "stop-driver", "--apply-unload": "apply-unload"}



def _log(text):
    try:
        path = os.path.join(os.path.dirname(os.path.abspath(sys.argv[0])), "Co-Volt-startup.log")
        with open(path, "a", encoding="utf-8") as fh:
            fh.write(f"{datetime.now():%Y-%m-%d %H:%M:%S.%f} {text}\n")
    except OSError:
        pass


def _reset_log():
    """每次启动清空旧日志，只保留本次会话记录。"""
    try:
        path = os.path.join(os.path.dirname(os.path.abspath(sys.argv[0])),
                            "Co-Volt-startup.log")
        with open(path, "w", encoding="utf-8"):
            pass
    except OSError:
        pass


def _risk_notice() -> bool:
    """风险提示：返回 True 表示已了解，False 表示关闭（不启动软件）。"""
    box = QMessageBox()
    # 标题栏左侧图标用咱们自己的 LOGO（内容区黄色警告三角保持不变）
    box.setWindowIcon(_app_icon())
    box.setIcon(QMessageBox.Icon.Warning)
    box.setWindowTitle("风险提示")
    box.setText("本软件仅提供软件层面修改，如导致硬件损坏与作者无关。")
    box.setInformativeText("继续使用即表示你已了解并自行承担相关风险。可在“设置”页关闭启动时的风险提示。")
    box.setStandardButtons(QMessageBox.StandardButton.Ok | QMessageBox.StandardButton.Cancel)
    ok = box.button(QMessageBox.StandardButton.Ok)
    ok.setText("我已了解")
    cancel = box.button(QMessageBox.StandardButton.Cancel)
    cancel.setText("关闭")
    cancel.setObjectName("secondary")
    # 与软件本体按钮一致：紧凑尺寸 + 圆角 + 阴影
    for btn, alpha in ((ok, 45), (cancel, 32)):
        btn.setProperty("compact", True)
        btn.setFixedHeight(30)
        btn.style().unpolish(btn)
        btn.style().polish(btn)
        effect = QGraphicsDropShadowEffect(btn)
        effect.setBlurRadius(6)
        effect.setOffset(0, 1)
        effect.setColor(QColor(15, 23, 42, alpha))
        btn.setGraphicsEffect(effect)
    # QGraphicsDropShadowEffect 会画到按钮矩形之外，原生 QMessageBox 的按钮盒
    # 紧贴对话框底边、不为阴影留空间，高 DPI 下按钮底部阴影连同圆角会被裁掉。
    # 给按钮盒底部留出内边距，让阴影完整显示、按钮不被遮盖。
    button_box = box.findChild(QDialogButtonBox)
    if button_box is not None:
        button_box.setContentsMargins(0, 0, 0, 14)
    box.setDefaultButton(ok)
    box.setEscapeButton(cancel)
    return box.exec() == QMessageBox.StandardButton.Ok


def _risk_prompt(cfg) -> bool:
    """首次启动强制显示风险提示；之后由设置页开关决定是否显示。

    返回 False 表示用户选择了“关闭”，调用方应直接退出、不启动主界面。
    """
    first_run = not cfg.get_bool("UI", "risk_ack", False)
    if first_run or cfg.get_bool("UI", "risk_tip", True):
        if not _risk_notice():
            return False
        if first_run:
            cfg.set("UI", "risk_ack", True)
    return True


def main():
    apply_on_start = "--apply" in sys.argv
    start_minimized = "--minimized" in sys.argv
    command = next((CLI_COMMANDS[arg] for arg in sys.argv if arg in CLI_COMMANDS), "")
    page_index = 0
    profile = None
    for i, arg in enumerate(sys.argv):
        if arg.startswith("--tab="):
            try:
                page_index = int(arg.split("=", 1)[1])
            except ValueError:
                page_index = 0
        elif arg == "--profile" and i + 1 < len(sys.argv):
            profile = sys.argv[i + 1]
        elif arg.startswith("--profile="):
            profile = arg.split("=", 1)[1]

    try:
        ctypes.windll.shell32.SetCurrentProcessExplicitAppUserModelID(APP_ID)
    except Exception:
        pass

    QApplication.setHighDpiScaleFactorRoundingPolicy(
        Qt.HighDpiScaleFactorRoundingPolicy.PassThrough)
    app = QApplication(sys.argv)
    app.setApplicationName("Co-Volt")
    app.setStyle(UiProxyStyle("Fusion"))
    app.setFont(ui_font(10))
    # Win11 风格：按配置应用背景图与半透明卡片
    try:
        _cfg = Config()
        _bg = resolve_background(_cfg.get("UI", "bg_image", ""))
        _card_op = _cfg.get_int("UI", "card_opacity", 100)
        _side_op = _cfg.get_int("UI", "sidebar_opacity", 100)
        app.setStyleSheet(build_qss(_bg, _card_op, _side_op))
    except Exception:
        app.setStyleSheet(QSS)
    # Qt 自带对话框会覆盖字体、丢掉全 hinting，这里统一补回
    hint_guard = FullHintingGuard(app)
    app.installEventFilter(hint_guard)
    app._hint_guard = hint_guard
    # 统一接管 tooltip：0.3 秒延迟 + 自绘圆角气泡
    hover_tips = HoverTipManager(app)
    app.installEventFilter(hover_tips)
    app._hover_tips = hover_tips

    def excepthook(exc_type, exc_value, exc_tb):
        text = "".join(traceback.format_exception(exc_type, exc_value, exc_tb))
        _log("UnhandledException: " + text)
        try:
            from PySide6.QtWidgets import QMessageBox
            QMessageBox.critical(None, "Co-Volt 未处理异常", text)
        except Exception:
            pass

    sys.excepthook = excepthook

    # 单实例校验：已有实例在运行就提醒并把指令转过去，然后退出
    instance = SingleInstance()
    forward = command or ("ping" if (apply_on_start or start_minimized) else "show")
    if not instance.acquire():
        sent = instance.send(forward)
        _log(f"already running, sent={sent} command={forward}")
        if forward == "show":
            notify_already_running(None)
        return 0

    # 只有拿到单实例锁才清空旧日志：每次启动只保留本次会话日志
    _reset_log()
    _log("start")

    # 先开始监听，避免初始化期间的重复点击又拉起第二个实例
    early_commands = []
    instance.command_received.connect(early_commands.append)
    if not instance.listen():
        _log("single instance listen failed")

    # 风险提示：首次启动强制显示，之后由设置页开关控制；自启/静默启动不弹
    cfg = Config()
    if not (apply_on_start or start_minimized):
        if not _risk_prompt(cfg):
            # 用户点了“关闭”或直接关掉提示框：不启动软件本体
            _log("risk notice closed, exit")
            instance.release()
            return 0

    start_hidden = start_minimized or cfg.get_bool("UI", "auto_min", False)
    window = MainWindow(apply_on_start, start_minimized, page_index, profile)
    instance.command_received.connect(window.handle_instance_command)
    if start_hidden and window.tray.isVisible():
        _log("start hidden to tray")
    else:
        window.show()
    if command:
        QTimer.singleShot(400, lambda: window.handle_instance_command(command))
    for early in early_commands:
        QTimer.singleShot(300, lambda c=early: window.handle_instance_command(c))
    QTimer.singleShot(800, lambda: _log(f"jump list: {set_tasks(APP_ID, JUMP_TASKS)}"))
    code = app.exec()
    _log("exit")
    return code


if __name__ == "__main__":
    raise SystemExit(main())
