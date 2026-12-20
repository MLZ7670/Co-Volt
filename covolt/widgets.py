"""自绘控件：卡片、Hero、开关、导航按钮。"""
from __future__ import annotations

import math

from PySide6.QtCore import (
    QEvent, QObject, QPoint, QPointF, QRect, QRectF, QSize, Qt, QTimer, Signal,
)
from PySide6.QtGui import (
    QColor, QFont, QFontMetrics, QGuiApplication, QIcon, QLinearGradient, QPainter,
    QPainterPath, QPen, QPixmap,
)
from PySide6.QtWidgets import (
    QAbstractButton, QAbstractItemView, QAbstractScrollArea, QAbstractSlider,
    QAbstractSpinBox, QApplication, QComboBox, QFrame, QGraphicsDropShadowEffect,
    QHBoxLayout, QLabel, QLineEdit, QMenu, QProxyStyle, QPushButton, QScrollBar,
    QSizePolicy, QStyle, QStyledItemDelegate, QStyleOptionViewItem, QVBoxLayout, QWidget,
)

from . import theme


class FullHintingGuard(QObject):
    """给所有被显示的窗口补回全 hinting。

    Qt 自带对话框（QMessageBox 等）内部会用新建的 QFont 覆盖标签字体，
    把 PreferFullHinting 丢回默认值，导致弹窗里重新开启次像素定位、
    笔画多的字被压成 1px，看起来比主界面细。这里在 Show 时统一补回。
    """

    def eventFilter(self, obj, event):
        if event.type() == QEvent.Show and isinstance(obj, QWidget):
            widgets = [obj]
            widgets.extend(obj.findChildren(QWidget))
            for w in widgets:
                font = w.font()
                if font.hintingPreference() != QFont.HintingPreference.PreferFullHinting:
                    font.setHintingPreference(QFont.HintingPreference.PreferFullHinting)
                    w.setFont(font)
        return False


class RoundedMenu(QMenu):
    """Win11 风格圆角菜单。

    QMenu 默认是不透明窗口，QSS 的 border-radius 只在内部画一圈圆角边框，
    窗口四角仍是方块。这里强制半透明 + 无边框，让圆角真正裁剪窗口；
    实测文字像素与原来完全一致（仍走 ClearType，不会变糊）。
    """

    def __init__(self, parent=None):
        super().__init__(parent)
        self.setAttribute(Qt.WA_TranslucentBackground, True)
        self.setWindowFlags(Qt.Popup | Qt.FramelessWindowHint | Qt.NoDropShadowWindowHint)
        self.setAttribute(Qt.WA_StyledBackground, True)



class UiProxyStyle(QProxyStyle):
    """统一 tooltip 悬浮延迟为 0.3 秒。"""

    def styleHint(self, hint, option=None, widget=None, returnData=None):
        if hint == QStyle.StyleHint.SH_ToolTip_WakeUpDelay:
            return 300
        if hint == QStyle.StyleHint.SH_ToolTip_FallAsleepDelay:
            return 150
        return super().styleHint(hint, option, widget, returnData)


class HoverTip(QWidget):
    """自绘圆角提示气泡：半透明窗口，圆角真正裁剪，不再出现直角。"""

    PAD = 10
    SHADOW = 5

    def __init__(self, parent=None):
        super().__init__(parent, Qt.ToolTip | Qt.FramelessWindowHint
                         | Qt.WindowStaysOnTopHint | Qt.NoDropShadowWindowHint)
        self.setAttribute(Qt.WA_TranslucentBackground, True)
        self.setAttribute(Qt.WA_ShowWithoutActivating, True)
        self.setAttribute(Qt.WA_TransparentForMouseEvents, True)
        self.setFont(theme.ui_font(9))
        self._text = ""

    def set_text(self, text: str):
        self._text = text or ""
        self.resize(self._calc_size())
        self.update()

    def _calc_size(self):
        fm = QFontMetrics(self.font())
        rect = fm.boundingRect(QRect(0, 0, 340, 2000), Qt.TextWordWrap, self._text)
        return QSize(rect.width() + 2 * (self.PAD + self.SHADOW),
                     rect.height() + 2 * (self.PAD + self.SHADOW) - 4)

    def paintEvent(self, event):
        p = QPainter(self)
        p.setRenderHint(QPainter.Antialiasing, True)
        body = QRectF(self.SHADOW, self.SHADOW, self.width() - 2 * self.SHADOW,
                      self.height() - 2 * self.SHADOW)
        p.setPen(Qt.NoPen)
        p.setBrush(QColor(15, 23, 42, 26))
        p.drawRoundedRect(body.translated(0, 1), 8, 8)
        p.setBrush(QColor("#FFFFFF"))
        p.setPen(QPen(QColor("#D6D6D6"), 1))
        p.drawRoundedRect(body, 8, 8)
        p.setPen(QColor(theme.TEXT))
        p.setFont(self.font())
        p.drawText(body.adjusted(self.PAD, self.PAD - 2, -self.PAD, -self.PAD + 2),
                   Qt.AlignLeft | Qt.AlignTop | Qt.TextWordWrap, self._text)


