# -*- coding: utf-8 -*-
"""
把「下拉固定项」的键永久并入键清单（并补齐各语言译文）。

【为什么要单独一个脚本】
这些词条出现在 `new LocalizedOption("哨兵", "显示原文")` 里，
而 `build_keys.py` 重跑时会按扫描结果重建清单，把它们冲掉。
所以必须在 build_keys 之后再补一次（或者让 build_keys 识别这种写法）。

这里采用「build_keys 后置补丁」的方式：脚本幂等，可重复执行。
"""

import io
import json
import os

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
I18N = os.path.join(ROOT, "src", "RFIDPostPro.App", "Assets", "i18n")

# 中文原文 → 各语言
LABELS = {
    "全部级别": {
        "en-US": "All levels", "zh-TW": "全部等級", "ja-JP": "すべてのレベル",
        "ru-RU": "Все уровни", "th-TH": "ทุกระดับ",
        "ug-CN": "بارلىق دەرىجە", "bo-CN": "རིམ་པ་ཚང་མ",
    },
    "全部工位": {
        "en-US": "All stations", "zh-TW": "全部工位", "ja-JP": "すべての工位",
        "ru-RU": "Все посты", "th-TH": "ทุกสถานี",
        "ug-CN": "بارلىق بېكەت", "bo-CN": "ལས་གནས་ཚང་མ",
    },
    "全部结果": {
        "en-US": "All results", "zh-TW": "全部結果", "ja-JP": "すべての結果",
        "ru-RU": "Все результаты", "th-TH": "ทุกผลลัพธ์",
        "ug-CN": "بارلىق نەتىجە", "bo-CN": "འབྲས་བུ་ཚང་མ",
    },
    "全部方向": {
        "en-US": "All directions", "zh-TW": "全部方向", "ja-JP": "すべての方向",
        "ru-RU": "Все направления", "th-TH": "ทุกทิศทาง",
        "ug-CN": "بارلىق يۆنىلىش", "bo-CN": "ཕྱོགས་ཚང་མ",
    },
    "全部设备": {
        "en-US": "All devices", "zh-TW": "全部裝置", "ja-JP": "すべてのデバイス",
        "ru-RU": "Все устройства", "th-TH": "อุปกรณ์ทั้งหมด",
        "ug-CN": "بارلىق ئۈسكۈنە", "bo-CN": "ཐབས་ཆས་ཚང་མ",
    },
    "仅发送": {
        "en-US": "Sent only", "zh-TW": "僅傳送", "ja-JP": "送信のみ",
        "ru-RU": "Только отправка", "th-TH": "เฉพาะส่ง",
        "ug-CN": "پەقەت ئەۋەتىش", "bo-CN": "སྐུར་བ་ཁོ་ན",
    },
    "仅接收": {
        "en-US": "Received only", "zh-TW": "僅接收", "ja-JP": "受信のみ",
        "ru-RU": "Только приём", "th-TH": "เฉพาะรับ",
        "ug-CN": "پەقەت قوبۇل قىلىش", "bo-CN": "ལེན་པ་ཁོ་ན",
    },
    # 工位状态（MainOverviewViewModel 的分支字面量）
    "停用": {
        "en-US": "Disabled", "zh-TW": "停用", "ja-JP": "無効",
        "ru-RU": "Отключено", "th-TH": "ปิดใช้",
        "ug-CN": "چەكلەنگەن", "bo-CN": "སྤྱོད་མི་ཆོག",
    },
    "在读": {
        "en-US": "Reading", "zh-TW": "在讀", "ja-JP": "読取中",
        "ru-RU": "Чтение", "th-TH": "กำลังอ่าน",
        "ug-CN": "ئوقۇۋاتىدۇ", "bo-CN": "ཀློག་བཞིན",
    },
    "未接入": {
        "en-US": "Not connected", "zh-TW": "未接入", "ja-JP": "未接続",
        "ru-RU": "Не подключено", "th-TH": "ยังไม่เชื่อมต่อ",
        "ug-CN": "ئۇلانمىغان", "bo-CN": "མ་མཐུད",
    },
    "超时": {
        "en-US": "Timed out", "zh-TW": "逾時", "ja-JP": "タイムアウト",
        "ru-RU": "Тайм-аут", "th-TH": "หมดเวลา",
        "ug-CN": "ۋاقتى ئۆتتى", "bo-CN": "དུས་ཚོད་བརྒལ",
    },
    "停滯": {
        "en-US": "Stalled", "zh-TW": "停滯", "ja-JP": "停滞",
        "ru-RU": "Застой", "th-TH": "ค้าง",
        "ug-CN": "توختاپ قالدى", "bo-CN": "འགག་པ",
    },
    "点击开始采集": {
        "en-US": "Click to start collecting", "zh-TW": "點擊開始擷取",
        "ja-JP": "クリックで収集開始", "ru-RU": "Нажмите, чтобы начать сбор",
        "th-TH": "คลิกเพื่อเริ่มเก็บข้อมูล", "ug-CN": "چېكىپ يىغىشنى باشلاڭ",
        "bo-CN": "མནན་ནས་བསྡུ་ལེན་འགོ་འཛུགས",
    },
    "点击暂停采集": {
        "en-US": "Click to pause collecting", "zh-TW": "點擊暫停擷取",
        "ja-JP": "クリックで収集を一時停止", "ru-RU": "Нажмите, чтобы приостановить сбор",
        "th-TH": "คลิกเพื่อหยุดเก็บข้อมูลชั่วคราว", "ug-CN": "چېكىپ يىغىشنى توختىتىڭ",
        "bo-CN": "མནན་ནས་བསྡུ་ལེན་མཚམས་འཇོག",
    },
    "采集中": {
        "en-US": "Collecting", "zh-TW": "擷取中", "ja-JP": "収集中",
        "ru-RU": "Сбор данных", "th-TH": "กำลังเก็บข้อมูล",
        "ug-CN": "يىغىۋاتىدۇ", "bo-CN": "བསྡུ་བཞིན",
    },
    "已停止": {
        "en-US": "Stopped", "zh-TW": "已停止", "ja-JP": "停止中",
        "ru-RU": "Остановлено", "th-TH": "หยุดแล้ว",
        "ug-CN": "توختىدى", "bo-CN": "བཀག་ཟིན",
    },
    "断线": {
        "en-US": "Offline", "zh-TW": "斷線", "ja-JP": "切断",
        "ru-RU": "Нет связи", "th-TH": "ขาดการเชื่อมต่อ",
        "ug-CN": "ئۈزۈلگەن", "bo-CN": "ཆད་པ",
    },
    "空闲": {
        "en-US": "Idle", "zh-TW": "閒置", "ja-JP": "待機",
        "ru-RU": "Простой", "th-TH": "ว่าง",
        "ug-CN": "بوش", "bo-CN": "སྟོང་པ",
    },
}

