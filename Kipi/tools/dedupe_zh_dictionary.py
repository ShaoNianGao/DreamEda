#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""KiPI 中文文案表去重工具（只处理「仅大小写不同」的重复键）。

用法::

    python dedupe_zh_dictionary.py --report            # 只报告，不写文件
    python dedupe_zh_dictionary.py --apply             # 去重并写回（UTF-8 无 BOM）

功能描述：
    kipi_zh.json 的 ``strings`` 里存在若干「仅大小写不同」的键（例如 ``At (MHz)`` 与 ``at (MHz)``）。
    Python 的 json.load 允许它们共存，但 PowerShell 的 ``ConvertFrom-Json`` 按不区分大小写建表，
    遇到这类键会直接抛「字典包含重复的键」，导致任何用 PowerShell 消费该表的脚本报错。
    本工具把每一组合并成一条（保留语义正确的那一份），并把被去掉的变体连同它**原来的译文**
    记录到 ``_meta.case_insensitive_variants``（数组，元素为 ``{dropped, canonical, value}``）；
    运行时翻译层 kipi_zh 会按这份记录把被去掉的变体补回内存字典，因此界面文案与去重前完全一致，
    而 JSON 文件对 PowerShell 友好。

    说明：少数分组两侧译文并不相同（例如 ``noise margin`` 与 ``Noise margin``、``.ENDS`` 与 ``.ends``、
    ``[Y/n]`` 与 ``[y/N]``），所以变体必须连同自己的译文一起记录，不能简单映射到保留键的译文，
    否则会改变界面上已经显示过的文字。

保留规则（按优先级）：
    1. 在 KiPI 上游源码里出现次数更多的变体（更贴近真实界面用法）；
    2. 译文与原文不同（真正被翻译过）的变体优先于「译文与原文相同」的变体；
    3. 文件中先出现的变体（保证结果稳定可复现）。
