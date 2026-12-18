# -*- coding: utf-8 -*-
"""
多语言键清单生成器（i18n key manifest）。

【为什么需要它】
XAML 里的文案写成 {loc:Loc '中文原文'}，标记扩展会把它转成 DynamicResource，
键 = 中文原文。而 WPF 的 DynamicResource **找不到键时不会回落，而是变成空值**
（界面直接空白）。所以资源字典里必须始终存在全量键（未翻译的映射为中文原文），
语言包只负责覆盖其中已翻译的部分。

本脚本扫描全部源码，把「会被翻译引用的中文原文」收成一份清单：
  · XAML 里的 {loc:Loc '...'} 键
  · C# 里的 Loc.T("...") / Loc.F("...", ...) 参数
  · C# 里经 LocCore.T / LocCore.F 调用的同一批字面量
产物：src/RFIDPostPro.App/Assets/i18n/_keys.json（键清单，值固定为原文自身）

【为什么不用"扫所有中文字符串"】
那会把日志里的技术片段、正则、协议常量全收进来，清单噪声大且会诱导误翻。
只收「显式标记为需要翻译」的字符串，边界清晰。

【用法】
python tools\\i18n\\build_keys.py            # 重新生成清单
python tools\\i18n\\build_keys.py --check    # 只检查覆盖率（CI 用）
"""

import io
import json
import os
import re
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
SRC = os.path.join(ROOT, "src")
APP = os.path.join(SRC, "RFIDPostPro.App")
OUT = os.path.join(APP, "Assets", "i18n", "_keys.json")

CJK = re.compile(u"[\u4e00-\u9fa5]")

# XAML: {loc:Loc '文本'}  或  {loc:Loc "文本"}（属性值里一般用单引号）
XAML_LOC = re.compile(r"\{loc:Loc\s+'([^']*)'\s*\}")
# C#: Loc.T("文本") / Loc.F("文本", ...) / LocCore.T("文本") / LocCore.F("文本", ...)
CS_LOC = re.compile(r'(?:Loc|LocCore)\.(?:T|F)\(\s*"((?:[^"\\]|\\.)*)"')
# C#: new LocalizedOption("键", "显示原文") —— 第二个实参是翻译键
CS_LOCALIZED_OPTION = re.compile(
    r'new\s+LocalizedOption\(\s*"(?:[^"\\]|\\.)*"\s*,\s*"((?:[^"\\]|\\.)*)"')


def iter_files(base, exts):
    for dirpath, dirnames, filenames in os.walk(base):
        parts = dirpath.split(os.sep)
        if "obj" in parts or "bin" in parts:
            continue
        for name in sorted(filenames):
            if not name.endswith(exts):
                continue
            if name.endswith(".g.cs") or name.endswith(".g.i.cs"):
                continue
            yield os.path.join(dirpath, name)


def unescape(text):
    """把 C# 字面量里的转义还原（\\n / \\" / \\\\ 等）。"""
    return (text.replace("\\\\", "\\")
                .replace('\\"', '"')
                .replace("\\n", "\n")
                .replace("\\r", "\r")
                .replace("\\t", "\t"))


def collect():
    """收集全部需要翻译的键 → {键: [来源位置]}。"""
    keys = {}

    def add(text, where):
        if not text or not CJK.search(text):
            return
        keys.setdefault(text, []).append(where)

    for path in iter_files(APP, (".xaml",)):
        raw = io.open(path, encoding="utf-8", errors="ignore").read()
        rel = os.path.relpath(path, ROOT)
        for m in XAML_LOC.finditer(raw):
            add(m.group(1), rel)

    # C# 扫描整个 src：Business / Infrastructure / Domain 也会用 LocCore.T/F 产出
    # 日志与错误提示，这些文案同样要进语言包（否则切语言后日志还是中文）。
    for path in iter_files(SRC, (".cs",)):
        raw = io.open(path, encoding="utf-8", errors="ignore").read()
        rel = os.path.relpath(path, ROOT)
        for m in CS_LOC.finditer(raw):
            add(unescape(m.group(1)), rel)
        # LocalizedOption 的显示原文（下拉项：显示走 Display、比较走 Key）
        for m in CS_LOCALIZED_OPTION.finditer(raw):
            add(unescape(m.group(1)), rel)

    return keys


def main():
    keys = collect()
    check_only = "--check" in sys.argv

    existing = {}
    if os.path.exists(OUT):
        try:
            data = json.load(io.open(OUT, encoding="utf-8"))
            existing = data.get("strings", {})
        except Exception:
            existing = {}

    if check_only:
        missing = sorted(set(keys) - set(existing))
        extra = sorted(set(existing) - set(keys))
        print("键总数: %d" % len(keys))
        if missing:
            print("!! 清单缺 %d 条（新增文案未跑 build_keys）:" % len(missing))
            for k in missing[:40]:
                print("   + " + k.replace("\n", "\\n"))
        if extra:
            print("   清单多 %d 条（文案已删/改，可忽略或重新生成）:" % len(extra))
            for k in extra[:20]:
                print("   - " + k.replace("\n", "\\n"))
        return 0 if not missing else 1

    # 清单值固定为原文自身：未翻译时界面显示中文原文，而不是空白
    payload = {
        "_comment": "多语言键清单（自动生成，勿手改）。值 = 中文原文，语言包按此清单逐条覆盖。",
        "_generated_by": "tools/i18n/build_keys.py",
        "count": len(keys),
        "strings": {k: k for k in sorted(keys)},
    }

    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    with io.open(OUT, "w", encoding="utf-8", newline="\n") as f:
        json.dump(payload, f, ensure_ascii=False, indent=1)
        f.write("\n")

    print("已生成 %s" % os.path.relpath(OUT, ROOT))
    print("键总数: %d" % len(keys))

    # 顺带报告各语言包覆盖率，方便看还差多少没翻
    i18n_dir = os.path.dirname(OUT)
    for name in sorted(os.listdir(i18n_dir)):
        if not name.endswith(".json") or name.startswith("_"):
            continue
        try:
            data = json.load(io.open(os.path.join(i18n_dir, name), encoding="utf-8"))
            strings = data.get("strings", {})
            done = sum(1 for k in keys if strings.get(k))
            print("  %-10s %d / %d  (%.1f%%)" % (
                name[:-5], done, len(keys), 100.0 * done / max(1, len(keys))))
        except Exception as ex:
            print("  %-10s 读取失败: %s" % (name[:-5], ex))

    return 0


if __name__ == "__main__":
    sys.exit(main())
