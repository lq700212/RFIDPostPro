# -*- coding: utf-8 -*-
"""
清理语言包里的过期键（键清单里已不存在的条目）。

【为什么要清】改了文案（例如把拼接句换成整句模板）后，旧键就成了垃圾：
它们永远查不到，白占体积，而且会让校验报"多余键"，掩盖真正的问题。

【安全性】只删「键清单里没有」的条目，绝不碰清单内的键。
"""

import io
import json
import os

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
I18N = os.path.join(ROOT, "src", "RFIDPostPro.App", "Assets", "i18n")


def main():
    keys_doc = json.load(io.open(os.path.join(I18N, "_keys.json"), encoding="utf-8"))
    valid = set(keys_doc["strings"].keys())

    for name in sorted(os.listdir(I18N)):
        if not name.endswith(".json") or name.startswith("_"):
            continue

        path = os.path.join(I18N, name)
        doc = json.load(io.open(path, encoding="utf-8"))
        strings = doc.get("strings", {})

        stale = [k for k in strings if k not in valid]
        if not stale:
            print("%-10s 无过期键" % name[:-5])
            continue

        for k in stale:
            del strings[k]

        with io.open(path, "w", encoding="utf-8", newline="\n") as f:
            json.dump(doc, f, ensure_ascii=False, indent=2)
            f.write("\n")

        print("%-10s 清理 %d 条" % (name[:-5], len(stale)))
        for k in stale[:5]:
            print("   - " + k.replace("\n", "\\n")[:80])

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