"""

from __future__ import annotations

import argparse
import json
import os
import re
import sys
from collections import OrderedDict
from datetime import datetime
from typing import Dict, List, Tuple

# 默认文案表与上游源码根目录（相对本脚本：<项目根>\src\DreamEda\Kipi\tools）
_HERE = os.path.dirname(os.path.abspath(__file__))
_PROJECT_ROOT = os.path.abspath(os.path.join(_HERE, "..", "..", "..", ".."))
DEFAULT_DICT = os.path.join(_PROJECT_ROOT, "src", "DreamEda", "Kipi", "Resources", "kipi_zh.json")
DEFAULT_SOURCE_ROOT = os.path.join(_PROJECT_ROOT, "pubilsh", "kipi_env", "kipi")


def load_document(path: str) -> Tuple[dict, List[str]]:
    """读入文案表文档。

    功能描述：用 ``object_pairs_hook`` 保留键的原始顺序，并顺带找出「完全相同」的重复键
    （JSON 允许重复键，json.load 会静默保留后者，这里显式报告出来）。

    返回 (文档, 完全重复键列表)。
    """
    exact_duplicates: List[str] = []

    def hook(pairs):
        """按原始顺序构造有序字典，并记录重复出现的键。"""
        result = OrderedDict()
        for key, value in pairs:
            if key in result:
                exact_duplicates.append(key)
            result[key] = value
        return result

    with open(path, "r", encoding="utf-8") as handle:
        document = json.load(handle, object_pairs_hook=hook)
    return document, exact_duplicates


def get_strings(document: dict) -> "OrderedDict[str, str]":
    """取出 ``strings`` 映射（没有 ``strings`` 时把整个文档当作映射）。"""
    strings = document.get("strings", document)
    if not isinstance(strings, dict):
        raise ValueError("文案表里没有可用的 strings 映射")
    return strings


def find_case_groups(strings: dict) -> Dict[str, List[str]]:
    """按 ``casefold`` 分组，返回「仅大小写不同」且成员多于一个的分组。

    功能描述：键按 ``str.casefold()`` 归一后比较；同一组内成员顺序保持文件中的出现顺序。
    """
    groups: Dict[str, List[str]] = OrderedDict()
    for key in strings:
        groups.setdefault(key.casefold(), []).append(key)
    return OrderedDict((norm, keys) for norm, keys in groups.items() if len(keys) > 1)


def count_source_occurrences(keys: List[str], source_root: str) -> Dict[str, int]:
    """统计每个键在上游源码（.py 文件）里作为子串出现的次数。

    功能描述：用来判断哪个变体才是界面真正会显示的写法；源码目录不存在时全部返回 0，
    此时保留规则退化为「译文优先 + 文件顺序」。
    """
    counts = {key: 0 for key in keys}
    if not source_root or not os.path.isdir(source_root):
        return counts
    wanted = set(keys)
    for dirpath, _dirnames, filenames in os.walk(source_root):
        for filename in filenames:
            if not filename.endswith(".py"):
                continue
            try:
                with open(os.path.join(dirpath, filename), "r", encoding="utf-8", errors="replace") as handle:
                    text = handle.read()
            except OSError:
                continue
            for key in wanted:
                if key in text:
                    counts[key] += text.count(key)
    return counts


def choose_keeper(keys: List[str], strings: dict, occurrences: Dict[str, int]) -> Tuple[str, List[str], str]:
    """在一组仅大小写不同的键里选出要保留的那一个。

    功能描述：按「源码出现次数 → 是否真的被翻译 → 文件顺序」的优先级排序；
    返回 (保留键, 被去掉的键列表, 决策理由)。
    """
    order = {key: index for index, key in enumerate(keys)}

    def sort_key(key: str):
        """排序键：出现次数降序、已翻译优先、文件顺序升序。"""
        value = strings.get(key, "")
        translated = 0 if (isinstance(value, str) and value != key) else 1
        return (-occurrences.get(key, 0), translated, order[key])

    ranked = sorted(keys, key=sort_key)
    keeper = ranked[0]
    dropped = [key for key in keys if key != keeper]
    reasons = []
    if occurrences.get(keeper, 0) or any(occurrences.get(k, 0) for k in dropped):
        reasons.append("源码出现次数 {0} vs {1}".format(
            occurrences.get(keeper, 0), "/".join(str(occurrences.get(k, 0)) for k in dropped)))
    reasons.append("文件顺序第 {0} 位".format(order[keeper] + 1))
    return keeper, dropped, "；".join(reasons)


def rebuild_document(document: dict, strings_new: "OrderedDict[str, str]",
                     variants: List[dict], now: str) -> dict:
    """按去重结果重建文档。

    功能描述：只改 ``strings`` 与 ``_meta``，其余顶层字段原样保留；
    ``_meta`` 重新统计条目数 / 模板数 / 与原文相同数，并写入去重时间与变体记录。
    ``case_insensitive_variants`` 用**数组**而不是对象，避免同一组内的多个变体在
    PowerShell 里再次构成「仅大小写不同」的重复键。
    """
    rebuilt = OrderedDict()
    for key, value in document.items():
        if key == "strings":
            rebuilt["strings"] = strings_new
        elif key == "_meta" and isinstance(value, dict):
            meta = OrderedDict(value)
            meta["entries"] = len(strings_new)
            meta["patterns"] = sum(1 for k in strings_new if "{}" in k)
            meta["identical_to_source"] = sum(1 for k, v in strings_new.items() if v == k)
            meta["deduped_at"] = now
            meta["case_insensitive_variants"] = variants
            rebuilt["_meta"] = meta
        else:
            rebuilt[key] = value
    if "strings" not in rebuilt:
        rebuilt["strings"] = strings_new
    return rebuilt


def write_document(path: str, document: dict) -> None:
    """把文档写回磁盘（UTF-8 无 BOM、缩进 1、不转义非 ASCII）。"""
    with open(path, "w", encoding="utf-8", newline="\n") as handle:
        json.dump(document, handle, ensure_ascii=False, indent=1)
        handle.write("\n")


def main(argv: List[str]) -> int:
    """命令行入口：报告或执行去重。"""
    parser = argparse.ArgumentParser(description="KiPI 中文文案表去重工具")
    parser.add_argument("--dict", dest="dict_path", default=DEFAULT_DICT, help="文案表路径")
    parser.add_argument("--source-root", dest="source_root", default=DEFAULT_SOURCE_ROOT,
                        help="KiPI 上游源码根目录（用于统计各变体的出现次数）")
    parser.add_argument("--report", action="store_true", help="只报告不写文件（默认行为）")
    parser.add_argument("--apply", action="store_true", help="写回文件（默认只报告）")
    args = parser.parse_args(argv)
    if args.report and args.apply:
        parser.error("--report 与 --apply 不能同时使用")

    document, exact_duplicates = load_document(args.dict_path)
    strings = get_strings(document)
    groups = find_case_groups(strings)

    print("文案表：{0}".format(args.dict_path))
    print("条目总数：{0}；仅大小写不同的分组：{1}；完全相同的重复键：{2}".format(
        len(strings), len(groups), len(exact_duplicates)))
    for key in exact_duplicates:
        print("  [完全重复] {0}".format(repr(key)))

    all_keys = [key for keys in groups.values() for key in keys]
    occurrences = count_source_occurrences(all_keys, args.source_root)

    variants: List[dict] = []
    dropped_keys: List[str] = []
    for norm, keys in groups.items():
        keeper, dropped, reason = choose_keeper(keys, strings, occurrences)
        for key in dropped:
            dropped_keys.append(key)
            variants.append({
                "dropped": key,
                "canonical": keeper,
                "value": strings.get(key, ""),
            })
        print("分组 {0}".format(repr(norm)))
        for key in keys:
            mark = "保留" if key == keeper else "去掉"
            print("    [{0}] key={1} value={2} 源码出现={3}".format(
                mark, repr(key), repr(strings.get(key)), occurrences.get(key, 0)))
        print("    理由：{0}".format(reason))

    if not args.apply:
        print("（只报告，未写文件；加 --apply 执行去重）")
        return 0

    dropped_set = set(dropped_keys)
    strings_new = OrderedDict()
    for key, value in strings.items():
        if key in dropped_set:
            continue
        strings_new[key] = value

    now = datetime.now().strftime("%Y-%m-%d %H:%M:%S")
    rebuilt = rebuild_document(document, strings_new, variants, now)
    write_document(args.dict_path, rebuilt)

    # 写回后自检：不允许再出现仅大小写不同的重复键
    check_doc, check_exact = load_document(args.dict_path)
    check_strings = get_strings(check_doc)
    remaining = find_case_groups(check_strings)
    print("已写回：条目 {0} → {1}；剩余大小写重复分组 {2}；完全重复键 {3}".format(
        len(strings), len(check_strings), len(remaining), len(check_exact)))
    if remaining or check_exact:
        print("自检失败：仍存在重复键", file=sys.stderr)
        return 1
    print("自检通过：PowerShell 的 ConvertFrom-Json 可安全读取该文件。")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
