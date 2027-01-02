#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""KiPI 文案表「过泛模板误伤」修复工具。

用法::

    python fix_zh_mis_hits.py --spec <修复清单.json> --report   # 只报告，不写文件
    python fix_zh_mis_hits.py --spec <修复清单.json> --apply    # 写回（UTF-8 无 BOM）

功能描述：
    文案表里过泛的模板（例如 ``{} on {}`` → ``{} 在 {} 上``）会把含 " on " 的未翻译英文长提示
    误伤成「半中半英」串；这些串含中文，会被旧口径算成「已译」，使覆盖率偏乐观。
    本工具按修复清单做两件事：
      1. 删除指定的过泛模板条目（``drop``）；
      2. 为被误伤的英文长提示补上真实中文译文（``add``，人工按上下文翻译）。
    写回时同步更新 ``_meta`` 的条目数 / 模板数 / 与原文相同数，并记录本次修复；
    写回后自检：不允许出现「仅大小写不同」的重复键（PowerShell ConvertFrom-Json 会报错），
    且新增条目必须逐条存在且译文一致。

修复清单格式::

    {
      "note": "说明",
      "drop": ["{} on {}", ...],
      "add":  [{"english": "英文原文", "chinese": "中文译文"}, ...]
    }
"""
from __future__ import annotations

import argparse
import json
import os
import sys
from collections import OrderedDict
from datetime import datetime
from typing import Dict, List, Tuple

# 默认文案表与修复清单（相对本脚本：<项目根>\src\DreamEda\Kipi\tools）
_HERE = os.path.dirname(os.path.abspath(__file__))
_PROJECT_ROOT = os.path.abspath(os.path.join(_HERE, "..", "..", "..", ".."))
DEFAULT_DICT = os.path.join(_PROJECT_ROOT, "src", "DreamEda", "Kipi", "Resources", "kipi_zh.json")
DEFAULT_SPEC = os.path.join(_PROJECT_ROOT, "参考", "_kipi_zh_fix", "new_entries.json")


def load_document(path: str) -> Tuple[dict, List[str]]:
    """读入文案表文档。

    功能描述：用 ``object_pairs_hook`` 保留键的原始顺序，并顺带找出「完全相同」的重复键
    （JSON 允许重复键，json.load 会静默保留后者，这里显式报告出来）。

    :param path: 文案表路径。
    :return: (文档, 完全重复键列表)。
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
    """取出 ``strings`` 映射（没有 ``strings`` 时把整个文档当作映射）。

    :param document: 文案表文档。
    :return: 英文原文 → 中文译文的有序映射。
    """
    strings = document.get("strings", document)
    if not isinstance(strings, dict):
        raise ValueError("文案表里没有可用的 strings 映射")
    return strings


def find_case_groups(strings: dict) -> Dict[str, List[str]]:
    """按 ``casefold`` 分组，返回「仅大小写不同」且成员多于一个的分组。

    :param strings: 英文原文 → 中文译文映射。
    :return: 归一化键 → 该组内的原始键列表（保持文件顺序）。
    """
    groups: "OrderedDict[str, List[str]]" = OrderedDict()
    for key in strings:
        groups.setdefault(key.casefold(), []).append(key)
    return OrderedDict((norm, keys) for norm, keys in groups.items() if len(keys) > 1)


def apply_spec(strings: "OrderedDict[str, str]", spec: dict) -> Tuple["OrderedDict[str, str]", dict]:
    """按修复清单生成新的字符串映射。

    功能描述：先删除 ``drop`` 里的过泛模板，再追加 ``add`` 里的新译文；
    新增键若已存在或与既有键「仅大小写不同」则报错（避免破坏去重约束）。

    :param strings: 原始字符串映射。
    :param spec: 修复清单。
    :return: (新的字符串映射, 统计信息)。
    """
    new_strings: "OrderedDict[str, str]" = OrderedDict(strings)
    dropped, missing, added, skipped = [], [], [], []

    for key in spec.get("drop", []):
        if key in new_strings:
            del new_strings[key]
            dropped.append(key)
        else:
            missing.append(key)

    existing_fold = {key.casefold(): key for key in new_strings}
    for item in spec.get("add", []):
        english = item.get("english")
        chinese = item.get("chinese")
        if not isinstance(english, str) or not isinstance(chinese, str) or not english.strip():
            raise ValueError("修复清单里的 add 条目必须同时给出 english 与 chinese")
        if english in new_strings:
            skipped.append(english)
            continue
        clash = existing_fold.get(english.casefold())
        if clash is not None and clash != english:
            raise ValueError("新增键与既有键仅大小写不同：{0!r} vs {1!r}".format(english, clash))
        new_strings[english] = chinese
        existing_fold[english.casefold()] = english
        added.append(english)

    stats = {
        "dropped": dropped,
        "missing": missing,
        "added": added,
        "skipped": skipped,
    }
    return new_strings, stats


