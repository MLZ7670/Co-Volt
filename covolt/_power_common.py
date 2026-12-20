# -*- coding: utf-8 -*-
"""功耗页 mixin 共享的控件类与常量。"""
from __future__ import annotations
from PySide6.QtCore import QRectF, Qt, QTimer
from PySide6.QtGui import QColor, QPainter, QPainterPath, QPen
from PySide6.QtWidgets import QAbstractSpinBox, QSlider, QDoubleSpinBox, QStyle

PLANE_RATIO_LABELS = [f"{i}核" for i in range(1, 17)]
PL1_MAX = 4095.88
PL4_MAX = 1023.88
ICC_MAX = 511.75


class _TrimSpin(QDoubleSpinBox):
    """显示时去掉多余的 0：150 而不是 150.000。"""

    def textFromValue(self, value):
        return f"{value:.{self.decimals()}f}".rstrip("0").rstrip(".") or "0"


class _JumpSlider(QSlider):
    """自绘滑块：1px 黑色描边的进度条 + 正圆手柄，点击滑轨直接跳转。

    不用 QSS 画滑块，因为 Qt 会把 sub-page 画在手柄之后，盖掉手柄左侧一段描边。
    """

    TRACK_H = 6
    HANDLE_D = 16
    TRACK_BG = QColor("#E5E7EB")
    TRACK_FILL = QColor("#39C5BB")
    OUTLINE = QColor("#000000")

    def __init__(self, *args, **kwargs):
        super().__init__(*args, **kwargs)
        self.setFixedHeight(20)

    def _handle_center_x(self):
        span = max(0.0, self.width() - self.HANDLE_D)
        lo, hi = self.minimum(), self.maximum()
        ratio = (self.value() - lo) / (hi - lo) if hi > lo else 0.0
        return self.HANDLE_D / 2 + span * ratio

    def _handle_rect(self):
        d = self.HANDLE_D
        cx = self._handle_center_x()
        return QRectF(cx - d / 2, (self.height() - d) / 2, d, d)

    def _track_rect(self):
        """轨道矩形（半像素对齐，1px 描边才不会被抗锯齿摊成两行灰线）。"""
        left = self.HANDLE_D / 2 + 0.5
        right = self.width() - self.HANDLE_D / 2 - 0.5
        height = self.TRACK_H - 1
        top = round((self.height() - self.TRACK_H) / 2) + 0.5
        return QRectF(left, top, max(0.0, right - left), height)

    def _track_path(self):
        rect = self._track_rect()
        path = QPainterPath()
        path.addRoundedRect(rect, rect.height() / 2, rect.height() / 2)
        return path

    def paintEvent(self, event):
        p = QPainter(self)
        p.setRenderHint(QPainter.Antialiasing, True)
        enabled = self.isEnabled()
        track = self._track_path()
        rect = self._track_rect()

        # 底轨
        p.setPen(Qt.NoPen)
        p.setBrush(self.TRACK_BG if enabled else QColor("#F0F0F0"))
        p.drawPath(track)

        # 已选部分（裁剪在底轨内，保留左侧圆头）
        cx = self._handle_center_x()
        if cx > rect.left():
            fill = QPainterPath()
            fill.addRoundedRect(
                QRectF(rect.left(), rect.top(), cx - rect.left(), rect.height()),
                rect.height() / 2, rect.height() / 2)
            p.save()
            p.setClipPath(track)
            p.fillPath(fill, self.TRACK_FILL if enabled else QColor("#C9CDD6"))
            p.restore()

        # 进度条黑色薄描边
        p.setBrush(Qt.NoBrush)
        p.setPen(QPen(self.OUTLINE if enabled else QColor("#8A8A8A"), 1))
        p.drawPath(track)

        # 正圆手柄：白色填充 + 1px 黑色描边，最后画，保证轮廓完整
        handle = self._handle_rect()
        p.setBrush(QColor("#FFFFFF") if enabled else QColor("#F0F0F0"))
        p.setPen(QPen(self.OUTLINE if enabled else QColor("#8A8A8A"), 1))
        p.drawEllipse(handle)
        p.end()

    def mousePressEvent(self, event):
        if event.button() == Qt.LeftButton:
            pos = event.position()
            if not self._handle_rect().contains(pos):
                span = self.width() - self.HANDLE_D
                if span > 0:
                    value = QStyle.sliderValueFromPosition(
                        self.minimum(), self.maximum(),
                        int(pos.x() - self.HANDLE_D / 2), span)
                    self.setValue(value)
                event.accept()
                return
        super().mousePressEvent(event)
