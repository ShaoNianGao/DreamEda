"""提取 KiPI 源码里的日志文案（用于界面「日志」面板的中文化）。

用法：
    python extract_log_strings.py <KiPI 源码根> <输出 json> [现有字典 json]

功能描述：
    1. 用 ast 解析 KiPI 包内全部 .py 文件，找出所有日志调用
       （``log.info(...)`` / ``logger.warning(...)`` / ``self._log(...)`` 等）；
    2. 把第一个字符串参数还原成「模板」：
       - 普通字符串常量：原样；
       - f-string（JoinedStr）：把每个 {表达式} 换成 {}；
       - %-风格（"%s" / "%d" / "%.2f" 等）：把每个占位符换成 {}；
       - .format(...) 调用：把每个 {字段} 换成 {}；
    3. 过滤掉不含两个 ASCII 字母的文本、纯路径/纯数字，以及字面量过短（少于 4 个字母）的模板；
    4. 减去现有字典里已有的键，只输出还需要翻译的条目；
    5. 输出 {英文模板: {"kind": "log_text", "placeholders": n}}，供分块翻译与合并使用。

说明：模板里的 {} 与内置翻译层的模板匹配规则一致（按顺序捕获并回填到中文模板），
因此译文里的 {} 数量必须与原文一致。
"""
from __future__ import annotations

import ast
import json
import re
import sys
from pathlib import Path

LOG_METHODS = {"info", "debug", "warning", "warn", "error", "critical", "exception", "log", "_log"}
LOG_NAME_RE = re.compile(r"log", re.IGNORECASE)
PROGRESS_NAME_RE = re.compile(r"progress", re.IGNORECASE)
PERCENT_RE = re.compile(r"%[-+ #0]*[0-9*]*(?:\.[0-9*]+)?[diouxXeEfFgGcrsa%]")
BRACE_RE = re.compile(r"\{[^{}]*\}")
LETTER_RE = re.compile(r"[A-Za-z]")


def _call_name(node: ast.Call) -> str:
    """返回被调用函数的链式名字（小写），例如 'self.log.info'。"""
    parts = []
    func = node.func
    while isinstance(func, ast.Attribute):
        parts.append(func.attr)
        func = func.value
    if isinstance(func, ast.Name):
        parts.append(func.id)
    return ".".join(reversed(parts)).lower()


def _is_log_call(node: ast.Call) -> bool:
    """判断一个调用是否是日志调用。

    功能描述：接受三种形态——
      1. ``log.info(...)`` / ``logger.warning(...)``：方法名在日志方法集合里，且对象名含 log；
      2. ``self.log(...)`` / ``self._log(...)``：KiPI 主窗口自己的日志写入方法，
         方法名本身是 log / _log，对象名不要求含 log；
      3. ``progress.info(...)`` / ``progress.timed("...")``：KiPI 的进度对象，
         它的 info / warning / timed 等方法最终也写进同一个日志面板。
    """
    func = node.func
    if not isinstance(func, ast.Attribute):
        return False
    owner = func.value
    owner_name = owner.id if isinstance(owner, ast.Name) else getattr(owner, "attr", "")
    owner_name = owner_name if isinstance(owner_name, str) else ""

    if func.attr in {"log", "_log"}:
        return bool(node.args)
    if func.attr in {"timed", "stage", "message"}:
        return bool(node.args) and bool(PROGRESS_NAME_RE.search(owner_name))
    if func.attr not in LOG_METHODS:
        return False
    if LOG_NAME_RE.search(owner_name) or PROGRESS_NAME_RE.search(owner_name):
        return bool(node.args)
    return False


def _template_from_expr(node: ast.AST) -> str | None:
    """把日志调用的第一个参数还原成模板文本；无法还原时返回 None。"""
    if isinstance(node, ast.Constant) and isinstance(node.value, str):
        return node.value
    if isinstance(node, ast.JoinedStr):
        parts = []
        for value in node.values:
            if isinstance(value, ast.Constant) and isinstance(value.value, str):
                parts.append(value.value)
            elif isinstance(value, ast.FormattedValue):
                parts.append("{}")
            else:
                return None
        return "".join(parts)
    if isinstance(node, ast.Call) and isinstance(node.func, ast.Attribute) and node.func.attr == "format":
        inner = node.func.value
        if isinstance(inner, ast.Constant) and isinstance(inner.value, str):
            return BRACE_RE.sub("{}", inner.value)
    if isinstance(node, ast.BinOp) and isinstance(node.op, ast.Mod):
        left = node.left
        if isinstance(left, ast.Constant) and isinstance(left.value, str):
            return PERCENT_RE.sub("{}", left.value)
    return None


def _normalize(text: str) -> str | None:
    """规范化模板：把 %-风格与 {字段} 占位符统一成 {}，并过滤不适合翻译的文本。"""
    text = PERCENT_RE.sub("{}", text)
    text = BRACE_RE.sub("{}", text)
    text = text.replace("%%", "%")
    if len(LETTER_RE.findall(text)) < 4:
        return None
    if text.count("{}") > 6:
        return None
    return text


def collect(root: Path) -> dict:
    """遍历源码，收集全部日志模板。"""
    found: dict = {}
    for path in sorted(root.rglob("*.py")):
        try:
            tree = ast.parse(path.read_text(encoding="utf-8", errors="replace"))
        except SyntaxError:
            continue
        for node in ast.walk(tree):
            if not isinstance(node, ast.Call) or not _is_log_call(node):
                continue
            raw = _template_from_expr(node.args[0])
            if raw is None:
                continue
            template = _normalize(raw)
            if template is None:
                continue
            entry = found.setdefault(template, {"kind": "log_text", "placeholders": template.count("{}"), "files": set()})
            entry["files"].add(str(path.relative_to(root)).replace("\\", "/"))
    return found


def main() -> int:
    """主流程：提取 → 减去已有字典 → 写出 JSON。"""
    if len(sys.argv) < 3:
        print(__doc__)
        return 2

    root = Path(sys.argv[1]).resolve()
    out_path = Path(sys.argv[2]).resolve()
    existing: set = set()
    if len(sys.argv) > 3 and Path(sys.argv[3]).is_file():
        data = json.loads(Path(sys.argv[3]).read_text(encoding="utf-8"))
        existing = set(data.get("strings", data).keys())

    found = collect(root)
    result = {}
    for template, meta in found.items():
        if template in existing:
            continue
        result[template] = {
            "kind": meta["kind"],
            "placeholders": meta["placeholders"],
            "files": sorted(meta["files"])[:3],
        }

    out_path.write_text(json.dumps(result, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"日志模板共 {len(found)} 条，扣除字典已有 {len(found) - len(result)} 条，待翻译 {len(result)} 条")
    print(f"已写出：{out_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
