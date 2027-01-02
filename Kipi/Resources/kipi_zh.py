"""KiPI 中文翻译层（运行时注入，不修改上游源码）。

用法：
    import kipi_zh
    kipi_zh.install()          # 面板启动前调用；headless 驱动按需调用 translate_text / translate_html_file

功能描述：
    KiPI 上游界面没有使用 Qt 的 tr()，因此无法用 .ts/.qm 翻译。这里改用「集中式文案表 + 运行时替换」：
      1. 文案表 kipi_zh.json 提供「英文原文 → 中文译文」；
      2. 对 Qt 的设值方法（setText / setWindowTitle / addItem / addTab / setToolTip / QMessageBox 等）打补丁，
         文本写入控件时立即翻译；
      3. 定时遍历全部控件，把构造时直接传入、没走设值方法的文本补译一遍；
      4. 报告 HTML 在打开或生成后按文本片段翻译；
      5. 记录未命中字典的可见文本，退出时写出覆盖率报告（用于举证，不谎称 100%）。

专用名词（KiPI、KiCad、ODB++、PDN、PySide6、SPICE、PARDISO、ParaView、VRM、LDO 等）保留原文，
其余英文给出中文表达。
"""

from __future__ import annotations

import json
import os
import re
import sys
from typing import Dict, List, Optional, Tuple

_HERE = os.path.dirname(os.path.abspath(__file__))
_DICT_PATH = os.path.join(_HERE, "kipi_zh.json")

# 精确匹配字典：英文原文 → 中文译文
_EXACT: Dict[str, str] = {}

# 模板匹配列表：(编译后的正则, 中文模板, 占位符个数)，按原文长度降序
_PATTERNS: List[Tuple[re.Pattern, str, int]] = []

# 统计信息（用于覆盖率举证）
_STATS = {
    "exact_hits": 0,
    "pattern_hits": 0,
    "title_hits": 0,
    "misses": 0,
    "dictionary_entries": 0,
    "pattern_entries": 0,
    "restored_case_variants": 0,
}

# 未命中的可见文本（去重，用于覆盖率报告）
_MISSED: set = set()

# 是否记录未命中（默认开启，报告路径由环境变量 KIPI_ZH_REPORT 指定）
_RECORD_MISSES = True

# 已安装标记，避免重复打补丁
_INSTALLED = False

# 明显不是「人读的文本」的特征：跳过纯路径、纯数字、纯符号等
_SKIP_RE = re.compile(r"^[\s\d\W_]+$", re.UNICODE)

# 窗口标题形态：上游 kipi/gui/main_window.py 的 _set_title 动态拼装
#   f"KiPI {版本} — {描述}" + (" (standalone)" | "")
# 描述可能是界面文案（"Power Integrity"），也可能是板文件名（"planes.kicad_pcb"）。
_TITLE_RE = re.compile(r"^(KiPI\s+\S+)\s+—\s+(.+?)(\s*\(standalone\))?$")

# 标题描述部分若是文件名或路径（无空格、带扩展名，或含路径分隔符/盘符），保留原文且不记入未命中
_TITLE_FILE_RE = re.compile(r"^[^\s]+\.[A-Za-z0-9_]{1,16}$")

# 判断是否已含中文（用于标题的重复补译保护）
_CJK_RE = re.compile(r"[\u4e00-\u9fff]")

# 连续 5 个以上英文单词：用于识别「整句英文为主」的文本（模板误伤与半译的判定）
_LONG_ENGLISH_RE = re.compile(r"(?:\b[A-Za-z][A-Za-z0-9'\-]*\b[\s,;:()]+){5,}")

# 多段文本分隔符：KiPI 的多处提示是「说明段 + 字段帮助段」用空行拼成的运行时串
_PARAGRAPH_SEP = "\n\n"


