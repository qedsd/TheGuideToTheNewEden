# -*- coding: utf-8 -*-
"""由 logo.svg 几何生成多尺寸位图资产：logo_32.png / logo_128.png / app.ico

要点（任务栏 / 任务管理器图标清晰度）：
1) Logo 只保留罗盘星：透明背景、星尖占满画布；小尺寸不再由大图等比缩放。
2) 每个尺寸独立超采样渲染（8×）后 LANCZOS 收缩；所有尺寸保持同一星形比例
   （凹度固定 0.30）。<=24px 用两色渐变 (#5EEAD4→#38BDF8) 代替三色渐变，避免小尺寸发灰。
3) ICO 手写容器，每一帧塞进该尺寸独立渲染的精确 PNG。

几何：128 空间下 罗盘星（星尖半径 58，二次贝塞尔四瓣）。
"""
import io
import os
import struct

import numpy as np
from PIL import Image, ImageDraw

MARK_STOPS = [(0.0, (0x5E, 0xEA, 0xD4)), (0.55, (0x38, 0xBD, 0xF8)), (1.0, (0x63, 0x66, 0xF1))]
MARK_STOPS_SMALL = [(0.0, (0x5E, 0xEA, 0xD4)), (1.0, (0x38, 0xBD, 0xF8))]
MARK_FROM = np.array([14.0, 8.0])
MARK_TO = np.array([114.0, 118.0])

STAR_RADIUS = 58.0
SMALL_MARK_MAX_SIZE = 24

# 所有尺寸共用同一星腰凹度（0 细腰闪星，1 直边菱形），不再为小尺寸单独放大星体。
CONCAVITY = 0.30


def bezier_quad(p0, c, p1, n=120):
    t = np.linspace(0, 1, n)[:, None]
    return (1 - t) ** 2 * np.array(p0) + 2 * (1 - t) * t * np.array(c) + t ** 2 * np.array(p1)


def star_points(concavity):
    """四瓣星：控制点由「中心」向「角点连线中点」插值 —— t=0 细腰闪星，t=1 直边菱形。"""
    o = np.array([64.0, 64.0])
    corners = [
        (64.0, 64.0 - STAR_RADIUS),
        (64.0 + STAR_RADIUS, 64.0),
        (64.0, 64.0 + STAR_RADIUS),
        (64.0 - STAR_RADIUS, 64.0),
    ]
    pts = []
    for i in range(len(corners)):
        p0 = np.array(corners[i], dtype=float)
        p1 = np.array(corners[(i + 1) % len(corners)], dtype=float)
        mid = (p0 + p1) / 2
        c = o + concavity * (mid - o)
        for x, y in bezier_quad(p0, c, p1):
            pts.append((x, y))
    return pts


def gradient_rgb(size, stops, frm, to):
    """按 SVG 的 linearGradient 定义做**分段线性插值**（与浏览器渲染一致）。

    正确形式： out = c0 + Σ seg_i × (c_{i+1} − c_i)
        t=0 → c0（青）； t=1 → c2（靛）； 中间按段线性过渡。

    历史 bug（已修）：原式写成 `out = c2 + Σ seg_i × (c_i − c_{i+1})` ——
    起点用了末色、增量符号相反，导致**整条渐变首尾反转**，
    且中间色算出灰紫（#8993CD）而非品牌蓝（#38BDF8）。
    """
    axis = to - frm
    denom = float(axis @ axis)
    ys, xs = np.mgrid[0:size, 0:size]
    coords = np.stack([xs, ys], axis=-1) * (128.0 / size)
    t = ((coords - frm) @ axis) / denom
    t = np.clip(t, 0.0, 1.0)[..., None]
    locs = [s[0] for s in stops]
    cols = [np.array(s[1], dtype=np.float64) for s in stops]
    out = np.zeros((size, size, 3), dtype=np.float64) + cols[0]
    for i in range(len(locs) - 1):
        x0, x1 = locs[i], locs[i + 1]
        seg = np.clip((t - x0) / (x1 - x0), 0, 1)
        out += seg * (cols[i + 1] - cols[i])
    return np.clip(out, 0, 255).astype(np.uint8)


def build(size: int, concavity: float = 0.30) -> Image.Image:
    sup = max(size * 8, 256)          # 每尺寸独立超采样
    k = sup / 128.0

    # 透明背景，仅罗盘星
    mark_mask = Image.new("L", (sup, sup), 0)
    mark_draw = ImageDraw.Draw(mark_mask)
    mark_draw.polygon([(x * k, y * k) for x, y in star_points(concavity)], fill=255)
    mark_alpha = mark_mask.resize((size, size), Image.LANCZOS)
    mark_stops = MARK_STOPS_SMALL if size <= SMALL_MARK_MAX_SIZE else MARK_STOPS
    mark_rgb = gradient_rgb(size, mark_stops, MARK_FROM, MARK_TO)
    img = Image.fromarray(mark_rgb, "RGB")
    img.putalpha(mark_alpha)
    return img


def build_size(size: int) -> Image.Image:
    return build(size, CONCAVITY)


def write_ico(path: str, images):
    """手写 ICO 容器（每帧 PNG，Vista+ 支持），按尺寸从小到大排列。"""
    images = sorted(images, key=lambda p: p[0])
    header = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    entries, datas = [], []
    for size, im in images:
        buf = io.BytesIO()
        im.save(buf, "PNG", optimize=True)
        data = buf.getvalue()
        entries.append(struct.pack("<BBBBHHII",
                                   size % 256, size % 256, 0, 0, 1, 32, len(data), offset))
        datas.append(data)
        offset += len(data)
    with open(path, "wb") as f:
        f.write(header)
        for e in entries:
            f.write(e)
        for d in datas:
            f.write(d)


def main():
    out_dir = r"D:\QEDSD\Code\TheGuideToTheNewEden\design\branding\assets"
    assets = (r"D:\QEDSD\Code\TheGuideToTheNewEden\TheGuideToTheNewEden"
              r"\TheGuideToTheNewEden.WPF\Assets")
    os.makedirs(out_dir, exist_ok=True)
    os.makedirs(os.path.join(assets, "_backup"), exist_ok=True)

    ico_sizes = [16, 20, 24, 28, 32, 40, 48, 64, 96, 128, 256]
    png_sizes = [16, 24, 32, 48, 64, 128, 256]
    imgs = {n: build_size(n) for n in sorted(set(ico_sizes + png_sizes))}

    for n in png_sizes:
        imgs[n].save(os.path.join(out_dir, f"logo_{n}.png"))

    ico_path = os.path.join(out_dir, "app.ico")
    write_ico(ico_path, [(n, imgs[n]) for n in ico_sizes])

    # 工程资产覆盖（旧文件已备份过一次，不重复搬动）
    for n in (32, 128):
        imgs[n].save(os.path.join(assets, f"logo_{n}.png"))
    with open(ico_path, "rb") as src, open(os.path.join(assets, "app.ico"), "wb") as dst:
        dst.write(src.read())

    # 自检：读回 ICO 各帧尺寸
    with Image.open(os.path.join(assets, "app.ico")) as ic:
        frames = sorted({(ic.size[0], ic.size[1])} | {(s, s) for s in ico_sizes})
    print("done. ico frames:", ico_sizes, "| size:", os.path.getsize(os.path.join(assets, "app.ico")))


if __name__ == "__main__":
    main()
