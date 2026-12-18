# -*- coding: utf-8 -*-
"""
藏语语言包合并器。

把各批（bo_part1.py / bo_part2.py …）的映射合并进 bo-CN.json。
未覆盖的键保留中文原文（界面会显示中文，不会空白），便于分批推进与验收。

【用法】
python tools\\i18n\\build_bo.py
"""

import io
import json
import os
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
I18N = os.path.join(ROOT, "src", "RFIDPostPro.App", "Assets", "i18n")
TARGET = os.path.join(I18N, "bo-CN.json")

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

COMMENT = (
    "བོད་ཡིག (bo-CN). ལྡེ་ཚིག = རྒྱ་ཡིག་སླ་བསྡུས་ཀྱི་མ་ཡིག (གཞི་རྩའི་སྐད་ཡིག). "
    "བསྒྱུར་མེད་ཀྱི་ལྡེ་ཚིག་རང་བཞིན་གྱིས་རྒྱ་ཡིག་མ་ཡིག་ལ་ལོག་ངེས. "
    "{0} {1} {n} སོགས་ཀྱི་གནས་ཚུལ་མི་འགྱུར་བར་ཉར་རོགས. "
    "ཡིག་ཆ་འདི་ tools/i18n/build_bo.py ཀྱིས་བཟོས་པ་ཡིན."
)


def main():
    keys_doc = json.load(io.open(os.path.join(I18N, "_keys.json"), encoding="utf-8"))
    all_keys = list(keys_doc.get("strings", {}).keys())

    merged = {}

    for name in ("bo_part1", "bo_part2", "bo_part3", "bo_part4", "bo_part5"):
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

    valid = {}
    unknown = []
    for key, value in merged.items():
        if key in keys_doc["strings"]:
            valid[key] = value
        else:
            unknown.append(key)

    strings = {}
    for key in all_keys:
        strings[key] = valid.get(key, key)

    payload = {
        "_comment": COMMENT,
        "_language": "bo-CN",
        "strings": strings,
    }

    with io.open(TARGET, "w", encoding="utf-8", newline="\n") as f:
        json.dump(payload, f, ensure_ascii=False, indent=2)
        f.write("\n")

    print("已生成 %s" % os.path.relpath(TARGET, ROOT))
    print("已翻译 %d / %d 条 (%.1f%%)"
          % (len(valid), len(all_keys), 100.0 * len(valid) / max(1, len(all_keys))))
    if unknown:
        print("!! 译文表里有 %d 条键不在清单中（已忽略）" % len(unknown))

    return 0


if __name__ == "__main__":
    sys.exit(main())
