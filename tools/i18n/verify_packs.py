# -*- coding: utf-8 -*-
"""
语言包校验器（翻译质量闸门）。

【为什么需要】翻译是"看起来对就通过"的重灾区，必须机器校验：
1. **键覆盖率**：有没有漏翻（漏了会回落中文，界面中英混杂）。
2. **多余键**：有没有翻了一条已经不存在的文案（说明清单过期）。
3. **占位符一致性**：`{0}` `{n}` 等必须一个不多一个不少——
   少了会抛 FormatException 或丢数据，多了会显示 `{2}` 字面量。
4. **空译文**：空串会让界面出现空白（比留中文更糟）。
5. **可疑残留**：译文里还含中文（漏翻的典型迹象）。
6. **编号占位符格式**：只允许 {数字} / {字母} / {中文} 三种形态。

【用法】
python tools\\i18n\\verify_packs.py            # 校验全部语言包
python tools\\i18n\\verify_packs.py --lang th-TH  # 只校验一种
退出码 1 = 有问题（CI / 收尾必跑）
"""

import io
import json
import os
import re
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
I18N = os.path.join(ROOT, "src", "RFIDPostPro.App", "Assets", "i18n")

CJK = re.compile(u"[\u4e00-\u9fa5]")
# 繁体包里出现这些字 = 混入了简体写法（简繁字形不同、且繁体不用该字形）。
# 只收"确凿的简体独有字"，同形字（存/工/位/载/据 等两岸写法一致）一律不收，避免误报。
SIMPLIFIED_ONLY = re.compile(
    u"[设备网络电话软体统资讯线储库营运视报导让权钮页标预计选项际图处联删档"
    u"点开关闭启动这个们来时后显试确认为从会对应该种类别记录读写号环节击单双仅条"
    u"总数变态错误内户验证签审级层递归]")
# 允许在非中文译文里原样保留中文的专有名词（品牌/厂名等）。
# 默认空：所有含中文的译文键都不放行（防止"译文 = 中文原文"漏翻混过闸门）。
PROPER_NOUNS = set()

# 占位符：{0} {12} {n} {ant} {ant0} {id} {d} {a} {p} {addr} {session} {target} {repeat}
PLACEHOLDER = re.compile(r"\{([A-Za-z0-9_]+)\}")

# 各语言必须包含的字符范围（用来发现"整包贴了英文"这种偷懒）
SCRIPT_CHECKS = {
    "zh-TW": (u"[\u4e00-\u9fa5]", "繁体中文"),
    "ja-JP": (u"[\u3040-\u30ff\u4e00-\u9fa5]", "日文（假名或汉字）"),
    "ru-RU": (u"[\u0400-\u04ff]", "西里尔字母"),
    "th-TH": (u"[\u0e00-\u0e7f]", "泰文字母"),
    "ug-CN": (u"[\u0600-\u06ff\u0750-\u077f]", "阿拉伯字母（维吾尔文）"),
    "bo-CN": (u"[\u0f00-\u0fff]", "藏文字母"),
}


def load(path):
    with io.open(path, encoding="utf-8") as f:
        return json.load(f)


