"""离屏截图：直接 grab 电压偏移页（需管理员才能连上 MSR 通道）。"""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from PySide6.QtCore import QEventLoop, QTimer
from PySide6.QtGui import QFont
from PySide6.QtWidgets import QApplication

from covolt.theme import QSS
from covolt.ui import MainWindow


def main():
    out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.environ.get("TEMP", "."), "covolt_voltage.png")
    page = int(sys.argv[2]) if len(sys.argv) > 2 else 1
    wait_ms = int(sys.argv[3]) if len(sys.argv) > 3 else 2500
    app = QApplication(sys.argv)
    app.setStyle("Fusion")
    app.setFont(QFont("Microsoft YaHei UI", 9))
    app.setStyleSheet(QSS)
    window = MainWindow(False, False, page)
    orig_set_page = window._set_page

    def traced(index):
        import traceback
        print("SET_PAGE", index)
        traceback.print_stack(limit=4)
        return orig_set_page(index)

    window._set_page = traced
    window.resize(1180, 900)
    window.show()
    print("index right after show:", window.stack.currentIndex())
    loop = QEventLoop()
    QTimer.singleShot(wait_ms, loop.quit)
    loop.exec()
    pix = window.grab()
    pix.save(out)
    print(f"saved={out} size={pix.width()}x{pix.height()} page={window.stack.currentIndex()} "
          f"backend={window.backend.name if window.backend else None}")
    window._quitting = True
    window.close()
    app.quit()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