def rebuild_document(document: dict, strings_new: "OrderedDict[str, str]", spec: dict, now: str) -> dict:
    """按修复结果重建文档。

    功能描述：只改 ``strings`` 与 ``_meta``，其余顶层字段原样保留；
    ``_meta`` 重新统计条目数 / 模板数 / 与原文相同数，并写入本次修复记录。

    :param document: 原文案表文档。
    :param strings_new: 修复后的字符串映射。
    :param spec: 修复清单（用于记录说明）。
    :param now: 本次修复时间字符串。
    :return: 重建后的文档。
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
            meta["mis_hit_fix"] = {
                "fixed_at": now,
                "note": spec.get("note", ""),
                "dropped": spec.get("drop", []),
                "added": len(spec.get("add", [])),
            }
            rebuilt["_meta"] = meta
        else:
            rebuilt[key] = value
    if "strings" not in rebuilt:
        rebuilt["strings"] = strings_new
    return rebuilt


def write_document(path: str, document: dict) -> None:
    """把文档写回磁盘（UTF-8 无 BOM、缩进 1、不转义非 ASCII、LF 换行）。

    :param path: 目标路径。
    :param document: 要写回的文档。
    """
    with open(path, "w", encoding="utf-8", newline="\n") as handle:
        json.dump(document, handle, ensure_ascii=False, indent=1)
        handle.write("\n")


def main(argv: List[str]) -> int:
    """命令行入口：报告或执行修复。

    :param argv: 命令行参数（不含程序名）。
    :return: 退出码；0 表示成功，1 表示自检失败。
    """
    parser = argparse.ArgumentParser(description="KiPI 文案表过泛模板误伤修复工具")
    parser.add_argument("--dict", dest="dict_path", default=DEFAULT_DICT, help="文案表路径")
    parser.add_argument("--spec", dest="spec_path", default=DEFAULT_SPEC, help="修复清单路径")
    parser.add_argument("--report", action="store_true", help="只报告不写文件（默认行为）")
    parser.add_argument("--apply", action="store_true", help="写回文件（默认只报告）")
    args = parser.parse_args(argv)
    if args.report and args.apply:
        parser.error("--report 与 --apply 不能同时使用")

    with open(args.spec_path, "r", encoding="utf-8") as handle:
        spec = json.load(handle)

    document, exact_duplicates = load_document(args.dict_path)
    strings = get_strings(document)
    groups_before = find_case_groups(strings)
    print("文案表：{0}".format(args.dict_path))
    print("修复清单：{0}".format(args.spec_path))
    print("修复前：条目 {0}；仅大小写不同的分组 {1}；完全重复键 {2}".format(
        len(strings), len(groups_before), len(exact_duplicates)))

    strings_new, stats = apply_spec(strings, spec)
    print("将删除模板 {0} 条：{1}".format(len(stats["dropped"]), stats["dropped"]))
    if stats["missing"]:
        print("清单里要求删除但表内不存在：{0}".format(stats["missing"]))
    print("将新增译文 {0} 条；已存在跳过 {1} 条".format(len(stats["added"]), len(stats["skipped"])))
    print("修复后：条目 {0}；模板 {1}".format(
        len(strings_new), sum(1 for k in strings_new if "{}" in k)))

    if not args.apply:
        print("（只报告，未写文件；加 --apply 执行修复）")
        return 0

    now = datetime.now().strftime("%Y-%m-%d %H:%M:%S")
    rebuilt = rebuild_document(document, strings_new, spec, now)
    write_document(args.dict_path, rebuilt)

    # 写回后自检
    check_doc, check_exact = load_document(args.dict_path)
    check_strings = get_strings(check_doc)
    remaining = find_case_groups(check_strings)
    print("已写回：条目 {0} → {1}；剩余大小写重复分组 {2}；完全重复键 {3}".format(
        len(strings), len(check_strings), len(remaining), len(check_exact)))
    bad = [item["english"] for item in spec.get("add", [])
           if check_strings.get(item["english"]) != item["chinese"]]
    if remaining or check_exact or bad:
        print("自检失败：重复键 {0}；新增条目缺失或译文不一致 {1}".format(remaining, bad), file=sys.stderr)
        return 1
    print("自检通过：无大小写重复键，新增译文逐条一致，PowerShell 的 ConvertFrom-Json 可安全读取该文件。")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
