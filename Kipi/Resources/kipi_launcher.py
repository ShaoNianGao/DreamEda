"""Dream EDA 内置的 KiPI 面板启动器。

用法（由 Dream EDA 用内置 Python 调用，用户不直接运行）：
    python kipi_launcher.py [板文件]

功能描述：
    1. 定位内置环境里的 KiPI 源码根目录（<kipi_env>\\kipi），不依赖用户机器上的 Python 或 KiPI；
    2. 安装中文翻译层（kipi_zh），使 KiPI 界面显示为中文；
    3. 单实例预检：已有 KiPI 在运行时给出中文提示并以退出码 3 结束；
    4. 直接调用 kipi.__main__.main()，绕开上游启动器的「首次启动装依赖」与 Windows 重命名 exe 逻辑。

退出码：
    0  正常结束（窗口关闭）
    2  环境不完整（缺少 KiPI 源码或依赖）
    3  已有 KiPI 实例在运行
    1  其它错误
"""

from __future__ import annotations

import os
import sys

# 上游通过 qtpy 选择 Qt 绑定；这里固定 PySide6
os.environ.setdefault("QT_API", "pyside6")
os.environ.setdefault("PYTHONIOENCODING", "utf-8")

# 不写字节码：launcher 目录随发布包分发，面板运行时导入 kipi_zh 会在该目录生成
# __pycache__\kipi_zh.cpython-311.pyc，污染交付物。这里同时设解释器开关与环境变量，
# 环境变量对启动器再拉起的子进程同样生效。
sys.dont_write_bytecode = True
os.environ["PYTHONDONTWRITEBYTECODE"] = "1"

_HERE = os.path.dirname(os.path.abspath(__file__))
# 目录结构：<kipi_env>\launcher\kipi_launcher.py ，KiPI 源码在 <kipi_env>\kipi
_KIPI_ROOT = os.environ.get("KIPI_SOURCE_ROOT") or os.path.join(os.path.dirname(_HERE), "kipi")


def _fail(message: str, code: int) -> int:
    """打印中文错误并返回退出码。"""
    print(f"[KiPI 启动器] {message}", file=sys.stderr, flush=True)
    return code


def main(argv: list[str]) -> int:
    """启动 KiPI 面板。"""
    if not os.path.isdir(os.path.join(_KIPI_ROOT, "kipi")):
        return _fail(f"未找到内置 KiPI 源码目录：{_KIPI_ROOT}", 2)

    for path in (_HERE, _KIPI_ROOT):
        if path not in sys.path:
            sys.path.insert(0, path)

    # 中文翻译层：必须在导入 KiPI 界面模块之前安装
    if os.environ.get("KIPI_ZH", "1") != "0":
        try:
            import kipi_zh

            kipi_zh.load_dictionary()
            kipi_zh.install()
            kipi_zh.install_exit_hook()
            print("[KiPI 启动器] 已启用中文界面。", flush=True)
        except Exception as exc:  # 翻译层失败不影响 KiPI 本身启动
            print(f"[KiPI 启动器] 中文翻译层未能启用（{exc}），界面将保持英文。", file=sys.stderr, flush=True)

    try:
        from kipi.host import detect, set_current
        from kipi.gui import single_instance
        from qtpy.QtCore import QLockFile
    except Exception as exc:
        return _fail(f"导入 KiPI 失败（内置环境可能不完整）：{exc}", 2)

    # 单实例预检：已有实例时上游会静默退出，这里改成明确的中文提示
    try:
        set_current(detect())
        probe = QLockFile(str(single_instance.lock_path()))
        if not probe.tryLock(0):
            return _fail("已有 KiPI 实例在运行（单实例限制），本次不再启动。", 3)
        probe.unlock()
    except Exception as exc:
        print(f"[KiPI 启动器] 单实例预检失败（{exc}），继续启动。", file=sys.stderr, flush=True)

    from kipi.__main__ import main as kipi_main

    print(f"[KiPI 启动器] 正在启动 KiPI 面板，源码目录：{_KIPI_ROOT}", flush=True)
    return int(kipi_main(argv) or 0)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