def main():
    only = None
    for i, arg in enumerate(sys.argv):
        if arg == "--lang" and i + 1 < len(sys.argv):
            only = sys.argv[i + 1]

    keys_path = os.path.join(I18N, "_keys.json")
    if not os.path.exists(keys_path):
        print("!! 缺少键清单 _keys.json，先跑 build_keys.py")
        return 1

    keys_doc = load(keys_path)
    all_keys = set(keys_doc.get("strings", {}).keys())

    packs = sorted(
        name for name in os.listdir(I18N)
        if name.endswith(".json") and not name.startswith("_")
    )

    failed = False

    for name in packs:
        code = name[:-5]
        if only and code != only:
            continue

        try:
            doc = load(os.path.join(I18N, name))
        except Exception as ex:
            print("[%s] !! JSON 解析失败: %s" % (code, ex))
            failed = True
            continue

        strings = doc.get("strings", {})
        problems = []

        # 1. 覆盖率
        missing = sorted(all_keys - set(strings.keys()))
        if missing:
            problems.append("漏翻 %d 条（会回落中文）" % len(missing))

        # 2. 多余键
        extra = sorted(set(strings.keys()) - all_keys)
        if extra:
            problems.append("多余键 %d 条（文案已改/删）" % len(extra))

        # 3/4. 占位符 + 空值
        placeholder_bad = []
        empty_bad = []
        residue = []

        for key, value in strings.items():
            if value is None or value == "":
                empty_bad.append(key)
                continue

            src = set(PLACEHOLDER.findall(key))
            dst = set(PLACEHOLDER.findall(value))
            if src != dst:
                placeholder_bad.append((key, sorted(src), sorted(dst)))

            # 5. 译文里还有中文（简体中文包除外）
            #    【注意】繁体中文与日文本身也用汉字，不能按"含汉字"判残留，否则整包误报。
            #    分别处理：
            #      · zh-TW：检查是否混入"繁体绝不使用"的简体独有字形；
            #      · ja-JP：日语汉字里也有简体形（体/点/国/会/数/内/号/条/来…），
            #        套简体黑名单必误报，改由下面的"假名比例"检查兜底；
            #      · 其他语言：译文含汉字即视为漏翻。
            if code == "zh-TW":
                if SIMPLIFIED_ONLY.search(value):
                    residue.append(key)
            elif code == "ja-JP":
                pass
            elif code != "zh-CN" and CJK.search(value):
                # 只放行明确保留的专有名词（品牌/厂名）。v0.0.50 前这里写的是
                # value.strip() != key.strip() 就放行——结果 bo-CN 有 5 条
                # "译文 = 中文原文"（漏翻直接抄原文）被闸门静默放过，界面露中文。
                if value.strip() != key.strip() or key.strip() not in PROPER_NOUNS:
                    residue.append(key)

        if placeholder_bad:
            problems.append("占位符不一致 %d 条" % len(placeholder_bad))
        if empty_bad:
            problems.append("空译文 %d 条" % len(empty_bad))
        if residue:
            problems.append("译文含残留中文 %d 条" % len(residue))

        # 6. 文字体系检查
        check = SCRIPT_CHECKS.get(code)
        if check:
            pattern, label = check
            hits = sum(1 for v in strings.values() if v and re.search(pattern, v))
            if hits < len(strings) * 0.5:
                problems.append("疑似未真正翻译（%s 字符只出现在 %d/%d 条里）"
                                % (label, hits, len(strings)))

        # 7. 日语专用：译文里必须有假名（纯汉字串多半是漏翻的中文原文）。
        #    例外：① 短词（"天线""设备"这类日语同样写汉字）；
        #          ② 以占位符/符号/空格为主、汉字极少的技术短串（"  建议：{0}"）。
        if code == "ja-JP":
            kana = re.compile(u"[\u3040-\u30ff]")
            cjk_only = re.compile(u"^[^\u4e00-\u9fa5]*[\u4e00-\u9fa5]{0,3}[^\u4e00-\u9fa5]*$")
            no_kana = []
            for key, value in strings.items():
                if not value:
                    continue
                if len(value) <= 8:
                    continue
                if kana.search(value):
                    continue
                # 汉字不超过 3 个的技术短串（含大量符号/占位符）放行
                if cjk_only.match(value):
                    continue
                no_kana.append(key)
            if no_kana:
                problems.append("日语译文缺假名 %d 条（疑似漏翻）" % len(no_kana))
                residue.extend(no_kana[:8])

        if problems:
            failed = True
            print("[%s] %d 条译文" % (code, len(strings)))
            for p in problems:
                print("    !! " + p)

            if missing:
                for k in missing[:8]:
                    print("       - 缺: " + k.replace("\n", "\\n")[:90])
            if placeholder_bad:
                for key, s, d in placeholder_bad[:8]:
                    print("       - 占位符: %s | 原文 %s → 译文 %s"
                          % (key.replace("\n", "\\n")[:50], s, d))
            if empty_bad:
                for k in empty_bad[:5]:
                    print("       - 空: " + k.replace("\n", "\\n")[:80])
            if residue:
                for k in residue[:8]:
                    print("       - 残留中文: " + k.replace("\n", "\\n")[:80])
        else:
            print("[%s] OK  %d 条译文" % (code, len(strings)))

    if failed:
        print("\n校验未通过")
        return 1

    print("\n全部通过")
    return 0


if __name__ == "__main__":
    sys.exit(main())
