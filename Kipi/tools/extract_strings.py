"""从 KiPI 上游源码中提取「界面可见文案」，用于生成中文字典与统计翻译覆盖率。

用法：
    python extract_strings.py <KiPI 源码根> <输出 json>

功能描述：
    1. 用 AST 遍历 KiPI 的 GUI / 报告 / 启动器模块，收集所有字符串字面量；
    2. 按「所在调用」把字符串分成两类：
       - ui      ：作为参数出现在已知的界面设值调用里（setText / addItem / QLabel(...) 等），高置信度可见；
       - report  ：出现在 HTML/PDF 报告生成模块里的可见文本；
       - other   ：其余字符串（日志、键名、路径、docstring 等），不计入覆盖率分母；
    3. f-string 额外产出「模板」条目：把插值位置替换成 {}，并记录占位符个数，
       供运行时用正则匹配已格式化的文本；
    4. 输出每个字符串的出现次数、来源文件与行号，供翻译与覆盖率举证使用。

注意：本脚本只读源码，不修改任何上游文件。
"""

from __future__ import annotations

import ast
import json
import re
import sys
from pathlib import Path

# 目标模块（相对源码根）。GUI 面板 + 报告 + 启动器界面 + 材质/介质名称表（会显示在下拉框里）。
GUI_GLOBS = [
    "kipi/gui/*.py",
    "kipi/dc/gui/*.py",
    "kipi/ac/gui/*.py",
    "kipi/noise/gui/*.py",
    "kipi/tolerance/gui/*.py",
    "kipi/launcher/ui_*.py",
    "kipi/core/model/*.py",
]

REPORT_FILES = [
    "kipi/dc/report/html.py",
    "kipi/ac/html_report.py",
    "kipi/noise/html_report.py",
    "kipi/tolerance/report.py",
    "kipi/core/pdf.py",
    "kipi/gui/help.py",
    "kipi/gui/about.py",
]

# 明显不是「人读的文本」的特征：CSS/JS/PDF 语法、模板标记等。
CODE_MARKERS = (
    "function", "document.", "window.", "addEventListener", "var ", "const ",
    "%%EOF", " 0 R", "/Type", "/Name", ":root", "{" , "}", ";", "=>",
    "Plotly", "innerHTML", "querySelector", "@media", "px;", "rgb(",
)

# 报告文本必须像「人话」：至少两个含字母的词，且不含代码标记。
def looks_like_prose(text: str) -> bool:
    """判断一段字符串是否像给人看的文本（用于报告模块的粗筛）。"""
    stripped = text.strip()
    if len(stripped) < 3:
        return False
    if any(marker in stripped for marker in CODE_MARKERS):
        return False
    # 排除 PDF 对象/操作符残片（例如 " 0 R"、"00000 n "）
    if re.match(r"^[\d\s\.\-]+(obj|R|n|f|UF|Prev|>>)\b", stripped):
        return False
    words = [w for w in re.split(r"\s+", stripped) if w.strip()]
    lettered = [w for w in words if sum(ch.isalpha() for ch in w) >= 2]
    return len(lettered) >= 2


# GUI 模块里大量文案通过自定义辅助函数传入（例如 tip(...)、Row(label=...)），
# 不在 UI_CALLS 里，因此单独用「像界面文本」的规则再筛一遍。
# GUI 模块里只排除真正的 JS/CSS/PDF 语法标记；分号、花括号在正常句子里也会出现，不能当代码标记
GUI_CODE_MARKERS = (
    "function", "document.", "window.", "addEventListener", "innerHTML", "querySelector",
    "@media", "px;", "rgb(", "Plotly", "%%EOF", "/Type", ":root",
)

TECH_TOKENS = {
    "dc", "ac", "noise", "vrm", "ldo", "gnd", "pdn", "pi", "kv", "json", "yaml", "yml",
    "html", "pdf", "csv", "txt", "png", "svg", "ico", "gz", "zip", "utf8", "utf-8",
    "true", "false", "none", "null", "auto", "min", "max", "avg", "sum", "int", "float",
    "str", "dict", "list", "bool", "id", "uid", "pid", "url", "uri", "api", "key", "val",
}

