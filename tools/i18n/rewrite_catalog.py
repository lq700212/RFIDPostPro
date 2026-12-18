# -*- coding: utf-8 -*-
"""
ProtocolCatalog 元数据文案改写器（声明式字段标题/说明，支持跨行拼接）。

【为什么单独处理这个文件】
ProtocolCatalog.cs 是「通用配置」页的全部字段元数据：两百多条中文字符串，
全部是 GroupDef / FieldDef 的 title / tip / 选项文案，100% 是给人看的。
形状极其规整，可按参数位精确改写，比通用启发式安全得多。

【实参定位算法（关键）】
不能只"往前数逗号"——末位实参后面没有逗号，跨行拼接的续段也没有自己的逗号。
正确做法：找到该字符串所在的<b>调用括号对</b>，从左括号之后开始扫，
按顶层逗号切分实参，再判断目标字符串落在第几个实参区间里。
这样末位实参与跨行拼接段都能算对。

【不改的位置】
· 第 1 个实参（配置路径 "reader.frame.header" / 枚举值 "POST"）—— 绝不能翻
· 第 4 个及之后的实参（单位 "ms"/"次"、默认值、委托）—— 不动

【用法】
python tools\\i18n\\rewrite_catalog.py --apply
"""

import io
import os
import re
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
TARGET = os.path.join(ROOT, "src", "RFIDPostPro.App", "ViewModels", "ProtocolCatalog.cs")

CJK = re.compile(u"[\u4e00-\u9fa5]")
STR = re.compile(r'"((?:[^"\\]|\\.)*)"')


def strip_comments(text):
    """把注释替换成等长空格（保持索引不变），避免改到注释里的示例。"""
    chars = list(text)
    for m in re.finditer(r'/\*.*?\*/', text, flags=re.S):
        for i in range(m.start(), m.end()):
            if chars[i] != "\n":
                chars[i] = " "
    for m in re.finditer(r'//[^\n]*', text):
        for i in range(m.start(), m.end()):
            chars[i] = " "
    return "".join(chars)


def enclosing_paren(code, pos):
    """找到包住 pos 的那对括号的左括号下标；找不到返回 -1。"""
    depth = 0
    i = pos - 1
    while i >= 0:
        ch = code[i]
        if ch in ")]}":
            depth += 1
        elif ch in "([{":
            if depth == 0:
                return i
            depth -= 1
        i -= 1
    return -1


def arg_ranges(code, open_pos):
    """
    从左括号之后扫到配对的右括号，返回 [(start, end), ...] 各实参区间。
    跳过字符串内部（字符串里的逗号不算分隔符）。
    """
    ranges = []
    depth = 0
    in_str = False
    esc = False
    start = open_pos + 1
    i = open_pos + 1
    n = len(code)

    while i < n:
        ch = code[i]

        if in_str:
            if esc:
                esc = False
            elif ch == "\\":
                esc = True
            elif ch == '"':
                in_str = False
            i += 1
            continue

        if ch == '"':
            in_str = True
            i += 1
            continue

        if ch in "([{":
            depth += 1
        elif ch in ")]}":
            if depth == 0:
                ranges.append((start, i))
                return ranges
            depth -= 1
        elif ch == "," and depth == 0:
            ranges.append((start, i))
            start = i + 1

        i += 1

    return ranges


def main():
    apply = "--apply" in sys.argv

    raw = io.open(TARGET, encoding="utf-8").read()
    code = strip_comments(raw)

    edits = []
    wrapped = 0
    skipped = 0

    for m in STR.finditer(code):
        value = m.group(1)
        if not CJK.search(value):
            continue
        if '\\"' in value:
            skipped += 1
            continue

        before = code[max(0, m.start() - 12):m.start()]
        if re.search(r'Loc\.T\(\s*$', before):
            continue

        open_pos = enclosing_paren(code, m.start())
        if open_pos < 0:
            skipped += 1
            continue

        ranges = arg_ranges(code, open_pos)
        index = -1
        for k, (s, e) in enumerate(ranges):
            if s <= m.start() < e:
                index = k + 1      # 1 基
                break

        if index not in (2, 3):
            skipped += 1
            continue

        edits.append((m.start(), m.end(), 'Loc.T(' + raw[m.start():m.end()] + ')'))
        wrapped += 1

    print(("已改写" if apply else "将改写") + " %d 处，跳过 %d 处" % (wrapped, skipped))

    if apply and edits:
        out = raw
        for start, end, repl in sorted(edits, reverse=True):
            out = out[:start] + repl + out[end:]
        io.open(TARGET, "w", encoding="utf-8", newline="\n").write(out)

    return 0


if __name__ == "__main__":
    sys.exit(main())
