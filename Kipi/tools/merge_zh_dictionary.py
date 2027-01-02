"""把分块译文合并进 KiPI 中文字典 kipi_zh.json。

用法：
    python merge_zh_dictionary.py <字典 json> <分块输入目录> <译文目录>

功能描述：
    1. 读取现有字典（{"_meta": {...}, "strings": {英文: 中文}}）；
    2. 逐个读取 <分块输入目录>/chunk_N.json 与 <译文目录>/zh_chunk_N.json，
       严格校验：键集合完全一致、{} 占位符数量一致、首尾空白一致、JSON 可解析且无 BOM；
    3. 只追加字典里还没有的键，不覆盖已有译文（避免后一轮覆盖前一轮的人工修订）；
    4. 更新 _meta（条目数、模板条目数、与原文相同的条目数、合并时间与来源），
       并把合并结果写回字典文件（UTF-8 无 BOM）。

任何一块校验失败都会中止合并并返回非零退出码，字典文件保持不变。
"""
from __future__ import annotations

import io
import json
import sys
import time
from pathlib import Path


def load_json(path: Path):
    """读取一个 JSON 文件，校验没有 BOM。"""
    raw = path.read_bytes()
    if raw[:3] == b"\xef\xbb\xbf":
        raise ValueError(f"{path} 含有 BOM，请去掉后重试")
    return json.loads(raw.decode("utf-8"))


def check_chunk(source: dict, translated: dict, name: str) -> tuple:
    """校验一个分块译文，返回（问题列表, 警告列表）；问题列表为空表示通过。

    功能描述：
        - 阻断项（返回的问题列表）：键集合不一致、译文不是字符串、译文与原文的 {} 占位符数量不一致、
          首尾空白不一致；
        - 警告项（返回的警告列表）：分块输入自带的 placeholders 元数据与原文实际的 {} 数量不一致。
          键文本才是唯一权威来源，元数据由提取脚本统计，可能因花括号转义等原因偏差，
          因此只提示不阻断；译文与原文的占位符一致性仍由阻断项保证。
    """
    problems = []
    warnings = []
    if set(source) != set(translated):
        missing = sorted(set(source) - set(translated))[:5]
        extra = sorted(set(translated) - set(source))[:5]
        problems.append(f"{name}: 键集合不一致，缺失 {missing}，多余 {extra}")
        return problems, warnings

    for key, meta in source.items():
        value = translated[key]
        if not isinstance(value, str):
            problems.append(f"{name}: 译文不是字符串：{key!r}")
            continue
        expected = meta.get("placeholders", 0)
        if key.count("{}") != expected:
            warnings.append(f"{name}: 原文占位符数量与元数据不一致（以键文本为准）：{key!r}")
        if value.count("{}") != key.count("{}"):
            problems.append(f"{name}: 占位符数量不一致：{key!r} -> {value!r}")
        if key[: len(key) - len(key.lstrip())] != value[: len(value) - len(value.lstrip())]:
            problems.append(f"{name}: 首部空白不一致：{key!r} -> {value!r}")
        if key[len(key.rstrip()):] != value[len(value.rstrip()):]:
            problems.append(f"{name}: 尾部空白不一致：{key!r} -> {value!r}")
    return problems, warnings


def main() -> int:
    """合并主流程。"""
    if len(sys.argv) < 4:
        print(__doc__)
        return 2

    dict_path = Path(sys.argv[1]).resolve()
    chunk_dir = Path(sys.argv[2]).resolve()
    zh_dir = Path(sys.argv[3]).resolve()

    dictionary = load_json(dict_path)
    strings = dictionary.setdefault("strings", {})
    before = len(strings)

    added = 0
    skipped = 0
    identical = 0
    problems: list = []
    warnings: list = []
    merged_chunks: list = []

    for source_path in sorted(chunk_dir.glob("chunk_*.json")):
        name = source_path.stem
        zh_path = zh_dir / f"zh_{name}.json"
        if not zh_path.is_file():
            print(f"[skip] 缺少译文文件：{zh_path.name}")
            continue

        source = load_json(source_path)
        translated = load_json(zh_path)
        issues, chunk_warnings = check_chunk(source, translated, name)
        warnings.extend(chunk_warnings)
        if issues:
            problems.extend(issues)
            continue

        for key, value in translated.items():
            if key in strings:
                skipped += 1
                continue
            strings[key] = value
            added += 1
            if value == key:
                identical += 1
        merged_chunks.append(zh_path.name)
        print(f"[ok] {name}: {len(translated)} 条")

    if problems:
        print("校验未通过，字典未改动：")
        for item in problems[:40]:
            print("  " + item)
        return 1

    if warnings:
        print(f"[警告] 分块输入的 placeholders 元数据有 {len(warnings)} 处与原文不符（以键文本为准，不影响合并）：")
        for item in warnings[:5]:
            print("  " + item)

    meta = dictionary.setdefault("_meta", {})
    meta["entries"] = len(strings)
    meta["patterns"] = sum(1 for key in strings if "{}" in key)
    meta["identical_to_source"] = sum(1 for key, value in strings.items() if key == value)
    meta["merged_at"] = time.strftime("%Y-%m-%d %H:%M:%S")
    history = meta.setdefault("merge_history", [])
    history.append({
        "merged_at": meta["merged_at"],
        "chunks": merged_chunks,
        "added": added,
        "skipped_existing": skipped,
    })

    text = json.dumps(dictionary, ensure_ascii=False, indent=1)
    dict_path.write_bytes(text.encode("utf-8"))

    print(f"合并完成：原有 {before} 条，新增 {added} 条（跳过已有 {skipped} 条），"
          f"现在共 {len(strings)} 条；模板 {meta['patterns']} 条；与原文相同 {meta['identical_to_source']} 条")
    print(f"已写回：{dict_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