def looks_like_gui_text(text: str) -> bool:
    """判断 GUI 模块里的一个字符串是否像界面可见文本（含单词标签）。"""
    stripped = text.strip()
    if len(stripped) < 2 or len(stripped) > 400:
        return False
    if "\n" in stripped and len(stripped) < 6:
        return False
    if not any(ch.isalpha() for ch in stripped):
        return False
    if any(marker in stripped for marker in GUI_CODE_MARKERS):
        return False
    if stripped.startswith(("/", "\\", "./", "../")):
        return False
    if "\\" in stripped and " " not in stripped:
        return False
    if stripped.endswith((".py", ".json", ".yml", ".yaml", ".html", ".svg", ".png", ".gz",
                          ".txt", ".csv", ".ico", ".qss", ".css", ".js")):
        return False
    # 含格式占位符的日志/模板串（%s、{name}、%(x)s）不是界面文案
    if re.search(r"%[-0-9.]*[sdfgex]|%\(|{[A-Za-z_][A-Za-z0-9_]*}", stripped):
        return False
    # 纯标识符（下划线、点号、连字符连接）大概率是键名
    if re.fullmatch(r"[A-Za-z_][A-Za-z0-9_.\-]*", stripped):
        if stripped.lower() in TECH_TOKENS or "_" in stripped or "." in stripped:
            return False
        # 全小写/全大写单词更像键名或技术缩写（AC、DC、VRM 等保留原文，不翻译）
        if stripped.islower() or stripped.isupper():
            return False
        # 驼峰标识符（TkDefaultFont、UnitSpinBox）是代码符号，不是界面文案
        if re.search(r"[a-z][A-Z]", stripped):
            return False
        return len(stripped) >= 3
    # 颜色码、命令行开关、配置键、HTML/XML 属性片段都不是界面文案
    if re.fullmatch(r"#[0-9a-fA-F]{3,8}", stripped):
        return False
    if re.fullmatch(r"--?[A-Za-z][\w\-]*", stripped):
        return False
    if re.fullmatch(r"[A-Za-z0-9_.\-]+(/[A-Za-z0-9_.\-]+)+", stripped):
        return False
    if '="' in stripped or stripped.endswith("=") or re.fullmatch(r"[A-Za-z]+=\S+", stripped):
        return False
    words = [w for w in re.split(r"\s+", stripped) if w.strip()]
    lettered = [w for w in words if sum(ch.isalpha() for ch in w) >= 2]
    return len(lettered) >= 1


def html_segments(text: str) -> list[str]:
    """把富文本（HTML）字符串切成标签之间的文本片段，用于逐段翻译。"""
    if "<" not in text or ">" not in text:
        return []
    parts = re.split(r"<[^>]+>", text)
    out = []
    for part in parts:
        segment = part.strip()
        if len(segment) >= 2 and any(ch.isalpha() for ch in segment):
            out.append(segment)
    return out


# 高置信度「界面设值」调用名（取函数名的最后一段）。
UI_CALLS = {
    "setText", "setWindowTitle", "setToolTip", "setStatusTip", "setPlaceholderText",
    "setWhatsThis", "setAccessibleName", "setAccessibleDescription",
    "addItem", "addItems", "addTab", "insertTab", "addAction", "addMenu", "insertMenu",
    "setTitle", "setHeaderLabels", "setHorizontalHeaderLabels", "setVerticalHeaderLabels",
    "setHeaderItem", "showMessage", "setFormat", "setSuffix", "setPrefix",
    "QLabel", "QPushButton", "QCheckBox", "QRadioButton", "QGroupBox", "QToolButton",
    "QCommandLinkButton", "QAction", "QMenu", "QTabWidget", "QDockWidget", "QDialog",
    "warning", "information", "critical", "question", "about", "setInformativeText",
    "setDetailedText", "setStandardButtons", "setButtonText", "setItemText",
    "setTabText", "addPermanentWidget", "setToolTipText",
}