class HoverTipManager(QObject):
    """接管所有 tooltip：0.3 秒延迟 + 自绘圆角气泡。"""

    def __init__(self, app):
        super().__init__(app)
        self._tip = HoverTip()

    def eventFilter(self, obj, event):
        etype = event.type()
        if etype == QEvent.ToolTip:
            if isinstance(obj, QWidget):
                source = _tip_source(obj)
                text = source.toolTip() or _default_tip(source)
                if text:
                    pos = event.globalPos() if hasattr(event, "globalPos") else None
                    if pos is None:
                        from PySide6.QtGui import QCursor
                        pos = QCursor.pos()
                    self._show(text, pos)
            return True  # 始终拦截，避免系统方块 tooltip
        if etype in (QEvent.Leave, QEvent.Hide, QEvent.MouseButtonPress,
                     QEvent.Wheel, QEvent.KeyPress, QEvent.ApplicationDeactivate):
            self._tip.hide()
        return False

    def _show(self, text, pos):
        self._tip.set_text(text)
        screen = QGuiApplication.screenAt(pos) or QGuiApplication.primaryScreen()
        area = screen.availableGeometry()
        size = self._tip.size()
        x = pos.x() + 14
        y = pos.y() + 20
        if x + size.width() > area.right():
            x = area.right() - size.width() - 4
        if y + size.height() > area.bottom():
            y = pos.y() - size.height() - 12
        x = max(area.left() + 4, x)
        y = max(area.top() + 4, y)
        self._tip.move(x, y)
        self._tip.show()
        self._tip.raise_()


def _tip_source(widget):
    """悬浮在输入框内部的子控件（如 spin 的编辑框/箭头）上时，用父级输入框的说明。"""
    parent = widget.parent()
    if isinstance(widget, QLineEdit) and isinstance(parent, QAbstractSpinBox):
        return parent
    if isinstance(widget, QAbstractButton) and isinstance(parent, QAbstractSpinBox):
        return parent
    if not widget.toolTip() and isinstance(parent, QAbstractItemView):
        return parent
    return widget


def _default_tip(widget) -> str:
    """没有单独设置 tooltip 的输入控件给一句通用说明。"""
    if isinstance(widget, QAbstractSpinBox):
        return "可直接输入数值，也可用上下箭头微调；回车或点对应“应用”才写入硬件。"
    if isinstance(widget, QLineEdit):
        return "输入后回车，或点旁边的按钮生效。"
    if isinstance(widget, QComboBox):
        return "点击展开下拉选择；部分选项会影响下面可用的功能。"
    return ""


class Card(QFrame):
    """白色圆角卡片，标题在内部左上角，行采用左标签右数值。"""

    def __init__(self, title: str = "", parent=None, header_widget=None):
        super().__init__(parent)
        self.setObjectName("card")
        self.setAttribute(Qt.WA_StyledBackground, True)
        self._layout = QVBoxLayout(self)
        self._layout.setContentsMargins(16, 9, 16, 10)
        self._layout.setSpacing(3)
        if title:
            head = QHBoxLayout()
            head.setContentsMargins(0, 0, 0, 0)
            head.setSpacing(8)
            label = QLabel(title)
            label.setObjectName("cardTitle")
            label.setFixedHeight(24)
            head.addWidget(label)
            head.addStretch(1)
            if header_widget is not None:
                head.addWidget(header_widget)
            self._layout.addLayout(head)

    def body(self) -> QVBoxLayout:
        return self._layout

    def add_value_row(self, name: str, return_name: bool = False):
        row = QHBoxLayout()
        row.setContentsMargins(0, 0, 0, 0)
        row.setSpacing(8)
        label = QLabel(name)
        label.setObjectName("rowLabel")
        label.setFixedHeight(23)
        value = QLabel("--")
        value.setObjectName("rowValue")
        value.setFixedHeight(23)
        value.setAlignment(Qt.AlignRight | Qt.AlignVCenter)
        value.setSizePolicy(QSizePolicy.Expanding, QSizePolicy.Preferred)
        row.addWidget(label)
        row.addStretch(1)
        row.addWidget(value)
        self._layout.addLayout(row)
        if return_name:
            return label, value
        return value

    def add_widget(self, widget):
        self._layout.addWidget(widget)


