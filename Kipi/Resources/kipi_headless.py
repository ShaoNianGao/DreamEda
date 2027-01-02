#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""KiPI 无 GUI 驱动（headless driver）。

用法::

    python kipi_headless.py --cmd <命令> --args <JSON 字符串> --out <输出目录> [--session <id>]

每个命令把结果写到 ``<out>/<cmd>.json``（UTF-8，含 ok / message / data），
并在 stdout 打印一行 ``RESULT_JSON: {...}``（纯 ASCII 转义，避免控制台编码问题）。
不创建任何窗口，不调用 QApplication.exec()；仅在生成 PDF 报告时按需创建
offscreen 的 QGuiApplication（无窗口）。

命令：env / load_board / setup / run_dc / run_ac / run_noise / report

本文件由 Dream EDA 以嵌入资源方式内置，运行时释放到 ``<kipi_env>\\launcher\\``，
因此 KiPI 源码根目录按「启动文件同级目录的上一级」解析，不依赖用户机器上的任何路径。
"""
from __future__ import annotations

import argparse
import copy
import dataclasses
import importlib
import importlib.util
import json
import logging
import math
import os
import pickle
import re
import sys
import time
import traceback
from pathlib import Path


def _stage(tag: str) -> None:
    """可选诊断：把当前执行阶段追加到环境变量 KIPI_DRIVER_STAGE_FILE 指定的文件。

    功能描述：由 C# 侧在发起调用时设置该环境变量；未设置时什么也不做。
    每次调用把「模块导入完成 / 进入 main / 解析参数 / 开始执行命令」等阶段按时间顺序写进同一个文件，
    用于定位驱动卡死的位置；写文件失败不影响主流程。
    """
    path = os.environ.get("KIPI_DRIVER_STAGE_FILE")
    if not path:
        return
    try:
        with open(path, "a", encoding="utf-8") as fh:
            fh.write(f"{time.perf_counter():.3f} driver: {tag}\n")
    except Exception:  # noqa: BLE001 - 诊断失败不影响主流程
        pass


_stage("模块导入完成")


# ---- 运行环境准备（必须在导入 Qt / pyvista / matplotlib 之前）----------------
sys.dont_write_bytecode = True  # 不往只读上游源码目录与 launcher 目录写 __pycache__
os.environ["PYTHONDONTWRITEBYTECODE"] = "1"  # 对本进程再拉起的子进程同样生效
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
os.environ.setdefault("MPLBACKEND", "Agg")
os.environ.setdefault("PYVISTA_OFF_SCREEN", "true")
os.environ.setdefault("KIPI_HOST", "standalone")

HERE = Path(__file__).resolve().parent            # <kipi_env>\launcher
# 环境根目录：优先环境变量 KIPI_ENV_DIR，其次启动文件所在目录的上一级
ENV_DIR = Path(os.environ.get("KIPI_ENV_DIR") or HERE.parent).resolve()
KIPI_SRC_ENV = ENV_DIR / "kipi"                   # kipi_env\kipi\kipi\__init__.py
# 允许用 KIPI_SOURCE_ROOT 显式指定源码根（开发调试用）
KIPI_SRC_ENV = Path(os.environ.get("KIPI_SOURCE_ROOT") or KIPI_SRC_ENV).resolve()
DEFAULT_OUT = ENV_DIR / "work" / "results" / "default"
SESSION_RE = re.compile(r"^[A-Za-z0-9_.-]{1,64}$")

REQUIRED_MODULES = ("qtpy", "PySide6", "pyvista", "pyvistaqt", "numpy", "shapely", "scipy",
                    "triangle", "pyamg", "plotly", "matplotlib", "yaml")

_QT_APP = None   # 生成 PDF 时保活的 QGuiApplication（offscreen，无窗口）


class DriverError(Exception):
    """可预期的业务失败：message 是给调用方的中文原因，data 为可选诊断。"""

    def __init__(self, message: str, data=None):
        super().__init__(message)
        self.message = message
        self.data = data


# ---------------------------------------------------------------------------
# 路径与导入
# ---------------------------------------------------------------------------

def _kipi_source() -> Path:
    """定位 KiPI 源码根目录（其下有 kipi/__init__.py）。"""
    if (KIPI_SRC_ENV / "kipi" / "__init__.py").is_file():
        return KIPI_SRC_ENV
    return KIPI_SRC_ENV


def _bootstrap_kipi_path() -> Path:
    src = _kipi_source()
    if str(src) not in sys.path:
        sys.path.insert(0, str(src))
    return src


# ---------------------------------------------------------------------------
# 通用工具
# ---------------------------------------------------------------------------

def _safe_name(text: str) -> str:
    s = re.sub(r"[^A-Za-z0-9_.-]+", "_", str(text or "")).strip("._") or "unknown"
    return s[:80]


def _f(x, nd=None):
    """float 或 None（NaN/Inf 转 None，JSON 里不出现非法数字）。"""
    try:
        v = float(x)
    except (TypeError, ValueError):
        return None
    if not math.isfinite(v):
        return None
    return round(v, nd) if nd is not None else v


def _clean(obj):
    """把任意对象递归转成可 JSON 序列化的纯 Python 值。"""
    if obj is None or isinstance(obj, (bool, int, str)):
        return obj
    if isinstance(obj, float):
        return obj if math.isfinite(obj) else None
    if isinstance(obj, dict):
        return {str(k): _clean(v) for k, v in obj.items()}
    if isinstance(obj, (list, tuple, set, frozenset)):
        return [_clean(v) for v in obj]
    if isinstance(obj, Path):
        return str(obj)
    if isinstance(obj, (bytes, bytearray)):
        return f"<{len(obj)} bytes>"
    item = getattr(obj, "item", None)       # numpy 标量
    if callable(item):
        try:
            return _clean(item())
        except Exception:  # noqa: BLE001
            pass
    tolist = getattr(obj, "tolist", None)   # numpy 数组
    if callable(tolist):
        try:
            return _clean(tolist())
        except Exception:  # noqa: BLE001
            pass
    return str(obj)


def _make_progress():
    from kipi.core.progress import ProgressReporter

    class CollectProgress(ProgressReporter):
        def __init__(self):
            super().__init__()
            self.lines = []
            self.warnings = []

        def message(self, text, level=logging.INFO):
            tag = logging.getLevelName(level)
            self.lines.append(f"[{tag}] {text}")
            if level >= logging.WARNING:
                self.warnings.append(str(text))
            logging.getLogger("kipi").log(level, text)

    return CollectProgress()


def _setup_logging():
    root = logging.getLogger()
    if not any(getattr(h, "_kipi_driver", False) for h in root.handlers):
        h = logging.StreamHandler(sys.stderr)
        h.setFormatter(logging.Formatter("%(message)s"))
        h._kipi_driver = True   # type: ignore[attr-defined]
        root.addHandler(h)
    root.setLevel(logging.INFO)
    logging.getLogger("kipi").setLevel(logging.INFO)
    logging.getLogger("kipi").propagate = True


# ---------------------------------------------------------------------------
# 会话（<out>/sessions/<id>.pkl）
# ---------------------------------------------------------------------------

class Context:
    def __init__(self, out_dir: Path, session_id: str, cmd: str, session_dir: Path | None = None):
        self.out_dir = out_dir
        self.session_id = session_id
        self.cmd = cmd
        # 会话目录：默认放在输出目录下；显式指定时跨多次调用共享（板子与求解结果可复用）
        self.session_dir_override = session_dir

    @property
    def sessions_dir(self) -> Path:
        return self.session_dir_override or (self.out_dir / "sessions")

    @property
    def session_path(self) -> Path:
        return self.sessions_dir / f"{self.session_id}.pkl"

    @property
    def kipi_src(self) -> Path:
        return _kipi_source()


def _load_session(ctx: Context) -> dict:
    p = ctx.session_path
    if not p.is_file():
        return {}
    try:
        with open(p, "rb") as fh:
            data = pickle.load(fh)
    except Exception as e:  # noqa: BLE001
        raise DriverError(f"读取会话文件失败（{p}）：{type(e).__name__}: {e}")
    if not isinstance(data, dict):
        raise DriverError(f"会话文件格式不正确：{p}")
    return data


def _save_session(ctx: Context, session: dict):
    ctx.sessions_dir.mkdir(parents=True, exist_ok=True)
    tmp = ctx.session_path.with_suffix(".pkl.part")
    try:
        with open(tmp, "wb") as fh:
            pickle.dump(session, fh, protocol=pickle.HIGHEST_PROTOCOL)
        os.replace(tmp, ctx.session_path)
    except Exception as e:  # noqa: BLE001
        raise DriverError(f"保存会话文件失败（{ctx.session_path}）：{type(e).__name__}: {e}")
    finally:
        if tmp.exists():
            try:
                tmp.unlink()
            except OSError:
                pass


def _store_board(ctx: Context, session: dict, snap, board_path: Path):
    bp = str(board_path.resolve())
    if session.get("board_path") and session.get("board_path") != bp:
        # 换了板子：旧的求解结果不再对应当前板子
        for k in ("dc", "ac", "noise"):
            session.pop(k, None)
        session.pop("setup", None)
        session.pop("setup_path", None)
    session["snap"] = snap
    session["board_path"] = bp


def _store_setup(ctx: Context, session: dict, setup, setup_path):
    sp = str(Path(setup_path).resolve()) if setup_path else ""
    if sp and session.get("setup_path") and session.get("setup_path") != sp:
        for k in ("dc", "ac", "noise"):
            session.pop(k, None)
    session["setup"] = setup
    session["setup_path"] = sp


# ---------------------------------------------------------------------------
# 载入板 / 设置
# ---------------------------------------------------------------------------

def _load_snapshot(path_str, progress):
    if not path_str:
        raise DriverError("缺少参数 path：请提供板文件路径（.kipi.json.gz / .kicad_pcb / ODB++ / .hyp / .epro2）")
    p = Path(str(path_str)).expanduser()
    if not p.is_absolute():
        p = (Path.cwd() / p)
    if not p.exists():
        raise DriverError(f"板文件不存在：{p}")
    try:
        from kipi.sources import registry
    except Exception as e:  # noqa: BLE001
        raise DriverError(f"导入 kipi.sources.registry 失败：{type(e).__name__}: {e}")
    if registry.format_for(p) is None:
        fmt_names = "、".join(f.name for f in registry.FORMATS)
        raise DriverError(f"不支持的板文件格式：{p.name}（KiPI 可读：{fmt_names}）")
    try:
        snap = registry.open_board(p).load(progress=progress)
    except DriverError:
        raise
    except Exception as e:  # noqa: BLE001
        raise DriverError(f"载入板文件失败：{type(e).__name__}: {e}")
    if not getattr(snap, "file", ""):
        snap.file = str(p)
    if not getattr(snap, "project_dir", ""):
        snap.project_dir = str(p.parent)
    return snap, p


def _load_setup_file(setup_path):
    from kipi.dc.pi.model import PISetup
    p = Path(str(setup_path)).expanduser()
    if not p.is_absolute():
        p = (Path.cwd() / p)
    if not p.is_file():
        raise DriverError(f"设置文件不存在：{p}")
    try:
        return PISetup.load(p), p
    except Exception as e:  # noqa: BLE001
        raise DriverError(f"解析设置文件失败（{p.name}）：{type(e).__name__}: {e}")


def _setup_from_payload(payload):
    """setup 参数：None / 路径字符串 / 内联 dict。返回 (setup 或 None, 路径或 None)。"""
    raw = payload.get("setup")
    if raw in (None, ""):
        return None, None
    if isinstance(raw, dict):
        from kipi.dc.pi.model import PISetup
        try:
            return PISetup.from_dict(raw), None
        except Exception as e:  # noqa: BLE001
            raise DriverError(f"解析内联 setup 参数失败：{type(e).__name__}: {e}")
    if isinstance(raw, str):
        return _load_setup_file(raw)
    raise DriverError("参数 setup 必须是设置文件路径字符串或内联 JSON 对象")


def _setup_name_candidates(snap, bp: Path) -> list:
    """列出可用于查找同目录设置文件的板名（逐级去掉后缀）。

    功能描述：板文件可能是快照（planes.kipi.json.gz）、KiCad 文件（planes.kicad_pcb）等，
    而设置文件按「板名主干 + .kipi-setup.yml」命名，因此要把文件名、板内板名都试一遍，
    并逐级剥掉后缀，避免因为扩展名不同而找不到设置文件。
    """
    names = []
    for raw in (bp.name if str(bp) else "", str(getattr(snap, "board_name", "") or ""),
                str(getattr(snap, "file", "") or "")):
        if not raw:
            continue
        stem = Path(raw).name
        while stem:
            if stem not in names:
                names.append(stem)
            if "." not in stem:
                break
            stem = stem.rsplit(".", 1)[0]
    return names


def _find_setup_file(find_setup, snap, bp: Path, folder: str):
    """在板文件同目录里按候选板名查找设置文件。"""
    if not folder:
        return None
    for name in _setup_name_candidates(snap, bp):
        try:
            found = find_setup(name, folder)
        except Exception:  # noqa: BLE001 - 名称异常不应中断主流程
            found = None
        if found is not None:
            return found
    return None


def _resolve_board_setup(payload, ctx: Context, session: dict):
    """按参数或会话取 (snap, board_path, setup, setup_path)。"""
    board_arg = payload.get("path") or payload.get("board")
    if board_arg:
        prog = _make_progress()
        snap, bp = _load_snapshot(board_arg, prog)
    elif session.get("snap") is not None:
        snap = session["snap"]
        bp = Path(session.get("board_path") or "")
    else:
        raise DriverError("缺少板文件：请传 path（板文件路径），或先执行 load_board 建立会话")

    setup_obj, setup_path = _setup_from_payload(payload)
    setup_origin = "setup 参数" if setup_obj is not None else None
    if setup_obj is None:
        if board_arg and session.get("setup") is not None and not session.get("setup_path"):
            setup_obj = session["setup"]
            setup_origin = "会话"
        elif not board_arg and session.get("setup") is not None:
            setup_obj = session["setup"]
            setup_path = Path(session["setup_path"]) if session.get("setup_path") else None
            setup_origin = "会话"
        else:
            from kipi.dc.pi.model import PISetup, find_setup
            folder = str(bp.parent) if str(bp) else ""
            found = _find_setup_file(find_setup, snap, bp, folder)
            if found is not None:
                setup_obj, setup_path = _load_setup_file(found)
                setup_origin = f"自动发现同目录设置文件：{Path(found).name}"
            else:
                setup_obj = PISetup()
                setup_origin = "空设置（未找到同目录 .kipi-setup.yml）"
    if setup_path is not None and not isinstance(setup_path, Path):
        setup_path = Path(setup_path)
    return snap, bp, setup_obj, setup_path, setup_origin


# ---------------------------------------------------------------------------
# 概要提取
# ---------------------------------------------------------------------------

def _fmt_status(ok) -> str:
    return "PASS" if ok is True else ("FAIL" if ok is False else "未判定")


def _board_summary(snap, path: Path) -> dict:
    cu = list(snap.stackup.copper)
    xs, ys = [], []
    for poly in (snap.outline or []):
        for x, y in poly.outline:
            xs.append(float(x))
            ys.append(float(y))
    bbox = None
    if xs and ys:
        bbox = {"x_min": _f(min(xs), 6), "y_min": _f(min(ys), 6),
                "x_max": _f(max(xs), 6), "y_max": _f(max(ys), 6),
                "width_mm": _f(max(xs) - min(xs), 6), "height_mm": _f(max(ys) - min(ys), 6)}
    nets = [n.name for n in snap.nets if n.name]
    refs = [f.reference for f in snap.footprints]
    layers = [{"id": c.id, "name": c.name, "index": c.index,
               "thickness_mm": _f(c.thickness_mm, 6), "z_bottom_mm": _f(c.z_bottom_mm, 6)}
              for c in cu]
    return {
        "path": str(path.resolve()) if str(path) else "",
        "board_name": snap.board_name,
        "source": snap.source,
        "source_format": snap.source_format,
        "format_name": getattr(snap, "format_name", snap.source_format),
        "kicad_version": snap.kicad_version,
        "layer_count": len(cu),
        "layers": layers,
        "board_thickness_mm": _f(snap.stackup.board_thickness_mm, 6),
        "stackup_from_board": bool(snap.stackup.from_board),
        "dielectric_count": len(snap.stackup.dielectrics),
        "net_count": len(nets),
        "nets": nets,
        "footprint_count": len(refs),
        "footprints": refs,
        "pad_count": len(snap.pads),
        "track_count": len(snap.tracks),
        "via_count": len(snap.vias),
        "zone_count": len(snap.zones),
        "outline_count": len(snap.outline or []),
        "size": bbox,
        "assumed": list(snap.assumed or []),
    }


def _pin_dict(r):
    if r is None:
        return None
    return {"ref": r.ref, "net": r.net, "pins": list(r.pins)}


def _setup_summary(setup, setup_path, snap=None) -> dict:
    from kipi.ac.checks import default_ground, rail_nets, validate_ac
    from kipi.dc.pi.model import validate
    from kipi.noise.checks import validate_noise

    vrms = [{"name": v.name, "kind": v.kind, "voltage": _f(v.voltage),
             "output": _pin_dict(v.output), "input": _pin_dict(v.input),
             "ground": _pin_dict(v.ground), "sense": _pin_dict(v.sense),
             "ground_sense": _pin_dict(v.ground_sense),
             "bandwidth_khz": _f(v.bandwidth_khz), "efficiency": _f(v.efficiency),
             "quiescent_a": _f(v.quiescent_a), "current_limit_a": _f(v.current_limit_a),
             "load_line_mohm": _f(v.load_line_mohm),
             "phase_count": 1 + len(v.phases or [])} for v in setup.vrms]
    loads = [{"name": l.name, "current": _f(l.current),
              "supply": _pin_dict(l.supply), "ground": _pin_dict(l.ground),
              "groups": len(l.groups or [])} for l in setup.loads]
    links = [{"name": k.name, "side_a": _pin_dict(k.side_a), "side_b": _pin_dict(k.side_b),
              "resistance_ohm": _f(k.resistance), "esl_h": _f(k.esl_h),
              "is_diode": bool(getattr(k, "is_diode", False))} for k in setup.links]
    caps = [{"name": m.name, "capacitance_f": _f(m.capacitance_f), "esl_h": _f(m.esl_h),
             "esr_ohm": _f(m.esr_ohm), "refs": list(m.refs)} for m in setup.caps]
    probes = [{"name": p.name, "rail": _pin_dict(p.rail), "ground": _pin_dict(p.ground),
               "target_ohm": _f(p.target_ohm), "target_hz": _f(p.target_hz),
               "target_custom": bool(p.target_custom),
               "target_points": [[_f(f), _f(z)] for f, z in (p.target_points or [])],
               "step_a": _f(getattr(p, "step_a", None)),
               "slew_a_per_us": _f(getattr(p, "slew_a_per_us", None))}
              for p in setup.probes]
    aggressors = [{"name": a.name, "vrm": a.vrm, "topology": a.topology,
                   "fsw_hz": _f(a.fsw_hz), "rise_s": _f(a.rise_s), "fall_s": _f(a.fall_s),
                   "phases": [{"inductor": ph.inductor,
                               "inductance_h": _f(ph.inductance_h),
                               "switch_net": ph.switch_net,
                               "input_caps": list(ph.input_caps),
                               "output_caps": list(ph.output_caps)}
                              for ph in (a.phases or [])]}
                  for a in setup.aggressors]
    victims = [{"name": v.name, "net": v.net, "preset": v.preset,
                "driver": _pin_dict(v.driver), "receiver": _pin_dict(v.receiver),
                "driver_ohm": _f(v.driver_ohm), "receiver_ohm": _f(v.receiver_ohm),
                "receiver_pf": _f(v.receiver_pf), "logic_v": _f(v.logic_v),
                "noise_margin_v": _f(v.noise_margin_v)} for v in setup.victims]

    ac_cfg = _clean(dataclasses.asdict(setup.ac)) if dataclasses.is_dataclass(setup.ac) else {}
    noise_cfg = _clean(dataclasses.asdict(setup.noise)) if dataclasses.is_dataclass(setup.noise) else {}

    # 仿真目标推断（与 GUI 面板 combo 的默认行为一致）
    ac_rail = (ac_cfg.get("rail") or "").strip()
    ac_gnd = (ac_cfg.get("ground") or "").strip()
    vrm = next((v for v in setup.vrms if v.name == ac_rail), None)
    if vrm is None and not ac_rail and len(setup.vrms) == 1:
        vrm = setup.vrms[0]
        ac_rail = vrm.name
    if vrm is not None and not ac_gnd:
        ac_gnd = default_ground(vrm)

    noise_agg = (noise_cfg.get("aggressor") or "").strip()
    agg = next((a for a in setup.aggressors if a.name == noise_agg), None)
    if agg is None and not noise_agg and len(setup.aggressors) == 1:
        agg = setup.aggressors[0]
        noise_agg = agg.name

    dc_errors = []
    try:
        dc_errors = list(validate(setup))
    except Exception as e:  # noqa: BLE001
        dc_errors = [f"validate 异常：{type(e).__name__}: {e}"]
    ac_errors = []
    if ac_rail:
        try:
            ac_errors = list(validate_ac(setup, ac_rail, ac_gnd))
        except Exception as e:  # noqa: BLE001
            ac_errors = [f"validate_ac 异常：{type(e).__name__}: {e}"]
    else:
        ac_errors = ["未指定 AC 目标 rail（setup.ac.rail 为空）；可通过 run_ac 的参数 rail/ground 指定，或保证 setup 只有一个 VRM"]
    noise_errors = []
    if agg is not None:
        try:
            noise_errors = list(validate_noise(setup, snap, agg))
        except Exception as e:  # noqa: BLE001
            noise_errors = [f"validate_noise 异常：{type(e).__name__}: {e}"]
    else:
        noise_errors = ["未指定噪声分析 aggressor（setup.aggressors 为空或未设置 noise.aggressor）"]

    try:
        ac_rail_nets = sorted(rail_nets(setup, vrm, ac_gnd)) if vrm is not None else []
    except Exception:  # noqa: BLE001
        ac_rail_nets = []

    thermal = setup.thermal
    return {
        "setup_path": str(setup_path.resolve()) if setup_path else "",
        "vrms": vrms, "vrm_count": len(vrms),
        "loads": loads, "load_count": len(loads),
        "links": links, "link_count": len(links),
        "caps": caps, "cap_model_count": len(caps),
        "probes": probes, "probe_count": len(probes),
        "aggressors": aggressors, "aggressor_count": len(aggressors),
        "victims": victims, "victim_count": len(victims),
        "nets": list(setup.nets) if setup.nets is not None else None,
        "excluded_nets": list(setup.excluded_nets or []),
        "via_current_limit_a": _f(setup.via_current_limit_a),
        "report_format": getattr(setup, "report_format", "html"),
        "thermal": {"enabled": bool(thermal.enabled),
                    "ambient_c": _f(thermal.ambient_c),
                    "iterations": int(thermal.iterations or 0),
                    "airflow_m_s": _f(thermal.airflow_m_s)},
        "ac": ac_cfg,
        "noise": noise_cfg,
        "targets": {
            "dc": {"vrm_count": len(vrms), "load_count": len(loads),
                   "link_count": len(links), "net_scope": "全部（setup.nets 为 null）" if setup.nets is None else list(setup.nets)},
            "ac": {"rail": ac_rail, "ground": ac_gnd, "rail_nets": ac_rail_nets,
                   "f_start_hz": ac_cfg.get("f_start_hz"), "f_stop_hz": ac_cfg.get("f_stop_hz"),
                   "points_per_decade": ac_cfg.get("points_per_decade"),
                   "field_points_per_decade": ac_cfg.get("field_points_per_decade"),
                   "probe_count": len(probes)},
            "noise": {"aggressor": noise_agg,
                      "victim_selection": noise_cfg.get("victims"),
                      "board_model": noise_cfg.get("board_model"),
                      "scan": noise_cfg.get("scan")},
        },
        "validation": {"dc": dc_errors, "ac": ac_errors, "noise": noise_errors},
    }


def _dc_summary(tree, snap, setup) -> dict:
    names = {c.id: c.name for c in snap.stackup.copper}
    groups = []
    try:
        import numpy as np
    except Exception:  # noqa: BLE001
        np = None
    for gname, g in tree.groups.items():
        f = g.result.fields
        s = dict(f.summary)
        layer_j = {}
        try:
            mesh = g.result.mesh
            tl = np.asarray(mesh.tri_layer)
            jd = np.asarray(f.j_density)
            for lid in mesh.layers:
                sel = tl == lid
                if sel.any():
                    vals = jd[sel]
                    vals = vals[np.isfinite(vals)]
                    layer_j[names.get(lid, str(lid))] = _f(vals.max()) if len(vals) else None
        except Exception:  # noqa: BLE001
            layer_j = {}
        limit = setup.via_current_limit_a
        vias = sorted(f.vias, key=lambda vr: -(vr.current or 0.0))[:10]
        via_rows = [{"owner_id": vr.owner_id, "kind": vr.kind,
                     "x_mm": _f(vr.position[0], 4), "y_mm": _f(vr.position[1], 4),
                     "drill_mm": _f(vr.drill_mm, 4), "current_a": _f(vr.current, 6),
                     "power_w": _f(vr.power, 8),
                     "passed": (None if not limit else bool(vr.current <= limit))}
                    for vr in vias]
        series = [{"name": sr.name, "resistance_ohm": _f(sr.resistance, 8),
                   "current_a": _f(sr.current, 6), "power_w": _f(sr.power, 8)}
                  for sr in f.series]
        groups.append({
            "name": gname, "nets": list(g.nets), "kind": g.kind, "driver": g.driver,
            "iterations": g.iterations, "converged": bool(g.converged),
            "v_ref": _f(s.get("v_ref")), "v_min": _f(s.get("v_min")), "v_max": _f(s.get("v_max")),
            "max_drop_v": _f(s.get("max_drop")), "max_drop_mv": _f((s.get("max_drop") or 0) * 1e3, 6),
            "max_boost_v": _f(s.get("max_boost")),
            "j_max_a_per_mm2": _f(s.get("j_max")),
            "layer_j_max_a_per_mm2": layer_j,
            "power_copper_w": _f(s.get("power_copper"), 8),
            "power_vias_w": _f(s.get("power_barrels"), 8),
            "power_series_w": _f(s.get("power_series"), 8),
            "power_loss_w": _f(s.get("power_loss"), 8),
            "power_delivered_w": _f(s.get("power_delivered"), 8),
            "energy_balance_error": _f(s.get("energy_balance_error"), 10),
            "kcl_error": _f(s.get("kcl_error"), 10),
            "via_current_max_a": _f(s.get("via_current_max")),
            "source_current_total_a": _f(s.get("source_current_total")),
            "load_current_total_a": _f(s.get("load_current_total")),
            "live_fraction": _f(s.get("live_fraction"), 6),
            "triangle_count": int(getattr(g.result.mesh, "n_tris", 0) or 0),
            "top_vias": via_rows,
            "series_links": series,
        })

    loads = [{"name": l.name, "group": l.group, "current_a": _f(l.current),
              "nominal_v": _f(l.nominal), "v_supply_v": _f(l.v_supply),
              "v_supply_min_v": _f(l.v_supply_min), "v_ground_v": _f(l.v_ground),
              "v_effective_v": _f(l.v_effective), "v_worst_v": _f(l.v_worst),
              "drop_v": _f(l.drop, 8), "drop_mv": _f(l.drop * 1e3, 6),
              "drop_pct": _f(l.drop_pct, 6),
              "drop_worst_v": _f(l.drop_worst, 8), "drop_worst_mv": _f(l.drop_worst * 1e3, 6),
              "drop_worst_pct": _f(l.drop_worst_pct, 6),
              "tolerance": l.tolerance, "passed": l.passed, "verdict": l.verdict,
              "status": l.status or ""}
             for l in tree.loads]
    vrms = [{"name": v.name, "kind": v.kind, "group": v.group, "v_set": _f(v.v_set),
             "v_out_v": _f(v.v_out), "v_sense_v": _f(v.v_sense), "i_out_a": _f(v.i_out),
             "v_in_v": _f(v.v_in), "i_in_a": _f(v.i_in),
             "p_out_w": _f(v.p_out), "p_in_w": _f(v.p_in), "p_loss_w": _f(v.p_loss),
             "v_ground_v": _f(v.v_ground), "passed": v.passed, "regulation": v.regulation or "",
             "current_limit_a": _f(v.current_limit_a),
             "phases": [{"index": p.index, "v_out_v": _f(p.v_out), "i_out_a": _f(p.i_out),
                         "v_in_v": _f(p.v_in), "i_in_a": _f(p.i_in)} for p in (v.phases or [])]}
            for v in tree.vrms]

    judged = [l["passed"] for l in loads if l["passed"] is not None] + \
             [v["passed"] for v in vrms if v["passed"] is not None]
    overall = None if not judged else all(bool(x) for x in judged)

    thermal = None
    th = getattr(tree, "thermal", None)
    if th is not None:
        try:
            x, y, tmax = th.hottest()
            thermal = {"heat_w": _f(getattr(th, "heat_w", None)), "t_max_c": _f(tmax),
                       "t_max_x_mm": _f(x, 3), "t_max_y_mm": _f(y, 3),
                       "iterations": len(getattr(th, "history", []) or [])}
        except Exception as e:  # noqa: BLE001
            thermal = {"error": f"{type(e).__name__}: {e}"}

    return {
        "board": snap.board_name,
        "solve_s": _f(getattr(tree, "solve_s", None), 3),
        "group_count": len(groups), "groups": groups,
        "load_count": len(loads), "loads": loads,
        "vrm_count": len(vrms), "vrms": vrms,
        "overall_passed": overall, "overall_verdict": _fmt_status(overall),
        "loads_passed": sum(1 for l in loads if l["passed"] is True),
        "loads_failed": sum(1 for l in loads if l["passed"] is False),
        "loads_unjudged": sum(1 for l in loads if l["passed"] is None),
        "warnings": list(getattr(tree, "warnings", []) or []),
        "thermal": thermal,
    }


def _ac_summary(result, setup, rail, gnd) -> dict:
    import numpy as np
    freqs = np.asarray(result.freqs, dtype=float)
    curves = []
    for c in result.probes:
        mag = np.abs(c.z)
        i_max = int(np.argmax(mag))
        i_min = int(np.argmin(mag))
        worst_z, worst_f = c.worst(freqs)
        passed = c.passed(freqs)
        curves.append({
            "name": c.name,
            "max_z_ohm": _f(mag[i_max], 9), "f_at_max_hz": _f(freqs[i_max], 6),
            "max_z_mohm": _f(mag[i_max] * 1e3, 6),
            "min_z_ohm": _f(mag[i_min], 9), "f_at_min_hz": _f(freqs[i_min], 6),
            "z_at_f_start_ohm": _f(mag[0], 9), "z_at_f_stop_ohm": _f(mag[-1], 9),
            "worst_z_ohm": _f(worst_z, 9), "worst_z_mohm": _f(worst_z * 1e3, 6),
            "worst_f_hz": _f(worst_f, 6),
            "has_target": bool(c.has_target), "target_ohm": _f(c.target_ohm),
            "target_hz": _f(c.target_hz), "passed": passed,
        })
    judged = [c["passed"] for c in curves if c["passed"] is not None]
    overall = None if not judged else all(bool(x) for x in judged)
    st = result.stats
    stats = {"n_nodes": getattr(st, "n_nodes", None), "n_tris": getattr(st, "n_tris", None),
             "n_unknowns": getattr(st, "n_unknowns", None), "nnz": getattr(st, "nnz", None),
             "n_ports": getattr(st, "n_ports", None), "method": getattr(st, "method", ""),
             "times": _clean(getattr(st, "times", {}) or {})}
    return {
        "rail": result.rail, "vrm": rail, "rail_nets": list(result.rail_nets),
        "ground": result.ground, "ground_arg": gnd,
        "f_start_hz": _f(freqs[0]) if len(freqs) else None,
        "f_stop_hz": _f(freqs[-1]) if len(freqs) else None,
        "sweep_points": int(len(freqs)),
        "field_points": int(len(result.field_freqs)),
        "solve_s": _f(result.solve_s, 3),
        "plane_capacitance_f": _f(result.plane_capacitance_f, 12),
        "plane_capacitance_nf": _f(result.plane_capacitance_f * 1e9, 6),
        "caps": list(result.caps), "cap_count": len(result.caps),
        "missing_caps": list(result.missing_caps),
        "links": list(result.links),
        "bandwidth_hz": _f(getattr(result, "bandwidth_hz", None)),
        "load_line_ohm": _f(getattr(result, "load_line_ohm", None)),
        "probe_count": len(curves), "probes": curves,
        "overall_passed": overall, "overall_verdict": _fmt_status(overall),
        "stats": stats,
        "bias_note": getattr(result, "bias_note", "") or "",
        "warnings": list(getattr(result, "warnings", []) or []),
    }


def _noise_summary(result, setup, aggressor) -> dict:
    op = result.operating
    wf = result.waveforms
    loops = []
    for h in result.hot_loops:
        loops.append({"phase": getattr(h, "phase", None),
                      "loop_l_h": _f(getattr(h, "loop_l_h", None), 12),
                      "loop_l_nh": _f((getattr(h, "loop_l_h", 0) or 0) * 1e9, 6),
                      "package_l_h": _f(getattr(h, "package_l_h", None), 12),
                      "c_sw_f": _f(getattr(h, "c_sw_f", None), 15),
                      "coss_f": _f(getattr(h, "coss_f", None), 15),
                      "c_copper_f": _f(getattr(h, "c_copper_f", None), 15),
                      "r_loop_ohm": _f(getattr(h, "r_loop_ohm", None), 6),
                      "f_ring_hz": _f(getattr(h, "f_ring_hz", None)),
                      "zeta": _f(getattr(h, "zeta", None), 6),
                      "qrr_c": _f(getattr(h, "qrr_c", None), 12),
                      "traced": bool(getattr(h, "traced", False))})
    victims = []
    for v in result.victims:
        victims.append({
            "name": v.name, "net": v.net, "driver": v.driver, "receiver": v.receiver,
            "peak_v": _f(v.peak_v, 9), "peak_mv": _f(v.peak_v * 1e3, 6),
            "margin_v": _f(v.margin_v, 9), "margin_mv": _f(v.margin_v * 1e3, 6),
            "ratio": _f(v.ratio, 6), "passed": bool(v.passed), "dominant": v.dominant,
            "peak_by": {k: _f(x, 9) for k, x in (v.peak_by or {}).items()},
            "length_mm": _f(v.length_mm, 4), "coupled_mm": _f(v.coupled_mm, 4),
            "z0_ohm": _f(v.z0_ohm, 4), "solves": int(v.solves or 0),
            "scanned": bool(v.scanned),
            "states": [{"name": st.name, "level_v": _f(st.level_v), "threshold_v": _f(st.threshold_v),
                        "driver_ohm": _f(st.driver_ohm), "excursion_v": _f(st.excursion_v, 9),
                        "margin_v": _f(st.margin_v, 9),
                        "passed": bool(st.passed)} for st in (v.states or [])],
            "warnings": list(v.warnings or []),
        })
    emi_lines = []
    if result.emi is not None:
        try:
            emi_lines = list(result.emi.lines())
        except Exception:  # noqa: BLE001
            emi_lines = []
    judged = [v["passed"] for v in victims]
    overall = None if not judged else all(judged)
    return {
        "aggressor": result.aggressor, "vrm": result.vrm,
        "operating": {"topology": op.topology, "vin_v": _f(op.vin), "vout_v": _f(op.vout),
                      "iout_a": _f(op.iout), "iin_a": _f(op.iin), "duty": _f(op.duty),
                      "efficiency": _f(op.efficiency), "phases": op.phases,
                      "notes": list(op.notes or [])},
        "waveforms": {"harmonics": int(wf.harmonics),
                      "f_max_hz": _f(getattr(wf, "f_max_hz", None)),
                      "ripple_a": [_f(x) for x in (wf.ripple_a or [])]},
        "hot_loops": loops,
        "board_note": result.board_note or "",
        "victim_count": len(victims), "victims": victims,
        "victims_passed": sum(1 for v in victims if v["passed"]),
        "victims_failed": sum(1 for v in victims if not v["passed"]),
        "overall_passed": overall, "overall_verdict": _fmt_status(overall),
        "scan_count": len(result.scan or []),
        "emi_lines": emi_lines[:20],
        "summary_lines": list(result.summary_lines())[:60],
        "warnings": list(result.warnings or []),
    }


# ---------------------------------------------------------------------------
# 命令实现
# ---------------------------------------------------------------------------

def cmd_env(payload, ctx: Context):
    src = _bootstrap_kipi_path()
    modules = {}
    for m in REQUIRED_MODULES:
        ok = importlib.util.find_spec(m) is not None
        ver = None
        if ok:
            try:
                mod = importlib.import_module(m)
                ver = getattr(mod, "__version__", None)
                if ver is None:
                    ver = getattr(mod, "__version_info__", None)
                ver = str(ver) if ver is not None else None
            except Exception as e:  # noqa: BLE001
                modules[m] = {"available": True, "import_ok": False,
                              "error": f"{type(e).__name__}: {e}"}
                continue
        modules[m] = {"available": ok, "version": ver}
    imports = {}
    for name in ("kipi", "kipi.core", "kipi.dc", "kipi.ac", "kipi.noise",
                 "kipi.sources.registry", "kipi.dc.pi.model", "kipi.dc.pi.tree",
                 "kipi.dc.report.html", "kipi.dc.viz.results",
                 "kipi.ac.solver", "kipi.ac.html_report",
                 "kipi.noise.solver", "kipi.noise.html_report"):
        try:
            mod = importlib.import_module(name)
            imports[name] = {"ok": True, "file": getattr(mod, "__file__", None)}
        except Exception as e:  # noqa: BLE001
            imports[name] = {"ok": False, "error": f"{type(e).__name__}: {e}"}
    kipi_version = None
    try:
        kipi_version = importlib.import_module("kipi").__version__
    except Exception:  # noqa: BLE001
        pass
    env_py = ENV_DIR / "python" / "python.exe"
    running_expected = bool(env_py.is_file() and
                            Path(sys.executable).resolve() == env_py.resolve())
    missing_mods = [m for m, v in modules.items() if not v.get("available")]
    bad_imports = [k for k, v in imports.items() if not v.get("ok")]
    core_ok = all(imports.get(k, {}).get("ok") for k in
                  ("kipi.core", "kipi.dc", "kipi.ac", "kipi.noise"))
    ok = not missing_mods and not bad_imports and core_ok
    data = {
        "python": sys.version.split()[0], "python_full": sys.version.replace("\n", " "),
        "executable": sys.executable,
        "expected_python": str(env_py), "running_expected_python": running_expected,
        "platform": sys.platform,
        "kipi_version": kipi_version,
        "kipi_source_path": str(src) if src else None,
        "kipi_source_exists": bool(src and (src / "kipi" / "__init__.py").is_file()),
        "modules": modules, "missing_modules": missing_mods,
        "imports": imports, "failed_imports": bad_imports,
        "qt_qpa_platform": os.environ.get("QT_QPA_PLATFORM"),
    }
    if ok:
        msg = f"环境自检通过：Python {data['python']}，KiPI {kipi_version}，依赖齐全，kipi.core/dc/ac/noise 均可导入"
    else:
        parts = []
        if missing_mods:
            parts.append("缺少依赖：" + ", ".join(missing_mods))
        if bad_imports:
            parts.append("导入失败：" + ", ".join(bad_imports))
        msg = "环境自检未通过：" + ("；".join(parts) if parts else "未知原因")
    return ok, msg, data


def cmd_load_board(payload, ctx: Context):
    prog = _make_progress()
    snap, bp = _load_snapshot(payload.get("path") or payload.get("board"), prog)
    summary = _board_summary(snap, bp)
    session = _load_session(ctx)
    _store_board(ctx, session, snap, bp)
    _save_session(ctx, session)
    data = dict(summary)
    data["session"] = ctx.session_id
    data["session_file"] = str(ctx.session_path.resolve())
    data["load_log_lines"] = len(prog.lines)
    data["warnings"] = prog.warnings
    msg = (f"载入板文件成功：{snap.board_name}，{summary['layer_count']} 层铜，"
           f"{summary['net_count']} 个网络，{summary['footprint_count']} 个器件，"
           f"{summary['pad_count']} 个焊盘")
    return True, msg, data


def cmd_setup(payload, ctx: Context):
    setup_path = payload.get("path") or payload.get("setup") or payload.get("setup_path")
    snap = None
    session = _load_session(ctx)
    board_arg = payload.get("board")
    if board_arg:
        prog = _make_progress()
        snap, bp = _load_snapshot(board_arg, prog)
        _store_board(ctx, session, snap, bp)
    elif session.get("snap") is not None:
        snap = session["snap"]
    if setup_path:
        setup, sp = _load_setup_file(setup_path)
        _store_setup(ctx, session, setup, sp)
    else:
        raw = payload.get("setup_dict") or payload.get("setup_obj")
        if isinstance(raw, dict):
            from kipi.dc.pi.model import PISetup
            try:
                setup, sp = PISetup.from_dict(raw), None
            except Exception as e:  # noqa: BLE001
                raise DriverError(f"解析内联 setup 失败：{type(e).__name__}: {e}")
            _store_setup(ctx, session, setup, None)
        elif session.get("setup") is not None:
            setup, sp = session["setup"], (Path(session["setup_path"]) if session.get("setup_path") else None)
        else:
            raise DriverError("缺少参数 path：请提供 .kipi-setup.yml（或 .kipi-setup.json）设置文件路径")
    summary = _setup_summary(setup, sp, snap)
    _save_session(ctx, session)
    data = dict(summary)
    data["session"] = ctx.session_id
    data["session_file"] = str(ctx.session_path.resolve())
    t = summary["targets"]
    msg = (f"设置解析成功：{summary['vrm_count']} 个 VRM，{summary['load_count']} 个负载，"
           f"{summary['link_count']} 个串联连接，{summary['cap_model_count']} 个电容模型，"
           f"{summary['probe_count']} 个 AC 探针，{summary['aggressor_count']} 个噪声干扰源；"
           f"AC 目标 {t['ac']['rail'] or '（未指定）'}/{t['ac']['ground'] or '（未指定）'}，"
           f"噪声干扰源 {t['noise']['aggressor'] or '（未指定）'}")
    return True, msg, data


def cmd_run_dc(payload, ctx: Context):
    session = _load_session(ctx)
    snap, bp, setup, sp, origin = _resolve_board_setup(payload, ctx, session)
    from kipi.core.mesh.mesher import MeshError
    from kipi.dc.pi.tree import solve_tree
    from kipi.dc.solver import SolveError

    prog = _make_progress()
    setup_run = copy.deepcopy(setup)
    # include_thermal=true 时强制开启电热协同仿真（覆盖设置文件里的 thermal.enabled）
    if payload.get("include_thermal") is True:
        try:
            setup_run.thermal.enabled = True
        except Exception as e:  # noqa: BLE001
            raise DriverError(f"无法开启电热协同仿真：{type(e).__name__}: {e}")
    _store_board(ctx, session, snap, bp)
    _store_setup(ctx, session, setup, sp)
    try:
        if setup_run.thermal.enabled:
            from kipi.dc.thermal.cosim import solve_electrothermal
            tree = solve_electrothermal(snap, setup_run, setup_run.thermal, prog)
        else:
            tree = solve_tree(snap, setup_run, prog)
    except (SolveError, MeshError) as e:
        hint = ""
        if origin.startswith("空设置"):
            hint = "；当前用的是空设置（未找到同目录 .kipi-setup.yml），请用 setup 参数指定设置文件，或在板文件同目录放置同名设置文件"
        raise DriverError(f"DC 求解失败（设置或网格问题）：{e}{hint}",
                          data={"warnings": prog.warnings, "log_tail": prog.lines[-30:],
                                "setup_origin": origin})
    except DriverError:
        raise
    except Exception as e:  # noqa: BLE001
        raise DriverError(f"DC 求解异常：{type(e).__name__}: {e}",
                          data={"warnings": prog.warnings, "log_tail": prog.lines[-30:],
                                "traceback": traceback.format_exc()[-3000:]})
    tree.solved_setup = setup_run
    session["dc"] = {"tree": tree, "setup": setup_run,
                     "board_path": str(bp), "setup_path": str(sp) if sp else ""}
    _save_session(ctx, session)

    data = _dc_summary(tree, snap, setup_run)
    data["setup_origin"] = origin
    data["setup_path"] = str(sp.resolve()) if sp else ""
    data["session"] = ctx.session_id
    data["session_file"] = str(ctx.session_path.resolve())
    data["solver"] = "solve_electrothermal（热协同）" if setup_run.thermal.enabled else "solve_tree"
    data["solve_log_tail"] = prog.lines[-40:]
    data["solve_warnings"] = prog.warnings
    worst = max((l["drop_worst_mv"] or 0.0) for l in data["loads"]) if data["loads"] else 0.0
    jmax = max((g["j_max_a_per_mm2"] or 0.0) for g in data["groups"]) if data["groups"] else 0.0
    msg = (f"DC 电源树求解完成：{data['group_count']} 个网络组，{data['vrm_count']} 个 VRM，"
           f"{data['load_count']} 个负载（{data['loads_passed']} 通过 / {data['loads_failed']} 失败 / "
           f"{data['loads_unjudged']} 未判定），最大压降 {worst:.4f} mV，峰值电流密度 {jmax:.3f} A/mm²，"
           f"耗时 {data['solve_s']:.2f} s")
    return True, msg, data


def cmd_run_ac(payload, ctx: Context):
    session = _load_session(ctx)
    snap, bp, setup, sp, origin = _resolve_board_setup(payload, ctx, session)
    from kipi.ac.checks import default_ground, validate_ac
    from kipi.ac.solver import ACError, solve_ac
    from kipi.core.mesh.mesher import MeshError
    from kipi.dc.solver import SolveError

    setup_run = copy.deepcopy(setup)
    # 扫频参数覆盖：f_start / f_stop（Hz）与 points（每十倍频程点数）
    sweep_overrides = {}
    for key, attr, cast in (("f_start", "f_start_hz", float),
                            ("f_stop", "f_stop_hz", float),
                            ("points", "points_per_decade", int),
                            ("points_per_decade", "points_per_decade", int)):
        raw = payload.get(key)
        if raw in (None, ""):
            continue
        try:
            value = cast(raw)
        except (TypeError, ValueError):
            raise DriverError(f"参数 {key} 不是有效数字：{raw!r}")
        try:
            setattr(setup_run.ac, attr, value)
        except Exception as e:  # noqa: BLE001
            raise DriverError(f"无法把参数 {key} 写入 AC 设置（{attr}）：{type(e).__name__}: {e}")
        sweep_overrides[attr] = value
    rail = (payload.get("rail") or payload.get("vrm") or setup_run.ac.rail or "").strip()
    if not rail and len(setup_run.vrms) == 1:
        rail = setup_run.vrms[0].name
    if not rail:
        names = [v.name for v in setup_run.vrms]
        raise DriverError("未指定 AC 仿真的电源轨（rail）：setup.ac.rail 为空，请通过 args 传 rail；"
                          f"当前 setup 的 VRM 列表：{names or '（空）'}")
    vrm = next((v for v in setup_run.vrms if v.name == rail), None)
    if vrm is None:
        raise DriverError(f"AC 仿真目标 rail='{rail}' 不存在于 setup.vrms；"
                          f"可选：{[v.name for v in setup_run.vrms]}")
    gnd = (payload.get("ground") or setup_run.ac.ground or default_ground(vrm) or "").strip()
    if not gnd:
        raise DriverError(f"未指定 AC 仿真的地网络（ground）：VRM {rail} 没有 ground 引脚，setup.ac.ground 也为空，"
                          "请通过 args 传 ground（如 \"GND\"）")
    errors = validate_ac(setup_run, rail, gnd)
    if errors:
        raise DriverError("AC 求解前置检查未通过：" + "；".join(errors),
                          data={"rail": rail, "ground": gnd, "errors": errors})

    dc_result = None
    if session.get("dc") and session.get("board_path") == str(bp.resolve()):
        dc_result = session["dc"].get("tree")

    prog = _make_progress()
    _store_board(ctx, session, snap, bp)
    _store_setup(ctx, session, setup, sp)
    try:
        result = solve_ac(snap, setup_run, rail, gnd, prog, dc_result)
    except (ACError, MeshError, SolveError) as e:
        raise DriverError(f"AC 阻抗扫频失败：{e}",
                          data={"warnings": prog.warnings, "log_tail": prog.lines[-30:]})
    except DriverError:
        raise
    except Exception as e:  # noqa: BLE001
        raise DriverError(f"AC 阻抗扫频异常：{type(e).__name__}: {e}",
                          data={"warnings": prog.warnings, "log_tail": prog.lines[-30:],
                                "traceback": traceback.format_exc()[-3000:]})
    result.solved_setup = setup_run
    # 把生效的 rail/ground 写回设置副本，保证报告描述与实际求解一致
    try:
        setup_run.ac.rail = rail
        setup_run.ac.ground = gnd
    except Exception:  # noqa: BLE001
        pass
    session["ac"] = {"result": result, "setup": setup_run, "rail": rail, "ground": gnd,
                     "board_path": str(bp), "setup_path": str(sp) if sp else ""}
    _save_session(ctx, session)

    data = _ac_summary(result, setup_run, rail, gnd)
    data["setup_origin"] = origin
    data["setup_path"] = str(sp.resolve()) if sp else ""
    data["sweep_overrides"] = sweep_overrides
    data["used_dc_bias_result"] = dc_result is not None
    data["session"] = ctx.session_id
    data["session_file"] = str(ctx.session_path.resolve())
    data["solve_log_tail"] = prog.lines[-40:]
    data["solve_warnings"] = prog.warnings
    worst = ""
    if data["probes"]:
        p0 = data["probes"][0]
        worst = f"，探针 {p0['name']} 最大 |Z| {p0['max_z_mohm']:.4g} mΩ @ {p0['f_at_max_hz'] / 1e6:.4g} MHz"
    msg = (f"AC PDN 阻抗扫频完成：轨 {rail}（{', '.join(data['rail_nets'])}）对 {data['ground']}，"
           f"{data['f_start_hz']:.4g}–{data['f_stop_hz']:.4g} Hz 共 {data['sweep_points']} 点，"
           f"{data['probe_count']} 个探针{worst}，耗时 {data['solve_s']:.2f} s")
    return True, msg, data


def cmd_run_noise(payload, ctx: Context):
    session = _load_session(ctx)
    snap, bp, setup, sp, origin = _resolve_board_setup(payload, ctx, session)
    from kipi.core.mesh.mesher import MeshError
    from kipi.dc.solver import SolveError
    from kipi.noise.checks import NoiseError, validate_noise
    from kipi.noise.solver import solve_noise

    setup_run = copy.deepcopy(setup)
    agg_name = (payload.get("aggressor") or setup_run.noise.aggressor or "").strip()
    if not agg_name and len(setup_run.aggressors) == 1:
        agg_name = setup_run.aggressors[0].name
    if not agg_name:
        names = [a.name for a in setup_run.aggressors]
        raise DriverError("未指定噪声分析干扰源（aggressor）：setup.noise.aggressor 为空，"
                          f"请通过 args 传 aggressor；当前 setup 的 aggressor 列表：{names or '（空）'}")
    agg = next((a for a in setup_run.aggressors if a.name == agg_name), None)
    if agg is None:
        raise DriverError(f"噪声干扰源 aggressor='{agg_name}' 不存在于 setup.aggressors；"
                          f"可选：{[a.name for a in setup_run.aggressors]}")
    errors = validate_noise(setup_run, snap, agg)
    if errors:
        raise DriverError("耦合噪声求解前置检查未通过：" + "；".join(errors),
                          data={"aggressor": agg_name, "errors": errors})

    dc_result = None
    if session.get("dc") and session.get("board_path") == str(bp.resolve()):
        dc_result = session["dc"].get("tree")

    prog = _make_progress()
    _store_board(ctx, session, snap, bp)
    _store_setup(ctx, session, setup, sp)
    try:
        result = solve_noise(snap, setup_run, agg_name, prog, dc_result)
    except (NoiseError, MeshError, SolveError, ValueError) as e:
        raise DriverError(f"耦合噪声求解失败：{e}",
                          data={"warnings": prog.warnings, "log_tail": prog.lines[-30:]})
    except DriverError:
        raise
    except Exception as e:  # noqa: BLE001
        raise DriverError(f"耦合噪声求解异常：{type(e).__name__}: {e}",
                          data={"warnings": prog.warnings, "log_tail": prog.lines[-30:],
                                "traceback": traceback.format_exc()[-3000:]})
    result.solved_setup = setup_run
    # solve_noise 末尾的 _field_views 会把 FieldViews（内含 threading.Lock）缓存到
    # result.field_views；这是 GUI 运行时缓存（上游 results_io 只存 dataclass 字段），
    # pickle 会话前必须剥离；报告只用 result.emi，不依赖它。
    try:
        result.__dict__.pop("field_views", None)
    except Exception:  # noqa: BLE001
        pass
    try:
        setup_run.noise.aggressor = agg_name
    except Exception:  # noqa: BLE001
        pass
    session["noise"] = {"result": result, "setup": setup_run, "aggressor": agg_name,
                        "board_path": str(bp), "setup_path": str(sp) if sp else ""}
    _save_session(ctx, session)

    data = _noise_summary(result, setup_run, agg_name)
    data["setup_origin"] = origin
    data["setup_path"] = str(sp.resolve()) if sp else ""
    data["used_dc_bias_result"] = dc_result is not None
    data["session"] = ctx.session_id
    data["session_file"] = str(ctx.session_path.resolve())
    data["solve_log_tail"] = prog.lines[-40:]
    data["solve_warnings"] = prog.warnings
    op = data["operating"]
    msg = (f"耦合噪声求解完成：干扰源 {agg_name}（{op['topology']}，Vin {op['vin_v']} V → "
           f"Vout {op['vout_v']} V，Iout {op['iout_a']} A，duty {op['duty']:.4g}），"
           f"{len(data['hot_loops'])} 个热环路，{data['victim_count']} 个受害网络"
           f"（{data['victims_passed']} 通过 / {data['victims_failed']} 失败）")
    return True, msg, data


def _ensure_gui_app():
    """PDF 报告需要 Qt 的 QGuiApplication（字体排版用），offscreen 无窗口。"""
    global _QT_APP
    if _QT_APP is not None:
        return _QT_APP
    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
    from qtpy.QtGui import QGuiApplication
    app = QGuiApplication.instance()
    if app is None:
        app = QGuiApplication([])
    _QT_APP = app
    return app


def _unique_path(path: Path) -> Path:
    if not path.exists():
        return path
    for i in range(1, 1000):
        cand = path.with_name(f"{path.stem}_{i}{path.suffix}")
        if not cand.exists():
            return cand
    return path


def _translate_report_html(path: Path) -> bool:
    """把生成的 HTML 报告按文本片段翻译成中文。

    功能描述：报告由上游直接写盘，默认是英文；这里在写盘后调用内置的 kipi_zh 翻译层，
    只翻译标签之间的文本片段，不动 <script>/<style> 与属性，报告结构与交互不受影响。
    翻译层不可用或被 KIPI_ZH=0 关闭时返回 False，不影响报告本身。
    """
    if os.environ.get("KIPI_ZH", "1") == "0":
        return False
    try:
        if str(HERE) not in sys.path:
            sys.path.insert(0, str(HERE))
        import kipi_zh  # type: ignore

        kipi_zh.load_dictionary()
        return bool(kipi_zh.translate_html_file(str(path)))
    except Exception:  # noqa: BLE001 - 翻译失败不影响报告交付
        return False


def cmd_report(payload, ctx: Context):
    session = _load_session(ctx)
    analysis = str(payload.get("analysis") or payload.get("kind") or payload.get("type") or "dc").lower()
    if analysis in ("pi", "power_tree", "powertree"):
        analysis = "dc"
    if analysis in ("coupled_noise", "coupling"):
        analysis = "noise"
    if analysis not in ("dc", "ac", "noise"):
        raise DriverError(f"不支持的报告类型 analysis='{analysis}'（可选：dc / ac / noise）")
    block = session.get(analysis)
    if not block:
        raise DriverError(f"会话 '{ctx.session_id}' 中没有 {analysis.upper()} 求解结果，请先运行 run_{analysis}")
    snap = session.get("snap")
    if snap is None:
        raise DriverError(f"会话 '{ctx.session_id}' 中缺少板子数据，请先运行 load_board 或 run_*")
    obj = block.get("tree") if analysis == "dc" else block.get("result")
    if obj is None:
        raise DriverError(f"会话 '{ctx.session_id}' 的 {analysis.upper()} 结果不完整，请重新运行 run_{analysis}")
    setup = getattr(obj, "solved_setup", None) or block.get("setup") or session.get("setup")
    if setup is None:
        raise DriverError("缺少求解时使用的 setup，无法生成报告")

    fmt = str(payload.get("format") or "").strip().lower()
    if not fmt:
        fmt = str(getattr(setup, "report_format", "html") or "html").strip().lower()
    if fmt not in ("html", "pdf"):
        raise DriverError(f"不支持的报告格式 format='{fmt}'（可选：html / pdf）")

    reports_dir = ctx.out_dir / "reports"
    reports_dir.mkdir(parents=True, exist_ok=True)
    ts = time.strftime("%Y%m%d-%H%M%S")
    stem = Path(snap.board_name or "board").stem or "board"
    default_name = f"{_safe_name(stem)}_{analysis}_report_{ts}.{fmt}"
    fname = payload.get("filename")
    if fname:
        fname = Path(str(fname)).name
        fname = _safe_name(Path(fname).stem) + "." + fmt
    else:
        fname = default_name
    out_path = _unique_path(reports_dir / fname)

    if fmt == "pdf":
        try:
            _ensure_gui_app()
        except Exception as e:  # noqa: BLE001
            raise DriverError(f"生成 PDF 需要 Qt 离屏 QGuiApplication，但初始化失败：{type(e).__name__}: {e}；"
                              "可改用 format='html'")
    prog = _make_progress()
    try:
        if analysis == "dc":
            from kipi.dc.report.html import write_report
            from kipi.dc.viz.results import build_scenes
            scenes = build_scenes(obj, snap, prog)
            written = write_report(out_path, obj, scenes, snap, setup, prog)
        elif analysis == "ac":
            from kipi.ac.html_report import write_ac_report
            written = write_ac_report(out_path, obj, snap, setup, prog)
        else:
            from kipi.noise.html_report import write_noise_report
            written = write_noise_report(out_path, obj, snap, setup, prog)
    except Exception as e:  # noqa: BLE001
        msg = f"生成报告失败：{type(e).__name__}: {e}"
        if fmt == "pdf":
            msg += "（PDF 依赖 Qt 离屏排版，可改用 format='html'）"
        raise DriverError(msg, data={"warnings": prog.warnings, "log_tail": prog.lines[-30:],
                                     "traceback": traceback.format_exc()[-3000:]})
    written = Path(written)
    if not written.is_file() or written.stat().st_size == 0:
        raise DriverError(f"报告写入后文件不存在或为空：{written}")
    abs_path = str(written.resolve())
    translated = _translate_report_html(written) if fmt == "html" else False
    data = {"path": abs_path, "report_path": abs_path, "analysis": analysis, "format": fmt,
            "size_bytes": written.stat().st_size,
            "board": snap.board_name,
            "session": ctx.session_id,
            "translated_zh": translated,
            "report_log_tail": prog.lines[-30:], "warnings": prog.warnings}
    if analysis == "dc":
        data["group_count"] = len(obj.groups)
    elif analysis == "ac":
        data["rail"] = getattr(obj, "rail", "")
    else:
        data["aggressor"] = getattr(obj, "aggressor", "")
    return True, f"{analysis.upper()} {fmt.upper()} 报告已生成：{abs_path}", data


HANDLERS = {
    "env": cmd_env,
    "load_board": cmd_load_board,
    "setup": cmd_setup,
    "run_dc": cmd_run_dc,
    "run_ac": cmd_run_ac,
    "run_noise": cmd_run_noise,
    "report": cmd_report,
}


# ---------------------------------------------------------------------------
# 入口
# ---------------------------------------------------------------------------

def _emit(ns, cmd_file: str, result: dict):
    """写 <out>/<cmd>.json 并在 stdout 打印 RESULT_JSON 行。"""
    out_dir = None
    try:
        out_dir = Path(ns.out).expanduser().resolve()
        out_dir.mkdir(parents=True, exist_ok=True)
        payload = json.dumps(result, ensure_ascii=False, indent=2, allow_nan=False)
        (out_dir / f"{cmd_file}.json").write_text(payload, encoding="utf-8")
    except Exception as e:  # noqa: BLE001
        result = dict(result)
        result["ok"] = False
        result["message"] = f"写入结果文件失败：{type(e).__name__}: {e}；原始消息：{result.get('message')}"
    try:
        line = json.dumps(result, ensure_ascii=True, allow_nan=False, separators=(",", ":"))
    except Exception:  # noqa: BLE001
        line = json.dumps({"ok": False, "message": "结果序列化失败", "data": None}, ensure_ascii=True)
    try:
        sys.stdout.write("RESULT_JSON: " + line + "\n")
        sys.stdout.flush()
    except Exception:  # noqa: BLE001
        pass


def _start_watchdog(seconds: float, out_dir: Path) -> None:
    """可选诊断：命令超过指定秒数仍未结束时，把全部线程栈写到 <out>/watchdog.txt。

    功能描述：由环境变量 KIPI_DRIVER_WATCHDOG（秒）开启，默认关闭；用于定位驱动卡死的位置，
    不影响正常执行结果。
    """
    try:
        import faulthandler
        import threading

        path = out_dir / "watchdog.txt"

        def _dump() -> None:
            try:
                with open(path, "w", encoding="utf-8") as handle:
                    faulthandler.dump_traceback(file=handle, all_threads=True)
            except Exception:  # noqa: BLE001 - 诊断失败不影响主流程
                pass

        timer = threading.Timer(seconds, _dump)
        timer.daemon = True
        timer.start()
    except Exception:  # noqa: BLE001
        pass


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(prog="kipi_headless.py", description="KiPI 无 GUI 驱动")
    ap.add_argument("--cmd", required=True, help="命令：env/load_board/setup/run_dc/run_ac/run_noise/report")
    ap.add_argument("--args", default="{}", help="命令参数（JSON 对象字符串）")
    ap.add_argument("--out", default=str(DEFAULT_OUT), help="输出目录（默认 <kipi_env>\\work\\results\\default）")
    ap.add_argument("--session", default="", help="会话 id（状态保存到会话目录下的 <id>.pkl）")
    ap.add_argument("--session-dir", default="", help="会话目录；留空则用 <out>/sessions。指定后多次调用共享同一会话")
    try:
        ns = ap.parse_args(argv)
    except SystemExit as e:
        return int(e.code) if isinstance(e.code, int) else 2

    t0 = time.perf_counter()
    cmd = str(ns.cmd or "").strip().lower()
    cmd_file = _safe_name(cmd)
    result = {"ok": False, "message": "", "data": None, "cmd": cmd, "elapsed_s": 0.0}
    _stage("进入 main，参数已解析")

    for stream in (sys.stdout, sys.stderr):
        try:
            stream.reconfigure(encoding="utf-8", errors="replace")
        except Exception:  # noqa: BLE001
            pass
    try:
        _setup_logging()
        _bootstrap_kipi_path()
        payload = json.loads(ns.args) if str(ns.args or "").strip() else {}
        if not isinstance(payload, dict):
            raise DriverError("--args 必须是 JSON 对象（例如 '{\"path\": \"...\"}'）")
        sid = str(ns.session or payload.get("session") or "default").strip() or "default"
        if not SESSION_RE.match(sid):
            raise DriverError(f"会话 id 不合法：{sid!r}（只允许字母、数字、_ . -，最长 64）")
        try:
            out_dir = Path(ns.out).expanduser().resolve()
        except Exception as e:  # noqa: BLE001
            raise DriverError(f"--out 路径不合法：{e}")
        session_dir = None
        if str(ns.session_dir or "").strip():
            try:
                session_dir = Path(ns.session_dir).expanduser().resolve()
                session_dir.mkdir(parents=True, exist_ok=True)
            except Exception as e:  # noqa: BLE001
                raise DriverError(f"--session-dir 路径不合法：{e}")
        ctx = Context(out_dir, sid, cmd, session_dir)
        _stage("日志、路径与参数准备完成")
        watchdog = os.environ.get("KIPI_DRIVER_WATCHDOG")
        if watchdog:
            try:
                _start_watchdog(float(watchdog), out_dir)
            except ValueError:
                pass
        handler = HANDLERS.get(cmd)
        if handler is None:
            raise DriverError(f"未知命令：{cmd}（支持：{', '.join(HANDLERS)}）")
        _stage(f"开始执行命令 {cmd}")
        out = handler(payload, ctx)
        _stage(f"命令 {cmd} 执行返回")
        if isinstance(out, tuple) and len(out) == 3:
            ok, message, data = out
        else:  # 容错：默认视为成功
            ok, message, data = True, "完成", out
        result.update({"ok": bool(ok), "message": str(message), "data": _clean(data)})
    except DriverError as e:
        result.update({"ok": False, "message": e.message, "data": _clean(e.data)})
    except Exception as e:  # noqa: BLE001 - 绝不抛未捕获异常
        result.update({"ok": False,
                       "message": f"未预期错误：{type(e).__name__}: {e}",
                       "data": {"traceback": traceback.format_exc()[-4000:]}})
    result["elapsed_s"] = round(time.perf_counter() - t0, 4)
    _emit(ns, cmd_file, result)
    return 0 if result.get("ok") else 1


if __name__ == "__main__":
    sys.exit(main())