def load_dictionary(path: Optional[str] = None) -> None:
    """载入文案表。

    功能描述：读取 kipi_zh.json，把不含占位符的条目放进精确字典，把含 {} 的条目编译成正则模板；
    另外按 ``_meta.case_insensitive_variants`` 把「仅大小写不同、已在文件里去重」的变体补回内存，
    使界面文案与去重前完全一致（JSON 文件本身保持对 PowerShell 友好）。
    """
    global _EXACT, _PATTERNS
    path = path or _DICT_PATH
    if not os.path.exists(path):
        return

    with open(path, "r", encoding="utf-8") as handle:
        raw = json.load(handle)

    entries: Dict[str, str] = raw.get("strings", raw if isinstance(raw, dict) else {})
    exact: Dict[str, str] = {}
    patterns: List[Tuple[re.Pattern, str, int]] = []

    # 补回被去重的大小写变体：每条记录带自己的译文，避免改变界面上已显示过的文字
    restored = 0
    meta = raw.get("_meta") if isinstance(raw, dict) else None
    variants = meta.get("case_insensitive_variants") if isinstance(meta, dict) else None
    if isinstance(variants, list):
        for item in variants:
            if not isinstance(item, dict):
                continue
            key = item.get("dropped")
            value = item.get("value")
            if not isinstance(key, str) or not isinstance(value, str) or not key.strip():
                continue
            if key in entries:
                continue
            entries[key] = value
            restored += 1

    for english, chinese in entries.items():
        if not isinstance(english, str) or not isinstance(chinese, str):
            continue
        if not english.strip():
            continue
        count = english.count("{}")
        if count == 0:
            exact[english] = chinese
        else:
            regex = re.escape(english).replace(r"\{\}", "(.*?)")
            try:
                patterns.append((re.compile("^" + regex + "$", re.DOTALL), chinese, count))
            except re.error:
                continue

    patterns.sort(key=lambda item: len(item[0].pattern), reverse=True)
    _EXACT = exact
    _PATTERNS = patterns
    _STATS["dictionary_entries"] = len(exact)
    _STATS["pattern_entries"] = len(patterns)
    _STATS["restored_case_variants"] = restored


def looks_translatable(text: str) -> bool:
    """判断一段文本是否值得翻译（用于统计未命中，避免把路径、数字算进去）。"""
    if not text or len(text.strip()) < 2:
        return False
    if _SKIP_RE.match(text):
        return False
    # 至少含两个 ASCII 字母，才算英文界面文本
    return sum(1 for ch in text if "a" <= ch <= "z" or "A" <= ch <= "Z") >= 2


def translate_window_title(text: str) -> Optional[str]:
    """翻译 KiPI 主窗口标题。

    功能描述：上游用 ``f"KiPI {版本} — {描述}" + " (standalone)"`` 动态拼装标题，整串既不在精确字典里
    也匹配不到 ``{}`` 模板（描述是运行时填进去的）。这里按形态拆开处理：
      - 版本号（``KiPI 1.0.3``）原样保留；
      - 描述部分按字典翻译（``Power Integrity`` → ``电源完整性``）；若是板文件名或路径
        （如 ``planes.kicad_pcb``）保留原文，且不记入未命中；
      - ``" (standalone)"`` 后缀按字典翻译（→ ``" (独立)"``）。
    描述已含中文且没有 ``(standalone)`` 后缀时原样返回，保证定时补译重复执行安全。
    不符合该形态时返回 None，交给通用流程处理。
    """
    match = _TITLE_RE.match(text)
    if not match:
        return None

    prefix, description, suffix = match.group(1), match.group(2), match.group(3) or ""

    # 已经翻译过的标题：原样返回（幂等）
    if not suffix and _CJK_RE.search(description):
        return text

    if _TITLE_FILE_RE.match(description) or "\\" in description or "/" in description:
        # 板文件名 / 路径：不是界面文案，保留原文且不记未命中
        translated_desc = description
    else:
        hit = _EXACT.get(description)
        if hit is None:
            # 未命中的描述按普通文本翻译（会如实记入未命中集合）
            hit = translate_text(description, depth=1)
        translated_desc = hit if isinstance(hit, str) else description

    translated_suffix = ""
    if suffix:
        hit = _EXACT.get(suffix)
        if hit is None:
            hit = translate_text(suffix, depth=1)
        translated_suffix = hit if isinstance(hit, str) else suffix

    return "{0} — {1}{2}".format(prefix, translated_desc, translated_suffix)


