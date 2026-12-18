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
# XAML: {DynamicResource '文本'} —— 模板与 Style.Setter 里的文案必须直写原生
# DynamicResource（{loc:Loc} 在模板里会把 ResourceReferenceExpression 直接交给
# 延迟属性赋值，运行期抛「不是属性 Text 的有效值」）。键同样是中文原文，
# 这里一并收进清单，避免 build_keys 把这类键当"没引用"清掉。
XAML_DYN = re.compile(r"\{DynamicResource\s+'([^']*)'\s*\}")
# C#: Loc.T("文本") / Loc.F("文本", ...) / LocCore.T("文本") / LocCore.F("文本", ...)
CS_LOC = re.compile(r'(?:Loc|LocCore)\.(?:T|F)\(\s*"((?:[^"\\]|\\.)*)"')
# C#: new LocalizedOption(任意键表达式, "显示原文") —— 第二个实参是显示原文；
# 第一个实参可能是常量（如 AllLevelsKey），所以不要求是字面量
CS_LOCALIZED_OPTION = re.compile(
    r'new\s+LocalizedOption\(\s*[^,\n]+,\s*"((?:[^"\\]|\\.)*)"')
# C#: LocCore.Key("文案键") —— 显式标记「先存键、显示时再 Loc.T」的原文
CS_KEY_MARK = re.compile(r'(?:Loc|LocCore)\.Key\(\s*"((?:[^"\\]|\\.)*)"')
# C#: SetStatus("原文键", ...) / SetStatus("原文键 {0}", ..., args) —— 状态条先存键再查表
CS_SETSTATUS = re.compile(r'SetStatus\(\s*"((?:[^"\\]|\\.)*)"')
# C#: new SettingOption("值", "显示原文", "说明原文") —— 后两个实参是文案键
CS_SETTING_OPTION = re.compile(
    r'new\s+SettingOption\(\s*"(?:[^"\\]|\\.)*"\s*,\s*"((?:[^"\\]|\\.)*)"\s*,\s*"((?:[^"\\]|\\.)*)"')
# 纯数据目录：FieldDef / SettingLabels 里的中文都是「直接当键用」的原文
# （不包 Loc.T，读取时用 LocCore.T/Loc.T 查表）。整文件收字符串字面量。
CATALOG_FILES = (
    os.path.join(SRC, "RFIDPostPro.App", "ViewModels", "ProtocolCatalog.cs"),
    os.path.join(SRC, "RFIDPostPro.Domain", "Configuration", "SettingLabels.cs"),
)


def strip_cs_comments(text):
    """去 // 与 /* */ 注释（保留字符串内的内容；对目录文件足够用）。"""
    out = []
    i, n = 0, len(text)
    while i < n:
        c = text[i]
        if c == '"':
            j = i + 1
            while j < n:
                if text[j] == '\\':
                    j += 2
                    continue
                if text[j] == '"':
                    break
                j += 1
            out.append(text[i:j + 1])
            i = j + 1
        elif text.startswith("//", i):
            j = text.find("\n", i)
            i = n if j < 0 else j
        elif text.startswith("/*", i):
            j = text.find("*/", i + 2)
            i = n if j < 0 else j + 2
        else:
            out.append(c)
            i += 1
    return "".join(out)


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
    """把 C# 字面量里的转义还原成运行时字符串（单遍扫描）。

    【为什么不能链式 replace】旧实现先 replace("\\\\\\\\","\\\\") 再 replace("\\\\n","\\n")，
    会把 C# 里表示"字面反斜杠 + r"的 <c>\\\\r</c> 错当成换行 CR（键与运行时字符串对不上，
    语言包查不到译文直接回落中文）。这里一次扫描、每个转义只认一次。
    """
    out = []
    i, n = 0, len(text)
    while i < n:
        c = text[i]
        if c == "\\" and i + 1 < n:
            nxt = text[i + 1]
            if nxt == "n":
                out.append("\n")
                i += 2
                continue
            if nxt == "r":
                out.append("\r")
                i += 2
                continue
            if nxt == "t":
                out.append("\t")
                i += 2
                continue
            if nxt in ('"', "'", "\\"):
                out.append(nxt)
                i += 2
                continue
            out.append(c)
            i += 1
            continue
        out.append(c)
        i += 1
    return "".join(out)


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
        for m in XAML_DYN.finditer(raw):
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
        # SettingOption 的后两个实参是 Label / Tip 原文键
        for m in CS_SETTING_OPTION.finditer(raw):
            add(unescape(m.group(1)), rel)
            add(unescape(m.group(2)), rel)
        # 显式键标记与状态条原文键
        for m in CS_KEY_MARK.finditer(raw):
            add(unescape(m.group(1)), rel)
        for m in CS_SETSTATUS.finditer(raw):
            add(unescape(m.group(1)), rel)

    # 数据目录：FieldDef / SettingLabels 里的中文字符串直接作为键
    for path in CATALOG_FILES:
        if not os.path.exists(path):
            continue
        raw = strip_cs_comments(io.open(path, encoding="utf-8", errors="ignore").read())
        rel = os.path.relpath(path, ROOT)
        for m in re.finditer(r'"((?:[^"\\]|\\.)*)"', raw):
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
