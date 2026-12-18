# -*- coding: utf-8 -*-
"""
C# 文案国际化改写器（精确版）。

把 VM 里「用户可见的中文字面量」包成 Loc.T("...")。

【为什么不能无脑全量替换】
C# 中文字面量分两类：
  ① 用户可见文案（标题/提示/日志/错误）→ 必须翻译；
  ② 业务数据（工位号、协议字段名、正则、配置键、CSV 键、单位符号）
     → 绝不能翻，翻了协议与配置就废。
所以只改「语法位置能证明是显示文案」的地方，其余全部留人工判断。

【会自动改的三种位置】
A. 赋值给显示属性：  XxxText = "中文";   /  XxxTitle = "中文";
B. 显示方法的字符串实参：ShowMessage("标题","正文") / AppendNotice("...") / Logs?.AppendNotice(...)
C. return 位置（属性 getter 直接返回文案）：return "中文";

【不会改、只报告的位置】
D. 字符串拼接（+）：语序因语言而异，必须人工改 Loc.F（例："{0} 台设备断线"）
E. 三元表达式：包一层 Loc.T 更清晰，但需人工确认是否显示文案
F. 元数据构造（FieldDef/GroupDef 的 title/tip 实参）：批量但需确认参数位

【幂等】已包 Loc.T / Loc.F 的不会再包一层。

【用法】
python tools\\i18n\\rewrite_cs.py --report     # 报告分类
python tools\\i18n\\rewrite_cs.py --apply      # 执行 A/B/C 三类改写
"""

import io
import os
import re
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
APP = os.path.join(ROOT, "src", "RFIDPostPro.App")

CJK = re.compile(u"[\u4e00-\u9fa5]")

# 显示属性名（赋值左侧出现这些词，就认为是界面文案）
DISPLAY_PROPS = (
    "Text", "Title", "Subtitle", "Tip", "ToolTip", "Label", "Message", "Detail",
    "Notice", "Summary", "Placeholder", "Hint", "Caption", "Header", "Tone",
    "Badge", "State", "Meta", "Status", "Role", "Result", "Name", "Content",
    "Glyph", "Foot", "Queue", "Run", "Empty", "Value", "Reason", "Error",
    "Warning", "Info", "Desc", "Description", "Unit", "Kind",
)

# 显示方法名（实参是给人看的文案）
DISPLAY_CALLS = (
    "ShowMessage", "ShowConfirmClear", "AppendNotice", "Append", "AppendError",
    "AppendWarn", "AppendInfo", "SetStatus", "SetMessage", "SetDetail",
    "ShowConfirm", "AppendLine", "Log",
)


def is_display_prop(name):
    if not name:
        return False
    for token in DISPLAY_PROPS:
        if name.endswith(token) or name == token:
            return True
    return False


def find_cs_files():
    for dirpath, dirnames, filenames in os.walk(APP):
        parts = dirpath.split(os.sep)
        if "obj" in parts or "bin" in parts:
            continue
        for name in sorted(filenames):
            if not name.endswith(".cs"):
                continue
            if name.endswith(".g.cs") or name.endswith(".g.i.cs"):
                continue
            yield os.path.join(dirpath, name)


# 已包 Loc 的判定：字符串前面紧邻 Loc.T( / Loc.F( / LocCore.T( / LocCore.F(
WRAPPED_BEFORE = re.compile(r'(?:Loc|LocCore)\.(?:T|F)\(\s*$')

# 拼接判定：字符串前紧邻 + 或后紧邻 +
CONCAT_BEFORE = re.compile(r'\+\s*$')
CONCAT_AFTER = re.compile(r'^\s*\+')