def translate_text(text: Optional[str], depth: int = 2) -> Optional[str]:
    """翻译一段文本。

    功能描述：先精确匹配，再按窗口标题形态匹配，再按模板匹配（把 {} 位置的内容捕获后填回中文模板），
    模板捕获到的内容本身如果也是一句英文文案（例如日志「<阶段名> 完成，用时 {} 秒」里的阶段名），
    会在 ``depth`` 允许的层数内再翻译一次；仍然没有命中时，若文本是用空行分隔的多段提示，
    改为逐段翻译（见 :func:`_translate_paragraphs`）；都没有命中时原样返回并记入未命中集合。
    """
    if text is None or not isinstance(text, str) or not text.strip():
        return text

    hit = _EXACT.get(text)
    if hit is not None:
        _STATS["exact_hits"] += 1
        return hit

    # 窗口标题：上游动态拼装，整串不在字典里
    title = translate_window_title(text)
    if title is not None:
        _STATS["title_hits"] += 1
        return title

    # 富文本（HTML 提示、报告片段）：整串不在字典里，改为逐段翻译标签之间的文本
    if "<" in text and ">" in text:
        return translate_html_text(text)

    for pattern, chinese, _count in _PATTERNS:
        match = pattern.match(text)
        if match:
            _STATS["pattern_hits"] += 1
            groups = list(match.groups())
            result = chinese
            for value in groups:
                result = result.replace("{}", _translate_group(value, depth), 1)
            return result

    # 多段提示（说明段 + 字段帮助段，用空行拼成）：整串匹配不到时逐段翻译
    if _PARAGRAPH_SEP in text:
        joined = _translate_paragraphs(text, depth)
        if joined is not None:
            return joined

    if _RECORD_MISSES and looks_translatable(text):
        _STATS["misses"] += 1
        if len(_MISSED) < 5000:
            _MISSED.add(text)

    return text


def _translate_paragraphs(text: str, depth: int) -> Optional[str]:
    """逐段翻译用空行分隔的多段文本。

    功能描述：KiPI 的多处提示是「说明段 + 字段帮助段」在运行时用空行拼成的串，整串既不在精确字典里
    也匹配不到模板（过去会被过泛模板误伤成半中半英）。这里按空行切开逐段处理：
      - 已含中文的段原样保留，保证定时补译重复执行时幂等；
      - 英文段走一次完整匹配流程（精确 → 标题 → HTML → 模板）；
      - 若某段的结果「含中文但仍是整句英文」，判定为模板误伤，该段保持原文并记入未命中，
        避免产生半中半英串；
    任何一段被真正译出时返回拼接结果，全部未命中时返回 None，由调用方按普通未命中处理。
    """
    parts = text.split(_PARAGRAPH_SEP)
    if len(parts) < 2:
        return None

    changed = False
    out: List[str] = []
    for part in parts:
        if not part.strip() or _CJK_RE.search(part):
            out.append(part)
            continue
        translated = translate_text(part, max(depth - 1, 0))
        if not isinstance(translated, str) or translated == part:
            out.append(part)
            continue
        if _CJK_RE.search(translated) and _LONG_ENGLISH_RE.search(translated):
            # 模板误伤：只译了一个片段，整段仍是英文 → 保持原文并记入未命中
            if _RECORD_MISSES and looks_translatable(part):
                _STATS["misses"] += 1
                if len(_MISSED) < 5000:
                    _MISSED.add(part)
            out.append(part)
            continue
        out.append(translated)
        changed = True

    return _PARAGRAPH_SEP.join(out) if changed else None


def _translate_group(value: str, depth: int) -> str:
    """翻译模板捕获到的一段内容。

    功能描述：只在内容像一句短文案时才再翻译（长度不超过 120、不含路径分隔符与盘符），
    避免把文件名、网络名、路径当成文案；``depth`` 用尽时原样返回，防止无限递归。
    """
    if depth <= 0 or not isinstance(value, str):
        return value
    text = value.strip()
    if not text or len(text) > 120:
        return value
    if "\\" in text or "/" in text or re.match(r"^[A-Za-z]:", text):
        return value
    translated = translate_text(text, depth - 1)
    return translated if isinstance(translated, str) else value


def translate_html_text(html: str, segment_translator=None) -> str:
    """翻译一段 HTML 文本。

    功能描述：把 HTML 按标签切开，只翻译标签之间的文本片段，<script>/<style> 内容不动，
    保证报告结构与脚本不被破坏。``segment_translator`` 可替换片段翻译函数
    （日志面板用带「== 」前缀处理的版本），默认用普通的文本翻译。
    """
    translator = segment_translator or translate_text
    out: List[str] = []
    in_skip = False
    for part in re.split(r"(<[^>]+>)", html):
        if not part:
            continue
        if part.startswith("<"):
            lowered = part.lower()
            if lowered.startswith("<script") or lowered.startswith("<style"):
                in_skip = True
            elif lowered.startswith("</script") or lowered.startswith("</style"):
                in_skip = False
            out.append(part)
            continue
        if in_skip:
            out.append(part)
            continue
        out.append(_translate_html_segment(part, translator))
    return "".join(out)