class HeroCard(QWidget):
    """顶部蓝紫渐变信息卡。"""

    def __init__(self, parent=None):
        super().__init__(parent)
        self.setFixedHeight(140)
        self.title = "Co-Volt 调校面板"
        self.subtitle = ""
        self.header = "设备控制中心"
        self.logo = None        # QPixmap，品牌 logo
        self.logo_name = ""     # 品牌/子品牌显示名
        self.logo_is_light = False  # logo 是否浅色（需深底衬）

    @staticmethod
    def _logo_is_light(pix):
        """判断 logo 主体是否浅色（白色图形），用于选底衬颜色。"""
        img = pix.toImage()
        light = dark = 0
        for y in range(0, img.height(), max(1, img.height() // 30)):
            for x in range(0, img.width(), max(1, img.width() // 30)):
                c = img.pixelColor(x, y)
                if c.alpha() < 128:
                    continue
                if (c.red() + c.green() + c.blue()) / 3 > 210:
                    light += 1
                else:
                    dark += 1
        return light > dark and light > 0

    def set_content(self, title=None, subtitle=None, logo_path=None, logo_name=None):
        if title is not None:
            self.title = title
        if subtitle is not None:
            self.subtitle = subtitle
        if logo_path is not None:
            pix = QPixmap(logo_path)
            if not pix.isNull():
                # 源图已是 2x 高清 PNG（LANCZOS 放大、透明底），直接用原图绘制：
                # paintEvent 按 pixmap 像素算缩放，高 DPI 下采样源更精细、更清晰。
                # 不再运行时二次放大，避免 4x 过度放大浪费内存。
                self.logo = pix
                self.logo_is_light = self._logo_is_light(pix)
            else:
                self.logo = None
        if logo_name is not None:
            self.logo_name = logo_name
        self.update()

    def paintEvent(self, event):
        p = QPainter(self)
        p.setRenderHint(QPainter.Antialiasing, True)
        p.setRenderHint(QPainter.SmoothPixmapTransform, True)
        rect = QRectF(0, 0, self.width() - 1, self.height() - 1)
        path = QPainterPath()
        path.addRoundedRect(rect, 8, 8)
        grad = QLinearGradient(0, 0, self.width(), self.height())
        grad.setColorAt(0.0, QColor("#EAF2FB"))
        grad.setColorAt(1.0, QColor("#F7FAFF"))
        p.fillPath(path, grad)

        p.save()
        p.setClipPath(path)
        p.setBrush(QColor(0, 103, 192, 16))
        p.setPen(Qt.NoPen)
        p.drawEllipse(self.width() - 240, -90, 300, 300)
        p.drawEllipse(self.width() - 90, 60, 160, 160)
        p.restore()

        p.setPen(QPen(QColor("#D7E3F2"), 1))
        p.setBrush(Qt.NoBrush)
        p.drawPath(path)

        p.setPen(QColor("#6A7688"))
        p.setFont(theme.ui_font(9))
        p.drawText(24, 35, self.header)

        # 有 logo 时右侧预留空间，避免标题/副标题与放大的 logo 重叠
        reserve = 228 if self.logo is not None else 70
        p.setPen(QColor(theme.TEXT))
        p.setFont(theme.ui_font(21, QFont.Weight.Bold))
        fm = QFontMetrics(p.font())
        title = fm.elidedText(self.title, Qt.ElideRight, max(100, self.width() - reserve))
        p.drawText(22, 83, title)

        p.setPen(QColor("#5A6472"))
        p.setFont(theme.ui_font(10))
        fm = QFontMetrics(p.font())
        sub = fm.elidedText(self.subtitle, Qt.ElideRight, max(100, self.width() - reserve - 10))
        p.drawText(24, 110, sub)

        # 右侧：品牌 logo（视觉面积归一化 + 贴合底衬框，没有就画笔记本线稿）
        if self.logo is not None:
            box_w, box_h = 200, 112
            bx = self.width() - box_w - 14
            # 视觉面积归一化：让方形/超横 logo 的感知面积接近，避免有的撑满有的成细线
            pad, target_area = 7, 8600
            avail_w, avail_h = box_w - pad * 2, box_h - pad * 2
            area_scale = math.sqrt(target_area / (self.logo.width() * self.logo.height()))
            scale = min(area_scale, avail_w / self.logo.width(), avail_h / self.logo.height())
            w = max(1, int(self.logo.width() * scale))
            h = max(1, int(self.logo.height() * scale))
            # 底衬框高度贴合 logo：横标用扁框、方标用方框，每个都填满自己的框
            frame_h = max(40, min(box_h, h + pad * 2 + 6))
            by = (self.height() - frame_h) / 2
            p.setPen(Qt.NoPen)
            if self.logo_is_light:
                p.setBrush(QColor(45, 55, 70, 225))
            else:
                p.setBrush(QColor(255, 255, 255, 215))
            p.drawRoundedRect(QRectF(bx, by, box_w, frame_h), 10, 10)
            # 直接从原图绘制到目标区域（一次采样），避免先 scaled 再 drawPixmap 的二次缩放导致模糊
            p.drawPixmap(QRectF(bx + (box_w - w) / 2, by + (frame_h - h) / 2, w, h),
                         self.logo, QRectF(0, 0, self.logo.width(), self.logo.height()))
        else:
            p.setPen(QPen(QColor(120, 150, 190, 150), 2))
            lx, ly, lw, lh = self.width() - 92, 55, 52, 34
            p.drawRect(lx, ly, lw, lh)
            p.drawLine(lx - 8, ly + 40, lx + 60, ly + 40)
            p.drawLine(lx + 8, ly + 40, lx + 12, ly + lh)
            p.drawLine(lx + lw - 8, ly + lh, lx + lw - 4, ly + 40)


class Switch(QAbstractButton):
    """Windows 11 风格开关：文字在左，开关在右。"""

    def __init__(self, text: str = "", parent=None):
        super().__init__(parent)
        self.setText(text)
        self.setCheckable(True)
        self.setCursor(Qt.PointingHandCursor)
        self.setFixedHeight(28)
        self.setSizePolicy(QSizePolicy.Fixed, QSizePolicy.Fixed)
        self.setFont(theme.ui_font(10))
        self._text = text
        self.toggled.connect(lambda _: self.update())

    def setText(self, text):
        self._text = text
        super().setText(text)
        self.updateGeometry()

    def sizeHint(self):
        fm = QFontMetrics(self.font())
        return QSize(fm.horizontalAdvance(self._text) + 56, 28)

    def minimumSizeHint(self):
        return self.sizeHint()

    def paintEvent(self, event):
        p = QPainter(self)
        p.setRenderHint(QPainter.Antialiasing, True)
        w, h = self.width(), self.height()
        sw, sh = 36, 20
        x = w - sw
        y = (h - sh) // 2
        track = QColor(theme.ACCENT) if self.isChecked() else QColor(205, 209, 219)
        if not self.isEnabled():
            track = QColor(226, 228, 234)
        p.setPen(Qt.NoPen)
        p.setBrush(track)
        p.drawRoundedRect(QRectF(x, y, sw, sh), sh / 2, sh / 2)
        knob = sh - 6
        kx = x + sw - knob - 3 if self.isChecked() else x + 3
        p.setBrush(Qt.white)
        p.drawEllipse(QRectF(kx, y + 3, knob, knob))

        if self._text:
            p.setPen(QColor(theme.TEXT) if self.isEnabled() else QColor("#A6ABB5"))
            p.setFont(self.font())
            p.drawText(QRect(0, 0, max(0, w - sw - 10), h),
                       Qt.AlignLeft | Qt.AlignVCenter, self._text)


NAV_ICON_COLOR = "#5B6472"
NAV_ICON_ACTIVE = "#0067C0"


def _draw_nav_icon(p: QPainter, kind: str, color: QColor):
    """16x16 线性图标：扁平、细线、圆头，和 Win11 风格一致。"""
    p.setRenderHint(QPainter.Antialiasing, True)
    pen = QPen(color, 1.5)
    pen.setCapStyle(Qt.RoundCap)
    pen.setJoinStyle(Qt.RoundJoin)
    p.setPen(pen)
    p.setBrush(Qt.NoBrush)
    if kind == "overview":
        for x, y in ((2.6, 2.6), (9.4, 2.6), (2.6, 9.4), (9.4, 9.4)):
            p.drawRoundedRect(QRectF(x, y, 4.0, 4.0), 1.1, 1.1)
    elif kind == "chip":
        p.drawRoundedRect(QRectF(4.4, 4.4, 7.2, 7.2), 1.6, 1.6)
        for x in (6.6, 9.4):
            p.drawLine(QPointF(x, 2.2), QPointF(x, 4.4))
            p.drawLine(QPointF(x, 11.6), QPointF(x, 13.8))
        for y in (6.6, 9.4):
            p.drawLine(QPointF(2.2, y), QPointF(4.4, y))
            p.drawLine(QPointF(11.6, y), QPointF(13.8, y))
    elif kind == "volt":
        path = QPainterPath()
        path.moveTo(9.4, 2.0)
        path.lineTo(4.0, 8.8)
        path.lineTo(7.4, 8.8)
        path.lineTo(6.6, 14.0)
        path.lineTo(12.0, 7.2)
        path.lineTo(8.6, 7.2)
        path.closeSubpath()
        p.drawPath(path)
    elif kind == "power":
        p.drawArc(QRectF(2.4, 3.0, 11.2, 11.2), 20 * 16, 140 * 16)
        p.drawLine(QPointF(8.0, 9.4), QPointF(11.0, 5.6))
        p.setBrush(color)
        p.drawEllipse(QPointF(8.0, 9.4), 1.1, 1.1)
    elif kind == "vf":
        path = QPainterPath()
        path.moveTo(2.6, 12.6)
        path.cubicTo(5.2, 12.2, 6.4, 8.8, 8.2, 7.2)
        path.cubicTo(9.6, 6.0, 10.8, 4.6, 13.4, 3.8)
        p.drawPath(path)
        p.setBrush(color)
        p.drawEllipse(QPointF(4.7, 11.9), 1.0, 1.0)
        p.drawEllipse(QPointF(10.4, 5.9), 1.0, 1.0)
    elif kind == "glossary":
        for y in (4.2, 8.0, 11.8):
            p.setBrush(color)
            p.drawEllipse(QPointF(3.1, y), 0.8, 0.8)
            p.setBrush(Qt.NoBrush)
            p.drawLine(QPointF(5.6, y), QPointF(13.4, y))
    elif kind == "device":
        p.drawRoundedRect(QRectF(2.2, 3.2, 11.6, 7.6), 1.4, 1.4)
        p.drawLine(QPointF(8.0, 10.8), QPointF(8.0, 13.0))
        p.drawLine(QPointF(5.2, 13.2), QPointF(10.8, 13.2))
    elif kind == "hardware":
        p.drawLine(QPointF(2.4, 10.6), QPointF(6.2, 10.6))
        p.drawLine(QPointF(6.2, 10.6), QPointF(6.2, 5.6))
        p.drawLine(QPointF(6.2, 5.6), QPointF(9.6, 5.6))
        p.setBrush(color)
        p.drawEllipse(QPointF(11.4, 5.6), 1.6, 1.6)
        p.setBrush(Qt.NoBrush)
        p.drawLine(QPointF(2.4, 5.6), QPointF(3.6, 5.6))
    elif kind == "settings":
        for y, kx in ((4.2, 6.0), (8.0, 10.2), (11.8, 5.2)):
            p.drawLine(QPointF(2.6, y), QPointF(13.4, y))
            p.setBrush(color)
            p.drawEllipse(QPointF(kx, y), 1.2, 1.2)
            p.setBrush(Qt.NoBrush)


def nav_icon(kind: str, color: str) -> QIcon:
    icon = QIcon()
    for size in (16, 32, 48):
        pix = QPixmap(size, size)
        pix.fill(Qt.transparent)
        p = QPainter(pix)
        p.scale(size / 16.0, size / 16.0)
        _draw_nav_icon(p, kind, QColor(color))
        p.end()
        icon.addPixmap(pix)
    return icon


class NavButton(QPushButton):
    def __init__(self, icon_kind: str, text: str, parent=None):
        super().__init__("  " + text, parent)
        self._kind = icon_kind
        self.setObjectName("nav")
        self.setCheckable(True)
        self.setFixedHeight(40)
        self.setCursor(Qt.PointingHandCursor)
        self.setFont(theme.ui_font(10))
        self.setIconSize(QSize(16, 16))
        self.setIcon(nav_icon(self._kind, NAV_ICON_COLOR))
        self.toggled.connect(self._sync_icon)

    def _sync_icon(self, checked: bool):
        self.setIcon(nav_icon(self._kind, NAV_ICON_ACTIVE if checked else NAV_ICON_COLOR))


def button(text: str, secondary: bool = False) -> QPushButton:
    btn = QPushButton(text)
    if secondary:
        btn.setObjectName("secondary")
    effect = QGraphicsDropShadowEffect(btn)
    effect.setBlurRadius(8)
    effect.setOffset(0, 2)
    effect.setColor(QColor(15, 23, 42, 32 if secondary else 45))
    btn.setGraphicsEffect(effect)
    return btn


def tip_label(text: str) -> QLabel:
    label = QLabel(text)
    label.setObjectName("warnText")
    label.setWordWrap(True)
    return label


class WheelGuard(QObject):
    """拦截输入框/下拉框的滚轮事件，避免滚动页面时误改数值。

    事件转给最近的滚动区域，页面照常滚动。
    """

    def eventFilter(self, obj, event):
        # 滚动条本身要保留滚轮滚动，否则转发到 viewport 会被滚动区再次转回来形成递归
        if isinstance(obj, QScrollBar):
            return False
        if event.type() == QEvent.Wheel and isinstance(
                obj, (QAbstractSpinBox, QComboBox, QAbstractSlider)):
            area = obj.parentWidget()
            while area is not None and not isinstance(area, QAbstractScrollArea):
                area = area.parentWidget()
            if area is not None and area.viewport() is not None:
                QApplication.sendEvent(area.viewport(), event)
            return True
        return False


def install_wheel_guard(app) -> WheelGuard:
    guard = WheelGuard(app)
    app.installEventFilter(guard)
    return guard


def harden_wheel_focus(root):
    """输入框/下拉框只允许点击或 Tab 获得焦点，滚轮不再抢焦点并选中文本。"""
    for spin in root.findChildren(QAbstractSpinBox):
        spin.setFocusPolicy(Qt.StrongFocus)
    for combo in root.findChildren(QComboBox):
        combo.setFocusPolicy(Qt.StrongFocus)


class _FlatItemDelegate(QStyledItemDelegate):
    """下拉列表项：去掉系统焦点方框，只保留 QSS 的背景高亮。"""

    def paint(self, painter, option, index):
        option = QStyleOptionViewItem(option)
        option.state &= ~QStyle.StateFlag.State_HasFocus
        super().paint(painter, option, index)


class _ComboPopupAligner(QObject):
    """让下拉弹出层与输入框同宽、左对齐，并贴在输入框正下方。

    QSS 改了 drop-down 之后，Qt 会按“弹出菜单”方式把列表盖在输入框上，
    看起来像凸出来一截，这里在显示后重新摆放。
    """

    def __init__(self, combo):
        super().__init__(combo)
        self.combo = combo

    def eventFilter(self, obj, event):
        if event.type() == QEvent.Show:
            QTimer.singleShot(0, self.align)
        return False

    def align(self):
        combo = self.combo
        view = combo.view()
        popup = view.window() if view is not None else None
        if popup is None or popup is combo or not popup.isVisible():
            return
        # 列表在弹出层里有 QSS 内边距，按这个偏移反推，让白底列表紧贴输入框、不留缝隙
        offset = view.mapTo(popup, QPoint(0, 0))
        pos = combo.mapToGlobal(QPoint(0, 0))
        view_h = view.height()
        view_top = pos.y() + combo.height()
        screen = combo.screen()
        if screen is not None and view_top + view_h > screen.availableGeometry().bottom():
            view_top = pos.y() - view_h
        popup.setGeometry(pos.x() - offset.x(), view_top - offset.y(),
                          combo.width() + 2 * offset.x(), popup.height())


def polish_combo_popups(root):
    """下拉框弹出层去掉系统边框，让 QSS 的圆角 / 内边距 / 选中样式生效。"""
    for combo in root.findChildren(QComboBox):
        view = combo.view()
        if view is None:
            continue
        view.setItemDelegate(_FlatItemDelegate(view))
        window = view.window()
        if window is None or window is combo:
            continue
        window.setWindowFlags(Qt.Popup | Qt.FramelessWindowHint
                              | Qt.NoDropShadowWindowHint)
        window.setAttribute(Qt.WA_TranslucentBackground, True)
        # 容器自身不要再画边框，否则会和列表的边框叠成双线
        window.setObjectName("comboPopup")
        window.setStyleSheet(
            "QFrame#comboPopup { border: none; background: transparent; }")
        combo._popup_aligner = _ComboPopupAligner(combo)
        window.installEventFilter(combo._popup_aligner)
