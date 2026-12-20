"""单实例校验：重复启动时提醒并唤醒已运行窗口，同时作为命令行指令通道。"""
from __future__ import annotations

import ctypes

from PySide6.QtCore import QIODevice, QObject, Signal
from PySide6.QtNetwork import QLocalServer, QLocalSocket
from PySide6.QtWidgets import QMessageBox

APP_ID = "CoVolt.MSR.Panel"
SERVER_NAME = "CoVolt.MSR.Panel.Instance"
MUTEX_NAME = "Local\\CoVolt.MSR.Panel.Instance"
COMMANDS = ("show", "stop-driver", "apply-unload")

kernel32 = ctypes.windll.kernel32
ERROR_ALREADY_EXISTS = 183


class SingleInstance(QObject):
    """互斥量原子判定重复启动，本地套接字负责把指令转给已运行实例。"""

    command_received = Signal(str)

    def __init__(self, parent=None):
        super().__init__(parent)
        self.server = None
        self._mutex = None

    def acquire(self) -> bool:
        """占用单实例互斥量；返回 False 表示已有实例正在运行。"""
        kernel32.CreateMutexW.restype = ctypes.c_void_p
        handle = kernel32.CreateMutexW(None, False, MUTEX_NAME)
        if not handle:
            return True
        if kernel32.GetLastError() == ERROR_ALREADY_EXISTS:
            kernel32.CloseHandle(ctypes.c_void_p(handle))
            return False
        self._mutex = handle
        return True

    def release(self):
        if self._mutex:
            kernel32.CloseHandle(ctypes.c_void_p(self._mutex))
            self._mutex = None

    def send(self, command: str, timeout_ms: int = 500) -> bool:
        """把指令发给已运行的实例；返回 True 表示转发成功。"""
        sock = QLocalSocket()
        sock.connectToServer(SERVER_NAME, QIODevice.OpenModeFlag.WriteOnly)
        if not sock.waitForConnected(timeout_ms):
            sock.abort()
            return False
        sock.write(command.encode("utf-8"))
        sock.flush()
        sock.waitForBytesWritten(1000)
        sock.disconnectFromServer()
        if sock.state() != QLocalSocket.LocalSocketState.UnconnectedState:
            sock.abort()
        return True

    def listen(self) -> bool:
        QLocalServer.removeServer(SERVER_NAME)
        self.server = QLocalServer(self)
        self.server.newConnection.connect(self._on_new_connection)
        return self.server.listen(SERVER_NAME)

    def _on_new_connection(self):
        if self.server is None:
            return
        while self.server.hasPendingConnections():
            conn = self.server.nextPendingConnection()
            if conn is None:
                continue
            conn.waitForReadyRead(300)
            data = bytes(conn.readAll()).decode("utf-8", "ignore").strip()
            conn.disconnectFromServer()
            conn.deleteLater()
            if data in COMMANDS:
                self.command_received.emit(data)


def notify_already_running(parent=None):
    box = QMessageBox(parent)
    # 标题栏图标用 Co-Volt LOGO（与风险提示框一致），避免显示通用窗口图标
    try:
        from .ui import _app_icon
        box.setWindowIcon(_app_icon())
    except Exception:
        pass
    box.setIcon(QMessageBox.Icon.Information)
    box.setWindowTitle("Co-Volt 已在运行")
    box.setText("Co-Volt 已经在运行中，不能重复启动。")
    box.setInformativeText("已为你切换到正在运行的窗口。\n如需退出，请右键任务栏图标（或托盘图标）选择退出。")
    box.setStandardButtons(QMessageBox.StandardButton.Ok)
    box.exec()
