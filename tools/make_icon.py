"""生成 app.ico（方案 E 品牌图标：紫罗兰 → 霓虹青渐变圆角方块 + 白色 RFID 波纹）。

用法：python make_icon.py
输出：
  · src/RFIDPostPro.App/Assets/app.ico    多尺寸 16/24/32/48/64/128/256
  · src/RFIDPostPro.App/Assets/app-64.png 界面用 64px PNG（顶栏品牌徽标等）

为什么用脚本生成而不是找现成图：
  · 设计稿方案 E 的主色是 #A78BFA → #22D3EE 渐变，现成图标配色对不上；
  · 图标要包含 7 个尺寸（Windows 任务栏/资源管理器/Alt+Tab 各取不同尺寸），
    手工导出容易漏；
  · 脚本可重跑，改配色只改常量。
为什么另出 PNG：
  · exe / 快捷方式 / 窗口图标统一走 app.ico；
  · 界面里的 Image 直接显示 .ico 时 WPF 会取最大帧再缩放，26px 下偏糊，
    用同一张图的 64px PNG 渲染更清晰，视觉与任务栏图标完全一致。
"""
import os
import struct

from PIL import Image, ImageDraw

OUT = r"E:\Project\RFIDPostPro\src\RFIDPostPro.App\Assets\app.ico"
OUT_PNG = r"E:\Project\RFIDPostPro\src\RFIDPostPro.App\Assets\app-64.png"
SIZES = [16, 24, 32, 48, 64, 128, 256]

# 方案 E 品牌色（Docs/ui_design_mockups.html: --badgegrad）
C1 = (139, 92, 246)    # #8B5CF6 紫
C2 = (34, 211, 238)    # #22D3EE 青


def lerp(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(3))


def make(size):
    ss = 4  # 超采样，保证小尺寸不锯齿
    w = size * ss
    img = Image.new("RGBA", (w, w), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    # 圆角方块（半径 = 边长 22%）
    r = int(w * 0.22)
    # 渐变填充：逐行画横向渐变条，再用圆角蒙版裁切
    grad = Image.new("RGBA", (w, w), (0, 0, 0, 0))
    gd = ImageDraw.Draw(grad)
    for y in range(w):
        for_t = y / max(1, w - 1)
        for x in range(0, w, max(1, w // 64)):
            xt = x / max(1, w - 1)
            t = (for_t + xt) / 2.0
            gd.rectangle([x, y, x + max(1, w // 64), y + 1], fill=lerp(C1, C2, t) + (255,))

    mask = Image.new("L", (w, w), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, w - 1, w - 1], radius=r, fill=255)
    img.paste(grad, (0, 0), mask)

    # RFID 波纹：三道同心弧（从左上角发散的信号波）
    lw = max(2, int(w * 0.055))
    cx, cy = int(w * 0.30), int(w * 0.70)
    for i, radius_ratio in enumerate((0.18, 0.31, 0.44)):
        rad = int(w * radius_ratio)
        d.arc([cx - rad, cy - rad, cx + rad, cy + rad],
              start=270, end=360, fill=(255, 255, 255, 235 - i * 35), width=lw)

    # 中心标签点
    dot = max(3, int(w * 0.075))
    d.ellipse([cx - dot, cy - dot, cx + dot, cy + dot], fill=(255, 255, 255, 255))

    return img.resize((size, size), Image.LANCZOS)


def main():
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    imgs = [make(s) for s in SIZES]
    imgs[-1].save(OUT, format="ICO", sizes=[(s, s) for s in SIZES])
    print("written:", OUT, "sizes:", SIZES)
    # 界面用同一张图的 64px PNG（26px 徽标缩下来清晰，且与任务栏图标同源）
    imgs[SIZES.index(64)].save(OUT_PNG, format="PNG")
    print("written:", OUT_PNG)


if __name__ == "__main__":
    main()