def call_name(node: ast.AST) -> str:
    """取调用目标的最后一段名字（obj.method(...) -> method）。"""
    func = node.func if isinstance(node, ast.Call) else None
    if isinstance(func, ast.Name):
        return func.id
    if isinstance(func, ast.Attribute):
        return func.attr
    return ""


class Collector(ast.NodeVisitor):
    """收集字符串字面量及其上下文。"""

    def __init__(self, rel_path: str, bucket: str, out: dict) -> None:
        self.rel = rel_path
        self.bucket = bucket  # "gui" 或 "report"
        self.out = out
        self.call_stack: list[str] = []

    # ---- 记录入口 ----
    def _record(self, text: str, lineno: int, kind: str) -> None:
        if not text or not text.strip():
            return
        entry = self.out.setdefault(
            text,
            {"count": 0, "kind": kind, "files": {}, "placeholders": 0},
        )
        entry["count"] += 1
        entry["files"].setdefault(self.rel, []).append(lineno)
        if entry["kind"] != kind and kind == "ui":
            entry["kind"] = kind

    # ---- 跳过 docstring（模块/类/函数体的第一个字符串表达式）----
    def _skip_docstring(self, body: list) -> None:
        if (
            body
            and isinstance(body[0], ast.Expr)
            and isinstance(body[0].value, ast.Constant)
            and isinstance(body[0].value.value, str)
        ):
            body[0].value.value = ""  # 置空后 _record 会忽略

    def visit_Module(self, node: ast.Module) -> None:
        self._skip_docstring(node.body)
        self.generic_visit(node)

    def visit_ClassDef(self, node: ast.ClassDef) -> None:
        self._skip_docstring(node.body)
        self.generic_visit(node)

    def visit_FunctionDef(self, node: ast.FunctionDef) -> None:
        self._skip_docstring(node.body)
        self.generic_visit(node)

    def visit_AsyncFunctionDef(self, node: ast.AsyncFunctionDef) -> None:
        self._skip_docstring(node.body)
        self.generic_visit(node)

    def visit_Call(self, node: ast.Call) -> None:
        name = call_name(node)
        ui = name in UI_CALLS
        for arg in list(node.args) + [kw.value for kw in node.keywords]:
            self._visit_text_node(arg, ui)
        # 关键字名本身不是可见文案，跳过；继续遍历子节点以覆盖嵌套调用
        self.generic_visit(node)

    def _visit_text_node(self, node: ast.AST, ui: bool) -> None:
        if isinstance(node, ast.Constant) and isinstance(node.value, str):
            self._record(node.value, node.lineno, "ui" if ui else self._default_kind())
        elif isinstance(node, ast.JoinedStr):
            template, placeholders = joined_template(node)
            if template.strip():
                key = template
                entry = self.out.setdefault(
                    key,
                    {
                        "count": 0,
                        "kind": "pattern" if ui else self._default_kind(),
                        "files": {},
                        "placeholders": placeholders,
                    },
                )
                entry["count"] += 1
                entry["files"].setdefault(self.rel, []).append(node.lineno)
        elif isinstance(node, (ast.List, ast.Tuple, ast.Set)):
            for item in node.elts:
                self._visit_text_node(item, ui)
        elif isinstance(node, ast.Dict):
            for value in node.values:
                self._visit_text_node(value, ui)

    def _default_kind(self) -> str:
        return "report" if self.bucket == "report" else "gui_text"

    # 非调用上下文里的字符串（例如 self.title = "..."）也收集，标为 other/report
    def visit_Constant(self, node: ast.Constant) -> None:
        if isinstance(node.value, str):
            # 避免与 _visit_text_node 重复：只有不在 UI 调用参数里时才会走到这里
            self._record(node.value, node.lineno, self._default_kind())
        self.generic_visit(node)


def joined_template(node: ast.JoinedStr) -> tuple[str, int]:
    """把 f-string 转成模板文本（插值位置写 {}）并统计占位符个数。"""
    parts: list[str] = []
    placeholders = 0
    for value in node.values:
        if isinstance(value, ast.Constant) and isinstance(value.value, str):
            parts.append(value.value)
        elif isinstance(value, ast.FormattedValue):
            placeholders += 1
            parts.append("{}")
    return "".join(parts), placeholders