LANGS = ("en-US", "zh-TW", "ja-JP", "ru-RU", "th-TH", "ug-CN", "bo-CN")


def main():
    keys_path = os.path.join(I18N, "_keys.json")
    keys_doc = json.load(io.open(keys_path, encoding="utf-8"))
    strings = keys_doc["strings"]

    added = 0
    for key in LABELS:
        if key not in strings:
            strings[key] = key
            added += 1

    if added:
        keys_doc["count"] = len(strings)
        with io.open(keys_path, "w", encoding="utf-8", newline="\n") as f:
            json.dump(keys_doc, f, ensure_ascii=False, indent=1)
            f.write("\n")
    print("键清单补入 %d 条，现共 %d 条" % (added, len(strings)))

    for lang in LANGS:
        path = os.path.join(I18N, lang + ".json")
        doc = json.load(io.open(path, encoding="utf-8"))
        doc_strings = doc.setdefault("strings", {})

        n = 0
        for key, translations in LABELS.items():
            value = translations.get(lang)
            if value and doc_strings.get(key) != value:
                doc_strings[key] = value
                n += 1

        with io.open(path, "w", encoding="utf-8", newline="\n") as f:
            json.dump(doc, f, ensure_ascii=False, indent=2)
            f.write("\n")
        print("%-8s 补入 %d 条" % (lang, n))

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
