# -*- coding: utf-8 -*-
"""
维吾尔文语言包合并器。

把各批（ug_part1.py / ug_part2.py …）的映射合并进 ug-CN.json。
未覆盖的键保留中文原文（界面会显示中文，不会空白），便于分批推进与验收。

【用法】
python tools\\i18n\\build_ug.py
"""

import io
import json
import os
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
I18N = os.path.join(ROOT, "src", "RFIDPostPro.App", "Assets", "i18n")
TARGET = os.path.join(I18N, "ug-CN.json")

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))


def main():
    keys_doc = json.load(io.open(os.path.join(I18N, "_keys.json"), encoding="utf-8"))
    all_keys = list(keys_doc.get("strings", {}).keys())

    merged = {}

    # 依次加载各批（后加载的覆盖先加载的）
    for name in ("ug_part1", "ug_part2", "ug_part3", "ug_part4", "ug_part5"):
        try:
            module = __import__(name)
        except ImportError:
            continue

        for attr in dir(module):
            if not attr.startswith("BATCH"):
                continue
            batch = getattr(module, attr)
            if isinstance(batch, dict):
                merged.update(batch)

    # 只保留键清单里存在的键（防止译文表里混入过期键）
    valid = {}
    unknown = []
    for key, value in merged.items():
        if key in keys_doc["strings"]:
            valid[key] = value
        else:
            unknown.append(key)

    # 未翻译的键回落中文原文（不写空值）
    strings = {}
    for key in all_keys:
        strings[key] = valid.get(key, key)

    payload = {
        "_comment": (
            "ئۇيغۇرچە (ug-CN). ئاچقۇچ = ئاددىي خەنزۇچە ئەسلى تېكىست (ئاساسىي تىل). "
            "تەرجىمە قىلىنمىغان ئاچقۇچلار ئاپتوماتىك خەنزۇچە ئەسلىگە قايتىدۇ. "
            "{0} {1} {n} قاتارلىق ئورۇن تۇتقۇچلارنى ئەسلىدە ساقلاڭ. "
            "بۇ ھۆججەت tools/i18n/build_ug.py ئارقىلىق ھاسىل قىلىنىدۇ."
        ),
        "_language": "ug-CN",
        "strings": strings,
    }

    with io.open(TARGET, "w", encoding="utf-8", newline="\n") as f:
        json.dump(payload, f, ensure_ascii=False, indent=2)
        f.write("\n")

    print("已生成 %s" % os.path.relpath(TARGET, ROOT))
    print("已翻译 %d / %d 条 (%.1f%%)"
          % (len(valid), len(all_keys), 100.0 * len(valid) / max(1, len(all_keys))))
    if unknown:
        print("!! 译文表里有 %d 条键不在清单中（已忽略）:" % len(unknown))
        for k in unknown[:10]:
            print("   - " + k[:70])

    return 0


if __name__ == "__main__":
    sys.exit(main())