def _translate_html_segment(segment: str, translator=translate_text) -> str:
    """翻译 HTML 的一个文本片段（保留首尾空白）。"""
    stripped = segment.strip()
    if not stripped:
        return segment
    leading = segment[: len(segment) - len(segment.lstrip())]
    trailing = segment[len(segment.rstrip()):]
    translated = translator(stripped)
    return leading + (translated if translated is not None else stripped) + trailing


def translate_log_text(text):
    """翻译一行运行日志。

    功能描述：KiPI 的日志面板会把以「== 」开头的行高亮显示，这类行整体匹配不到字典；
    这里先按整行翻译，未命中时去掉「== 」前缀再翻译并把前缀加回去。
    """
    if not isinstance(text, str):
        return text
    translated = translate_text(text)
    if translated != text:
        return translated
    for prefix in ("== ", "=="):
        if text.startswith(prefix) and len(text) > len(prefix):
            rest = text[len(prefix):]
            translated_rest = translate_text(rest)
            if translated_rest != rest:
                return prefix + translated_rest
    return text


def translate_log_html(html: str) -> str:
    """翻译一段日志 HTML（按标签之间的文本片段，片段用带「== 」前缀处理的日志翻译）。"""
    return translate_html_text(html, translate_log_text)


def translate_html_file(path: str) -> bool:
    """翻译一个 HTML 报告文件（原地写回）。

    功能描述：读取 → 按片段翻译 → 写回；失败时返回 False，不抛异常。
    """
    try:
        with open(path, "r", encoding="utf-8", errors="replace") as handle:
            html = handle.read()
        translated = translate_html_text(html)
        if translated != html:
            with open(path, "w", encoding="utf-8") as handle:
                handle.write(translated)
        return True
    except OSError:
        return False


def write_report(path: Optional[str] = None) -> None:
    """写出覆盖率报告。

    功能描述：把命中次数、字典规模与未命中文本写入 JSON，用于交付说明里如实给出覆盖率。
    """
    path = path or os.environ.get("KIPI_ZH_REPORT")
    if not path:
        return

    payload = {
        "dictionary_entries": _STATS["dictionary_entries"],
        "pattern_entries": _STATS["pattern_entries"],
        "restored_case_variants": _STATS["restored_case_variants"],
        "exact_hits": _STATS["exact_hits"],
        "pattern_hits": _STATS["pattern_hits"],
        "title_hits": _STATS["title_hits"],
        "misses": _STATS["misses"],
        "unique_missed": len(_MISSED),
        "missed_samples": sorted(_MISSED)[:500],
    }

    try:
        with open(path, "w", encoding="utf-8") as handle:
            json.dump(payload, handle, ensure_ascii=False, indent=1)
    except OSError:
        pass


