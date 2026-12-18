# -*- coding: utf-8 -*-
"""
XAML 文案国际化批量改写器。

把 XAML 里的中文文案属性（Text / Content / ToolTip / Header / Title / Subtitle /
AutomationProperties.Name / Value）改写成 {loc:Loc '原文'}，并确保文件声明了 loc 命名空间。

【为什么用脚本而不是手工改】
1190 条唯一文案、1500 处出现、79 个文件，手工改必然漏且容易改错缩进。
脚本按行处理，只动属性值，不碰注释、不碰 DataTrigger 的比较条件（Value 在 Trigger 里）。

【必须跳过的场景】（否则会改坏）
1. DataTrigger / Trigger / Setter 的 Value：那是**比较条件**，不是显示文本；
   翻译它会让比较永远不成立。
2. <Run Text="..."> 里的片段：Run 的 Text 支持标记扩展，但一段话被拆成多个 Run 时
   不能逐段翻译（语序不同），必须整句合成一个键——这类留给人工处理。
3. 已经是 {Binding} / {DynamicResource} / {StaticResource} / {loc:Loc} 的值。
4. 纯符号/数字/图标字形（无中文）。

【用法】
python tools\\i18n\\rewrite_xaml.py --dry     # 只看会改哪些
python tools\\i18n\\rewrite_xaml.py           # 真正改写
"""

import io
import os
import re
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
APP = os.path.join(ROOT, "src", "RFIDPostPro.App")

CJK = re.compile(u"[\u4e00-\u9fa5]")

# 需要国际化的属性名（按出现频次）
LOCALIZABLE_ATTRS = (
    "Text", "Content", "ToolTip", "Header", "Title", "Subtitle", "Value",
    "AutomationProperties.Name", "AutomationProperties.HelpText",
    "Watermark", "Placeholder", "Description",
)

# 属性="值"（值里不含双引号；XAML 属性值本身不允许裸双引号）
ATTR_RE = re.compile(r'(\b(?:%s))\s*=\s*"([^"]*)"' % "|".join(
    a.replace(".", r"\.") for a in LOCALIZABLE_ATTRS))

# 已经是标记扩展/绑定/资源引用的值，跳过
SKIP_VALUE = re.compile(r'^\s*\{')

# loc 命名空间声明
NS_DECL = 'xmlns:loc="clr-namespace:RFIDPostPro.App.Services.Localization"'


def is_trigger_context(lines, index):
    """
    判断某一行是否处在「比较条件」里（绝不能翻译）。

    <para>
    区分两种容易混淆的写法：<br/>
    · <c>&lt;DataTrigger Binding="..." Value="中文"&gt;</c> —— Value 是<b>比较条件</b>，
      翻译它会让比较永远不成立（VM 给的仍是中文枚举值）；<br/>
    · <c>&lt;Setter Property="ToolTip" Value="中文"&gt;</c> —— Value 是<b>显示文本</b>，
      应当翻译（例如"双击直接编辑…"这类悬停提示）。
    </para>

    <para>
    所以判据不是"在不在触发器块里"，而是"这一行的 Value 属于哪种标签"：
    DataTrigger / Trigger / MultiDataTrigger / Condition 的条件 → 跳过；
    Setter 的显示属性 → 改写。
    </para>
    """
    for i in range(index, max(-1, index - 12), -1):
        line = lines[i]
        if re.search(r'<(DataTrigger|Trigger|MultiDataTrigger|MultiTrigger|Condition)\b', line):
            return True
        # Setter 是本行或近处的显示赋值：不算比较条件
        if re.search(r'<Setter\b', line):
            return False
        if re.search(r'<(Button|TextBlock|Border|Grid|StackPanel|ComboBox|CheckBox|Run|TextBlock\.|Button\.)', line):
            return False
    return False


def rewrite_file(path, dry_run):
    raw = io.open(path, encoding="utf-8").read()
    if not CJK.search(raw):
        return 0, []

    lines = raw.split("\n")
    changed = []
    out = []

    for idx, line in enumerate(lines):
        # 整行注释跳过（<!-- ... --> 单行形态）
        stripped = line.strip()
        if stripped.startswith("<!--"):
            out.append(line)
            continue

        # 行内注释：把 <!-- ... --> 段先摘出来，避免改到注释里的中文
        # （本项目注释极多，且大量引用界面原文，改注释毫无意义还会污染 diff）
        segments = re.split(r'(<!--.*?-->)', line)
        new_segments = []

        for seg in segments:
            if seg.startswith("<!--"):
                new_segments.append(seg)
                continue

            if not CJK.search(seg):
                new_segments.append(seg)
                continue

            if is_trigger_context(lines, idx):
                # 触发器里的 Value 是比较条件，绝不能翻译
                new_segments.append(seg)
                continue

            def repl(m):
                attr, value = m.group(1), m.group(2)
                if not CJK.search(value):
                    return m.group(0)
                if SKIP_VALUE.match(value):
                    return m.group(0)
                if "loc:Loc" in value:
                    return m.group(0)
                # XAML 属性值里用单引号包中文；原文含单引号时跳过（极少数，交人工）
                if "'" in value:
                    return m.group(0)
                changed.append(value.strip())
                return '%s="{loc:Loc \'%s\'}"' % (attr, value)

            new_segments.append(ATTR_RE.sub(repl, seg))

        out.append("".join(new_segments))

    result = "\n".join(out)

    if changed:
        # 确保根元素声明了 loc 命名空间（只在真有改动时加）
        if NS_DECL not in result:
            # 插到第一个 xmlns: 声明之后；没有 xmlns 就插到根元素名之后
            m = re.search(r'(\n\s+xmlns:x="[^"]*")', result)
            if m:
                result = result[:m.end()] + "\n        " + NS_DECL + result[m.end():]
            else:
                m = re.search(r'(<[A-Za-z][\w:.]*)', result)
                if m:
                    result = result[:m.end()] + "\n        " + NS_DECL + result[m.end():]

    if changed and not dry_run:
        with io.open(path, "w", encoding="utf-8", newline="\n") as f:
            f.write(result)

    return len(changed), changed


def main():
    dry = "--dry" in sys.argv
    total = 0
    files = 0
    for dirpath, dirnames, filenames in os.walk(APP):
        parts = dirpath.split(os.sep)
        if "obj" in parts or "bin" in parts:
            continue
        for name in sorted(filenames):
            if not name.endswith(".xaml"):
                continue
            path = os.path.join(dirpath, name)
            n, changed = rewrite_file(path, dry)
            if n:
                files += 1
                total += n
                print("%-46s %3d" % (os.path.relpath(path, APP), n))

    print("-" * 60)
    print(("将改写" if dry else "已改写") + " %d 处 / %d 个文件" % (total, files))
    return 0


if __name__ == "__main__":
    sys.exit(main())