def is_probably_visible(text: str) -> bool:
    """粗筛：至少含一个字母、长度不过短、不是明显的路径/标识符/纯格式串。"""
    if len(text.strip()) < 2:
        return False
    if not any(ch.isalpha() for ch in text):
        return False
    stripped = text.strip()
    if stripped.startswith(("/", "\\", "./", "../")) or "\\" in stripped and " " not in stripped:
        return False
    if stripped.endswith((".py", ".json", ".yml", ".yaml", ".html", ".svg", ".png", ".gz")):
        return False
    if "\n" in stripped and len(stripped) < 4:
        return False
    # 纯标识符（无空格、无标点）大概率是键名/模块名
    if " " not in stripped and not any(ch in stripped for ch in ".,:;!?()[]%/&"):
        return False
    return True


def main() -> int:
    if len(sys.argv) < 3:
        print(__doc__)
        return 2

    root = Path(sys.argv[1]).resolve()
    out_path = Path(sys.argv[2]).resolve()

    files: list[tuple[Path, str]] = []
    for pattern in GUI_GLOBS:
        for path in sorted(root.glob(pattern)):
            files.append((path, "gui"))
    for rel in REPORT_FILES:
        path = root / rel
        if path.exists():
            files.append((path, "report"))

    collected: dict = {}
    parsed_files = 0
    for path, bucket in files:
        try:
            tree = ast.parse(path.read_text(encoding="utf-8", errors="replace"))
        except SyntaxError as exc:  # 上游文件不应有语法错误，报告但不中断
            print(f"[warn] 解析失败 {path}: {exc}")
            continue
        parsed_files += 1
        rel = path.relative_to(root).as_posix()
        Collector(rel, bucket, collected).visit(tree)

    visible = {}
    for text, meta in collected.items():
        kind = meta["kind"]
        if kind not in ("ui", "pattern", "report", "gui_text"):
            continue
        # 已知设值调用里的字符串原先用严格规则过滤，会把「Add」「Save」这类单词标签丢掉；
        # 这里放宽为「严格规则或界面文本规则任一通过即可」
        if kind in ("ui", "pattern") and not (is_probably_visible(text) or looks_like_gui_text(text)):
            continue
        # 报告模块里混入大量 CSS/JS/PDF 语法，只保留「像人话」的文本
        if kind == "report" and not looks_like_prose(text):
            continue
        # GUI 模块里不在已知设值调用中的字符串，用「像界面文本」的规则再筛一遍
        if kind == "gui_text" and not looks_like_gui_text(text):
            continue
        meta = dict(meta)
        if "<" in text and ">" in text:
            # 富文本提示整串不翻译，改为逐段翻译
            meta["kind"] = "html"
        visible[text] = meta

    # 富文本片段单独成条
    for text, meta in list(visible.items()):
        if meta["kind"] != "html":
            continue
        for segment in html_segments(text):
            if segment in visible:
                continue
            if not looks_like_gui_text(segment):
                continue
            visible[segment] = {
                "kind": "html_segment",
                "count": 1,
                "placeholders": 0,
                "files": meta["files"],
            }

    payload = {
        "source_root": str(root),
        "parsed_files": parsed_files,
        "total_strings": len(collected),
        "visible_count": len(visible),
        "by_kind": {
            kind: sum(1 for m in visible.values() if m["kind"] == kind)
            for kind in ("ui", "pattern", "report", "gui_text", "html", "html_segment")
        },
        "strings": {
            text: {
                "kind": meta["kind"],
                "count": meta["count"],
                "placeholders": meta["placeholders"],
                "files": meta["files"],
            }
            for text, meta in sorted(visible.items())
        },
    }

    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_text(json.dumps(payload, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"parsed_files={parsed_files} total_strings={len(collected)} visible={len(visible)}")
    print(f"by_kind={payload['by_kind']}")
    print(f"written={out_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