def install(sweep_interval_ms: int = 700) -> None:
    """安装翻译层（打补丁 + 定时补译）。

    功能描述：在 KiPI 面板启动前调用。对 Qt 常用设值方法打补丁，并启动一个定时器遍历全部控件，
    把构造时直接传入的文本补译；同时尝试载入 Qt 自带的中文翻译（标准对话框按钮）。
    """
    global _INSTALLED
    if _INSTALLED:
        return
    _INSTALLED = True

    load_dictionary()

    try:
        from qtpy import QtCore, QtWidgets  # type: ignore
    except Exception:  # pragma: no cover - 没有 Qt 时翻译层退化为纯文本翻译
        return

    def _patch(cls, name: str, translator=translate_text) -> None:
        original = getattr(cls, name, None)
        if original is None:
            return

        def wrapper(self, *args, **kwargs):
            args = tuple(translator(a) if isinstance(a, str) else a for a in args)
            kwargs = {k: (translator(v) if isinstance(v, str) else v) for k, v in kwargs.items()}
            return original(self, *args, **kwargs)

        try:
            setattr(cls, name, wrapper)
        except (AttributeError, TypeError):
            pass

    for cls_name, methods in (
        ("QLabel", ("setText", "setToolTip", "setStatusTip", "setWhatsThis")),
        ("QAbstractButton", ("setText", "setToolTip", "setStatusTip")),
        ("QGroupBox", ("setTitle", "setToolTip")),
        ("QWidget", ("setWindowTitle", "setToolTip", "setStatusTip", "setWhatsThis")),
        ("QLineEdit", ("setPlaceholderText", "setToolTip")),
        ("QAction", ("setText", "setToolTip", "setStatusTip")),
        ("QMenu", ("setTitle",)),
        ("QComboBox", ("addItem", "setItemText")),
        ("QTabWidget", ("addTab", "insertTab", "setTabText")),
        ("QStatusBar", ("showMessage",)),
        ("QDockWidget", ("setWindowTitle",)),
        ("QTableWidget", ("setHorizontalHeaderLabels", "setVerticalHeaderLabels")),
        ("QTreeWidget", ("setHeaderLabels",)),
    ):
        cls = getattr(QtWidgets, cls_name, None)
        if cls is not None:
            for method in methods:
                _patch(cls, method)

    # 日志面板：KiPI 用 QPlainTextEdit.appendHtml 写运行日志，这里按内容形态分别翻译
    # （HTML 按标签之间的文本片段翻译，纯文本整段翻译），保证日志与界面其余部分一致。
    for cls_name, methods in (
        ("QPlainTextEdit", (("appendHtml", translate_log_html),
                            ("appendPlainText", translate_log_text),
                            ("insertPlainText", translate_log_text),
                            ("setPlainText", translate_log_text),
                            ("setHtml", translate_log_html))),
        ("QTextEdit", (("append", translate_log_html),
                       ("appendHtml", translate_log_html),
                       ("appendPlainText", translate_log_text),
                       ("insertPlainText", translate_log_text),
                       ("setPlainText", translate_log_text),
                       ("setHtml", translate_log_html))),
    ):
        cls = getattr(QtWidgets, cls_name, None)
        if cls is not None:
            for method, translator in methods:
                _patch(cls, method, translator)

    # QAction 在 QtGui 里
    try:
        from qtpy import QtGui  # type: ignore

        action_cls = getattr(QtGui, "QAction", None)
        if action_cls is not None:
            for method in ("setText", "setToolTip", "setStatusTip"):
                _patch(action_cls, method)
    except Exception:
        pass

    # 消息框静态方法：标题、正文、详细文本都翻译
    for name in ("warning", "information", "critical", "question", "about"):
        original = getattr(QtWidgets.QMessageBox, name, None)
        if original is None:
            continue

        def make(original_fn):
            def wrapper(*args, **kwargs):
                args = tuple(translate_text(a) if isinstance(a, str) else a for a in args)
                kwargs = {k: (translate_text(v) if isinstance(v, str) else v) for k, v in kwargs.items()}
                return original_fn(*args, **kwargs)

            return wrapper

        try:
            setattr(QtWidgets.QMessageBox, name, make(original))
        except (AttributeError, TypeError):
            pass

    # 打开报告时先翻译 HTML
    try:
        from qtpy import QtGui  # type: ignore

        services = getattr(QtGui, "QDesktopServices", None)
        if services is not None and hasattr(services, "openUrl"):
            original_open = services.openUrl

            def open_url(url):
                try:
                    local = url.toLocalFile() if hasattr(url, "toLocalFile") else str(url)
                    if local and local.lower().endswith(".html") and os.path.exists(local):
                        translate_html_file(local)
                except Exception:
                    pass
                return original_open(url)

            services.openUrl = staticmethod(open_url)
    except Exception:
        pass

    # Qt 自带翻译（标准按钮 Yes/No/OK/Cancel 等）
    try:
        from qtpy import QtCore, QtWidgets  # type: ignore

        app = QtWidgets.QApplication.instance()
        translator = QtCore.QTranslator()
        try:
            from qtpy.QtCore import QLibraryInfo  # type: ignore

            base = QLibraryInfo.path(QLibraryInfo.TranslationsPath)
        except Exception:
            base = ""
        if base and translator.load("qt_zh_CN", base):
            if app is not None:
                app.installTranslator(translator)
    except Exception:
        pass

    # 定时补译：覆盖构造时直接传入、没有走设值方法的文本
    timer = QtCore.QTimer()
    timer.setInterval(sweep_interval_ms)
    timer.timeout.connect(sweep_once)
    timer.start()
    _TIMERS.append(timer)


_TIMERS: List[object] = []


def sweep_once() -> None:
    """遍历全部控件，把可见文本补译一遍。

    功能描述：处理构造时直接传入的文本（QLabel("...") 之类）以及 Tab/下拉/表头等容器文本；
    只改写文本，不改结构；已翻译的中文不会再次命中英文字典，重复执行是安全的。
    """
    try:
        from qtpy import QtWidgets  # type: ignore
    except Exception:
        return

    app = QtWidgets.QApplication.instance()
    if app is None:
        return

    for widget in app.allWidgets():
        try:
            _sweep_widget(widget)
        except Exception:
            continue