def classify(code, start, end, line_start):
    """判断这个字符串属于哪一类（返回 A/B/C/D/E/F/N）。"""
    before = code[max(line_start, start - 120):start]

    if WRAPPED_BEFORE.search(before):
        return "N"      # 已包，跳过

    if CONCAT_BEFORE.search(before) or CONCAT_AFTER.search(code[end:end + 8]):
        return "D"      # 拼接，人工改 Loc.F

    # 赋值：  xxxText = "..."  （左侧标识符以显示词结尾）
    m = re.search(r'([A-Za-z_][\w.]*)\s*=\s*$', before)
    if m:
        target = m.group(1).split(".")[-1]
        return "A" if is_display_prop(target) else "F"

    # 显示方法实参
    m = re.search(r'([A-Za-z_][\w]*)\s*\(([^()]*)$', before)
    if m:
        call = m.group(1)
        if any(call.endswith(x) for x in DISPLAY_CALLS):
            return "B"
        return "F"

    # return
    if re.search(r'\breturn\s+$', before):
        return "C"

    # 三元
    if re.search(r'\?\s*$', before) or re.search(r':\s*$', before):
        return "E"

    return "F"


def process_file(path, apply):
    raw = io.open(path, encoding="utf-8", errors="ignore").read()
    if not CJK.search(raw):
        return 0, {}

    # 先遮住注释，避免改到注释里的示例字符串
    # （用等长空格替换，保持索引不变，改完再还原）
    masked = list(raw)
    for m in re.finditer(r'/\*.*?\*/', raw, flags=re.S):
        for i in range(m.start(), m.end()):
            if masked[i] != "\n":
                masked[i] = " "
    for m in re.finditer(r'//[^\n]*', raw):
        for i in range(m.start(), m.end()):
            masked[i] = " "
    code = "".join(masked)

    edits = []      # (start, end, replacement)
    stats = {}

    for m in re.finditer(r'"((?:[^"\\]|\\.)*)"', code):
        value = m.group(1)
        if not CJK.search(value):
            continue

        # 跳过已经是资源键/正则/格式串的（含 {} 且不像占位句式的先留着）
        line_start = code.rfind("\n", 0, m.start()) + 1
        kind = classify(code, m.start(), m.end(), line_start)
        stats[kind] = stats.get(kind, 0) + 1

        if kind not in ("A", "B", "C"):
            continue

        # 含 {0} 的格式串要用 Loc.F 才能保留占位符
        has_placeholder = re.search(r'\{\d+\}', value)

        # 原文含双引号转义的，跳过（改起来易错，人工处理更稳）
        if '\\"' in value:
            continue

        start, end = m.start(), m.end()
        if has_placeholder:
            # 占位符串：Loc.F("模板", 参数...) 需要连带实参，交人工
            stats["F_placeholder"] = stats.get("F_placeholder", 0) + 1
            continue

        edits.append((start, end, 'Loc.T(' + raw[start:end] + ')'))

    if apply and edits:
        out = raw
        for start, end, repl in sorted(edits, reverse=True):
            out = out[:start] + repl + out[end:]
        io.open(path, "w", encoding="utf-8", newline="\n").write(out)

    return len(edits), stats


def main():
    apply = "--apply" in sys.argv
    grand = 0
    all_stats = {}

    for path in find_cs_files():
        n, stats = process_file(path, apply)
        if n or stats:
            rel = os.path.relpath(path, APP)
            if n:
                print("%-46s %3d" % (rel, n))
            grand += n
            for k, v in stats.items():
                all_stats[k] = all_stats.get(k, 0) + v

    print("-" * 62)
    print(("已改写" if apply else "将改写") + " %d 处" % grand)
    print()
    print("分类统计（A/B/C 已处理；D/E/F 留人工）：")
    names = {
        "A": "A 显示属性赋值",
        "B": "B 显示方法实参",
        "C": "C return 文案",
        "D": "D 字符串拼接（需 Loc.F）",
        "E": "E 三元表达式（人工确认）",
        "F": "F 元数据/其他（人工确认）",
        "N": "N 已包 Loc（跳过）",
        "F_placeholder": "F 含 {0} 占位符（需 Loc.F）",
    }
    for k in sorted(all_stats):
        print("  %-28s %4d" % (names.get(k, k), all_stats[k]))
    return 0


if __name__ == "__main__":
    sys.exit(main())