def _translate_item(item) -> None:
    """补译一个条目对象（表格单元格 / 列表项 / 树节点）的文本与提示。"""
    for getter, setter in (("text", "setText"), ("toolTip", "setToolTip"), ("statusTip", "setStatusTip")):
        if not hasattr(item, getter) or not hasattr(item, setter):
            continue
        try:
            value = getattr(item, getter)()
        except Exception:
            continue
        if isinstance(value, str) and value:
            translated = translate_text(value)
            if translated != value:
                getattr(item, setter)(translated)


def _sweep_widget(widget) -> None:
    """补译单个控件。"""
    from qtpy import QtWidgets  # type: ignore

    for getter, setter in (
        ("text", "setText"),
        ("title", "setTitle"),
        ("windowTitle", "setWindowTitle"),
        ("toolTip", "setToolTip"),
        ("statusTip", "setStatusTip"),
        ("placeholderText", "setPlaceholderText"),
    ):
        if not hasattr(widget, getter) or not hasattr(widget, setter):
            continue
        value = getattr(widget, getter)()
        if isinstance(value, str) and value:
            translated = translate_text(value)
            if translated != value:
                getattr(widget, setter)(translated)

    if isinstance(widget, QtWidgets.QTabWidget):
        for index in range(widget.count()):
            value = widget.tabText(index)
            translated = translate_text(value)
            if translated != value:
                widget.setTabText(index, translated)

    if isinstance(widget, QtWidgets.QComboBox):
        for index in range(widget.count()):
            value = widget.itemText(index)
            translated = translate_text(value)
            if translated != value:
                widget.setItemText(index, translated)

    if isinstance(widget, QtWidgets.QTableWidget):
        for header in (widget.horizontalHeader(), widget.verticalHeader()):
            for index in range(header.count()):
                item = header.item(index) if hasattr(header, "item") else None
                if item is not None:
                    _translate_item(item)
        for row in range(widget.rowCount()):
            for column in range(widget.columnCount()):
                item = widget.item(row, column)
                if item is not None:
                    _translate_item(item)

    if isinstance(widget, QtWidgets.QListWidget):
        for index in range(widget.count()):
            item = widget.item(index)
            if item is not None:
                _translate_item(item)

    if isinstance(widget, QtWidgets.QTreeWidget):
        header_item = widget.headerItem()
        if header_item is not None:
            for index in range(header_item.columnCount()):
                value = header_item.text(index)
                translated = translate_text(value)
                if translated != value:
                    header_item.setText(index, translated)
        stack = [widget.topLevelItem(i) for i in range(widget.topLevelItemCount())]
        while stack:
            node = stack.pop()
            if node is None:
                continue
            for index in range(node.columnCount()):
                value = node.text(index)
                translated = translate_text(value)
                if translated != value:
                    node.setText(index, translated)
            for index in range(node.childCount()):
                stack.append(node.child(index))

    if isinstance(widget, QtWidgets.QPlainTextEdit):
        # 日志面板里已经写好的内容（补丁安装前写入的）逐行补译；
        # 记录并恢复滚动位置，避免补译把日志视图滚回顶部。
        try:
            text = widget.toPlainText()
        except Exception:
            text = ""
        if text:
            lines = text.split("\n")
            translated_lines = [translate_log_text(line) for line in lines]
            if translated_lines != lines:
                bar = widget.verticalScrollBar()
                position = bar.value() if bar is not None else 0
                widget.setPlainText("\n".join(translated_lines))
                if bar is not None:
                    bar.setValue(position)

    actions = getattr(widget, "actions", None)
    if callable(actions):
        for action in actions():
            for getter, setter in (("text", "setText"), ("toolTip", "setToolTip")):
                if not hasattr(action, getter) or not hasattr(action, setter):
                    continue
                value = getattr(action, getter)()
                if isinstance(value, str) and value:
                    translated = translate_text(value)
                    if translated != value:
                        getattr(action, setter)(translated)


def install_exit_hook() -> None:
    """注册退出时写出覆盖率报告。"""
    import atexit

    atexit.register(write_report)


if __name__ == "__main__":  # 手动自测：python kipi_zh.py "Some text"
    load_dictionary()
    for arg in sys.argv[1:]:
        print(repr(arg), "->", repr(translate_text(arg)))
    print("dictionary:", _STATS["dictionary_entries"], "patterns:", _STATS["pattern_entries"])
