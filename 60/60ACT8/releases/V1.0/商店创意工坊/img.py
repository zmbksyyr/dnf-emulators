"""DNF ImgV2（Neople Img File）解析 / 解码 / 同长度原位帧替换。

ImgV2 布局（本项目实测）：
    +0..15   'Neople Img File\\0'
    +16      int32 index_len      无 link 帧时 = count*36
    +24      int32 ver            == 2
    +28      int32 count
    +32      帧索引区；普通帧 36 字节（9×int32）：type, comp, w, h, size(slot), kx, ky, mw, mh
             link 帧 type=0x11 只占 8 字节，不占像素槽
    +32+index_len  像素区：各帧按顺序连续存放，每帧压缩后占 slot 字节

像素格式：type 14 = ARGB1555（2B/px，<H，bit15=alpha）
         type 16 = BGRA8888（4B/px，顺序 B,G,R,A）
comp=6 = zlib。
规则（来自项目实测）：只允许同长度原位替换 —— slot 不变、img 长度不变、NPK 长度不变；
压缩后 zlen <= slot，不足用 \\x00 补满。
"""
from __future__ import annotations

import struct
import zlib
from dataclasses import dataclass
from typing import List, Optional

from PIL import Image

TYPE_ARGB1555 = 14
TYPE_BGRA8888 = 16
TYPE_LINK = 0x11


@dataclass
class Frame:
    idx: int
    type: int
    comp: int
    w: int
    h: int
    slot: int
    kx: int
    ky: int
    mw: int
    mh: int
    hdr_off: int
    pix_off: int


def parse_img(blob: bytes) -> List[Frame]:
    if not blob[:15].startswith(b"Neople Img File"):
        raise ValueError("不是 Neople Img File")
    il = struct.unpack_from("<i", blob, 16)[0]
    ver = struct.unpack_from("<i", blob, 24)[0]
    cnt = struct.unpack_from("<i", blob, 28)[0]
    if ver != 2:
        raise ValueError(f"只支持 ImgV2，当前 ver={ver}")
    frames: List[Frame] = []
    pos, pix = 32, 32 + il
    for i in range(cnt):
        if struct.unpack_from("<i", blob, pos)[0] == TYPE_LINK:
            pos += 8
            continue
        t, comp, w, h, slot, kx, ky, mw, mh = struct.unpack_from("<9i", blob, pos)
        frames.append(Frame(i, t, comp, w, h, slot, kx, ky, mw, mh, pos, pix))
        pos += 36
        pix += slot
    return frames


def get_frame(blob: bytes, idx: int) -> Frame:
    for f in parse_img(blob):
        if f.idx == idx:
            return f
    raise KeyError(f"帧 {idx} 不存在")


def _decode_pixels(raw: bytes, ftype: int, w: int, h: int) -> Image.Image:
    n = w * h
    if ftype == TYPE_ARGB1555:
        if len(raw) < n * 2:
            raise ValueError("ARGB1555 数据不足")
        out = bytearray(n * 4)
        for i in range(n):
            v = raw[i * 2] | (raw[i * 2 + 1] << 8)
            a = 255 if (v & 0x8000) else 0
            r = (v >> 10) & 0x1F
            g = (v >> 5) & 0x1F
            b = v & 0x1F
            out[i * 4:i * 4 + 4] = bytes((r * 255 // 31, g * 255 // 31, b * 255 // 31, a))
        return Image.frombuffer("RGBA", (w, h), bytes(out), "raw", "RGBA", 0, 1)
    if ftype == TYPE_BGRA8888:
        if len(raw) < n * 4:
            raise ValueError("BGRA 数据不足")
        return Image.frombuffer("RGBA", (w, h), raw, "raw", "BGRA", 0, 1)
    raise ValueError(f"不支持的帧像素格式 type={ftype}")


def _encode_pixels(im: Image.Image, ftype: int) -> bytes:
    im = im.convert("RGBA")
    if im.size != (28, 28):
        raise ValueError(f"图标/地面贴图必须是 28x28，当前 {im.size}")
    px = im.load()
    w, h = im.size
    if ftype == TYPE_ARGB1555:
        out = bytearray(w * h * 2)
        for y in range(h):
            for x in range(w):
                r, g, b, a = px[x, y]
                v = 0
                if a >= 128:
                    v = 0x8000 | ((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3)
                i = (y * w + x) * 2
                out[i] = v & 0xFF
                out[i + 1] = (v >> 8) & 0xFF
        return bytes(out)
    if ftype == TYPE_BGRA8888:
        out = bytearray(w * h * 4)
        for y in range(h):
            for x in range(w):
                r, g, b, a = px[x, y]
                i = (y * w + x) * 4
                out[i:i + 4] = bytes((b, g, r, a))
        return bytes(out)
    raise ValueError(f"不支持的像素格式 type={ftype}")


def decode_frame(blob: bytes, idx: int) -> Image.Image:
    f = get_frame(blob, idx)
    raw = zlib.decompress(blob[f.pix_off:f.pix_off + f.slot])
    return _decode_pixels(raw, f.type, f.w, f.h)


def patch_frame(blob: bytes, idx: int, im: Image.Image, ground: bool = False) -> tuple:
    """同长度原位替换一帧像素。返回 (新 blob, zlen, slot)。blob 长度不变。"""
    f = get_frame(blob, idx)
    if f.comp != 6:
        raise ValueError(f"帧 comp={f.comp} 不是 zlib(6)")
    if ground:
        # 地面帧统一用 BGRA8888 + 模板帧头 (16,6,28,28,slot,3,3,36,34)
        ftype, kx, ky, mw, mh = TYPE_BGRA8888, 3, 3, 36, 34
    else:
        ftype, kx, ky, mw, mh = f.type, f.kx, f.ky, f.mw, f.mh
    raw = _encode_pixels(im, ftype)
    z = zlib.compress(raw, 9)
    if len(z) > f.slot:
        raise ValueError(f"压缩后 {len(z)} B 超过原帧槽 {f.slot} B，不能改槽(铁律)，请简化图像")
    out = bytearray(blob)
    if ground:
        out[f.hdr_off:f.hdr_off + 36] = struct.pack(
            "<9i", TYPE_BGRA8888, 6, 28, 28, f.slot, kx, ky, mw, mh)
    out[f.pix_off:f.pix_off + f.slot] = z + b"\x00" * (f.slot - len(z))
    assert len(out) == len(blob)
    return bytes(out), len(z), f.slot


# --------------------------------------------------------------- 截图/PNG -> 28x28 图标
def _bg_color(im: Image.Image):
    import numpy as np
    a = np.asarray(im.convert("RGB")).astype(np.int16)
    h, w, _ = a.shape
    corners = np.array([a[0, 0], a[0, w - 1], a[h - 1, 0], a[h - 1, w - 1]])
    return np.median(corners, axis=0)


def trim_to_content(im: Image.Image, tol: int = 24) -> Image.Image:
    """按四角背景色去掉纯色边框，返回内容包围盒。找不到内容则原样返回。"""
    import numpy as np
    rgba = im.convert("RGBA")
    a = np.asarray(rgba).astype(np.int16)
    bg = _bg_color(rgba)
    diff = np.abs(a[:, :, :3] - bg).max(axis=2)
    mask = (diff > tol) | (a[:, :, 3] > 8)
    ys, xs = np.where(mask)
    if len(xs) == 0:
        return rgba
    x0, x1 = int(xs.min()), int(xs.max()) + 1
    y0, y1 = int(ys.min()), int(ys.max()) + 1
    return rgba.crop((x0, y0, x1, y1))


def key_background(im: Image.Image, tol: int = 24) -> Image.Image:
    """把与四角背景色接近的像素变透明（截图的深色槽底/纯色底）。"""
    import numpy as np
    rgba = im.convert("RGBA").copy()
    a = np.asarray(rgba).astype(np.int16)
    bg = _bg_color(rgba)
    diff = np.abs(a[:, :, :3] - bg).max(axis=2)
    out = np.asarray(rgba).copy()
    out[diff <= tol, 3] = 0
    return Image.fromarray(out, "RGBA")


def quantize_argb1555(im: Image.Image) -> Image.Image:
    """把 RGBA 图量化成 ARGB1555（客户端 type14 的真实显示效果），返回 RGBA 以便预览/再编码。"""
    im = im.convert("RGBA")
    w, h = im.size
    px = im.load()
    out = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    po = out.load()
    for y in range(h):
        for x in range(w):
            r, g, b, a = px[x, y]
            if a >= 128:
                po[x, y] = ((r >> 3) * 255 // 31, (g >> 3) * 255 // 31, (b >> 3) * 255 // 31, 255)
            else:
                po[x, y] = (0, 0, 0, 0)
    return out


def prepare_icon(im: Image.Image, size: int = 28, quant: str = "1555",
                 keybg: bool = False, key_tol: int = 24,
                 strip_bg: bool = False, erode: int = 0, defringe: int = 0,
                 keep_main: bool = False) -> Image.Image:
    """任意裁剪图 ->（可选）边缘连通去背景/去白边 -> 收缩 -> 去残色 -> 正方形居中 -> 缩到 size -> 量化。"""
    im = im.convert("RGBA")
    if strip_bg:
        im = remove_connected_bg(im, key_tol)
    if erode and erode > 0:
        im = erode_alpha(im, int(erode))
    if defringe and defringe > 0:
        im = defringe_alpha(im, int(defringe))
    if keybg:
        im = key_background(im, key_tol)
    if defringe and defringe > 0:
        im = kill_white_fringe(im, 225, 2)
    if keep_main:
        im = drop_small_components(im, 0.03, 16)
    w, h = im.size
    side = max(w, h)
    canvas = Image.new("RGBA", (side, side), (0, 0, 0, 0))
    canvas.paste(im, ((side - w) // 2, (side - h) // 2), im)
    im = canvas.resize((size, size), Image.LANCZOS)
    if quant == "1555":
        im = quantize_argb1555(im)
    return im


# ------------------------------------------------- 去背景 / 去白边（贴纸边/描边）
def _flood_bg_mask(rgb: "np.ndarray", tol: int, seed_color=None):
    """从四边出发，把与边缘背景色相近（max 通道差 <= tol）且连通的像素标为背景。返回 bool 掩码。"""
    import numpy as np
    h, w, _ = rgb.shape
    if seed_color is None:
        border = np.concatenate([rgb[0], rgb[-1], rgb[:, 0], rgb[:, -1]], axis=0)
        seed_color = np.median(border, axis=0)
    near = (np.abs(rgb.astype(np.int16) - seed_color.astype(np.int16)).max(axis=2) <= tol)
    reach = np.zeros((h, w), bool)
    reach[0, :] = near[0, :]; reach[-1, :] = near[-1, :]; reach[:, 0] = near[:, 0]; reach[:, -1] = near[:, -1]
    while True:
        grow = reach.copy()
        grow[1:, :] |= reach[:-1, :]; grow[:-1, :] |= reach[1:, :]
        grow[:, 1:] |= reach[:, :-1]; grow[:, :-1] |= reach[:, 1:]
        grow &= near
        if np.array_equal(grow, reach):
            break
        reach = grow
    return reach


def remove_connected_bg(im: Image.Image, tol: int = 30) -> Image.Image:
    """从边缘连通地抠掉背景（白底/纯色底），内部同色区域不受影响。容差够大时可连白色描边一起吃掉。"""
    import numpy as np
    rgba = np.asarray(im.convert("RGBA")).copy()
    rgb = rgba[:, :, :3].astype(np.int16)
    reach = _flood_bg_mask(rgb, tol)
    rgba[reach, 3] = 0
    return Image.fromarray(rgba, "RGBA")


def erode_alpha(im: Image.Image, px: int) -> Image.Image:
    """把不透明区域向内收缩 px 像素（去掉描边/白边圈）。"""
    import numpy as np
    from PIL import ImageFilter
    rgba = np.asarray(im.convert("RGBA")).copy()
    if px <= 0:
        return Image.fromarray(rgba, "RGBA")
    a = rgba[:, :, 3]
    mask = Image.fromarray(((a > 0).astype(np.uint8)) * 255, "L")
    size = 2 * px + 1
    m = np.asarray(mask.filter(ImageFilter.MinFilter(size))) > 0
    rgba[~m, 3] = 0
    return Image.fromarray(rgba, "RGBA")


def defringe_alpha(im: Image.Image, passes: int = 1) -> Image.Image:
    """去白边残色：把边缘一圈（抗锯齿/描边残留）的颜色替换成相邻内部像素的颜色，透明度不变。"""
    import numpy as np
    rgba = np.asarray(im.convert("RGBA")).copy()
    if passes <= 0:
        return Image.fromarray(rgba, "RGBA")
    h, w, _ = rgba.shape
    rgb = rgba[:, :, :3].astype(np.float32)
    alpha = rgba[:, :, 3]
    solid = alpha > 0
    for _ in range(passes):
        # interior = 3x3 邻域全 solid
        pad = np.pad(solid, 1, mode="constant", constant_values=False)
        interior = (pad[:-2, :-2] & pad[:-2, 1:-1] & pad[:-2, 2:] &
                    pad[1:-1, :-2] & pad[1:-1, 1:-1] & pad[1:-1, 2:] &
                    pad[2:, :-2] & pad[2:, 1:-1] & pad[2:, 2:])
        edge = solid & ~interior
        if not edge.any():
            break
        acc = np.zeros((h, w, 3), np.float32)
        cnt = np.zeros((h, w), np.float32)
        for dy, dx in ((-1, 0), (1, 0), (0, -1), (0, 1), (-1, -1), (-1, 1), (1, -1), (1, 1)):
            ys0, ys1 = max(0, dy), min(h, h + dy)
            xs0, xs1 = max(0, dx), min(w, w + dx)
            ys, xs = slice(ys0, ys1), slice(xs0, xs1)
            m = interior[ys, xs]
            src_rgb = rgb[ys, xs]
            acc[ys0 - dy:ys1 - dy, xs0 - dx:xs1 - dx] += src_rgb * m[..., None]
            cnt[ys0 - dy:ys1 - dy, xs0 - dx:xs1 - dx] += m
        fill = edge & (cnt > 0)
        rgb[fill] = acc[fill] / cnt[fill][:, None]
    out = rgba.copy()
    out[:, :, :3] = np.clip(rgb, 0, 255).astype(np.uint8)
    return Image.fromarray(out, "RGBA")


def kill_white_fringe(im: Image.Image, min_ch: int = 225, passes: int = 2) -> Image.Image:
    """专杀白边残留：把「紧贴透明区的、接近白色」的边缘像素变透明（逐圈剥 1px，可多遍）。"""
    import numpy as np
    rgba = np.asarray(im.convert("RGBA")).copy()
    for _ in range(max(0, passes)):
        a = rgba[:, :, 3]
        solid = a > 0
        h, w = solid.shape
        pad = np.pad(solid, 1, mode="constant", constant_values=False)
        nb_trans = (~pad[:-2, 1:-1]) | (~pad[2:, 1:-1]) | (~pad[1:-1, :-2]) | (~pad[1:-1, 2:])
        boundary = solid & nb_trans
        rgb = rgba[:, :, :3].astype(np.int16)
        # 接近白/灰白：三通道都高 且 通道差小
        bright = (np.minimum(np.minimum(rgb[:, :, 0], rgb[:, :, 1]), rgb[:, :, 2]) >= min_ch)
        cut = boundary & bright
        if not cut.any():
            break
        rgba[cut, 3] = 0
    return Image.fromarray(rgba, "RGBA")


def drop_small_components(im: Image.Image, ratio: float = 0.03, min_area: int = 16) -> Image.Image:
    """只保留主体：清掉面积很小的零散不透明块（白边弧线/噪点）。阈值 = max(min_area, ratio * 最大连通块面积)。"""
    import numpy as np
    from collections import deque
    rgba = np.asarray(im.convert("RGBA")).copy()
    solid = rgba[:, :, 3] > 0
    h, w = solid.shape
    seen = np.zeros((h, w), bool)
    comps = []
    for y in range(h):
        for x in range(w):
            if solid[y, x] and not seen[y, x]:
                q = deque([(y, x)]); seen[y, x] = True; cells = []
                while q:
                    cy, cx = q.popleft(); cells.append((cy, cx))
                    for dy, dx in ((1, 0), (-1, 0), (0, 1), (0, -1)):
                        ny, nx = cy + dy, cx + dx
                        if 0 <= ny < h and 0 <= nx < w and solid[ny, nx] and not seen[ny, nx]:
                            seen[ny, nx] = True; q.append((ny, nx))
                comps.append(cells)
    if not comps:
        return Image.fromarray(rgba, "RGBA")
    biggest = max(len(c) for c in comps)
    thr = max(min_area, ratio * biggest)
    for cells in comps:
        if len(cells) < thr:
            for (cy, cx) in cells:
                rgba[cy, cx, 3] = 0
    return Image.fromarray(rgba, "RGBA")


# ------------------------------------------------- 立体化 2.5D（地面掉落贴图）
def stylize_2_5d(im: Image.Image, depth: float = 2.0, shadow: float = 0.55,
                 bevel: float = 0.55, size: int = 28, ss: int = 6) -> Image.Image:
    """把 28×28 平面图标做"立牌/贴纸"式 2.5D：向下挤出厚度 + 顶面受光渐变 + 左上高光/右下暗边 + 落地软阴影。

    depth  : 挤出厚度（28px 空间像素，0~5；默认 2）
    shadow : 落地阴影不透明度（0~1；0=不要阴影）
    bevel  : 棱边高光/暗边强度（0~1）
    返回 28×28 RGBA（地面帧 type16 BGRA8888 支持 8bit alpha，半透明阴影可用）。
    """
    import numpy as np
    from PIL import ImageFilter
    rgba = im.convert("RGBA")
    if rgba.size != (size, size):
        rgba = rgba.resize((size, size), Image.LANCZOS)
    S = max(2, int(ss))
    W = size * S
    D = int(round(max(0.0, min(float(depth), 5.0)) * S))
    D = min(D, W // 3)
    shadow = float(max(0.0, min(1.0, shadow)))
    bevel = float(max(0.0, min(1.0, bevel)))

    big = np.asarray(rgba.resize((W, W), Image.LANCZOS)).astype(np.float32)
    alpha0 = big[:, :, 3]
    ys, xs = np.where(alpha0 > 12)
    if len(xs) == 0:
        return rgba.copy()
    x0, x1, y0, y1 = int(xs.min()), int(xs.max()) + 1, int(ys.min()), int(ys.max()) + 1
    crop = big[y0:y1, x0:x1]
    ch, cw = crop.shape[:2]
    avail_h = max(2, W - D)
    f = min(W / cw, avail_h / ch)
    nw, nh = max(1, int(round(cw * f))), max(1, int(round(ch * f)))
    crop_im = Image.fromarray(np.clip(crop, 0, 255).astype(np.uint8), "RGBA").resize((nw, nh), Image.LANCZOS)
    ox = (W - nw) // 2
    oy = avail_h - nh                      # 顶面底边对齐挤出起点
    face = np.zeros((W, W, 4), np.float32)
    face[oy:oy + nh, ox:ox + nw] = np.asarray(crop_im).astype(np.float32)
    m = face[:, :, 3] > 8
    if not m.any():
        return rgba.copy()

    # ---- 顶面受光：上亮下暗 + 底部环境遮蔽
    rows = np.arange(W, dtype=np.float32)
    t = np.clip((rows - oy) / max(1.0, nh - 1), 0.0, 1.0)
    vg = (1.12 - 0.22 * t)
    vg[np.clip((t - 0.78) / 0.22, 0.0, 1.0) > 0] *= (1.0 - 0.10 * np.clip((t - 0.78) / 0.22, 0.0, 1.0))[np.clip((t - 0.78) / 0.22, 0.0, 1.0) > 0]
    face[:, :, :3] *= vg[:, None, None]

    # ---- 棱边：左上受光高光 / 右下暗边
    if bevel > 0:
        k = max(1, S // 2)

        def shifted(mask, dy, dx):
            out = np.zeros_like(mask)
            ys0, ys1 = max(0, dy), min(W, W + dy)
            xs0, xs1 = max(0, dx), min(W, W + dx)
            out[ys0:ys1, xs0:xs1] = mask[ys0 - dy:ys1 - dy, xs0 - dx:xs1 - dx]
            return out

        rim_hi = m & ~shifted(m, dy=k, dx=k)        # 上方/左方邻域为空 = 受光棱
        rim_lo = m & ~shifted(m, dy=-k, dx=-k)      # 下方/右方邻域为空 = 背光棱
        if rim_hi.any():
            w_hi = 0.72 * bevel
            face[rim_hi, :3] = face[rim_hi, :3] * (1 - w_hi) + np.array([255.0, 250.0, 232.0]) * w_hi
        if rim_lo.any():
            face[rim_lo, :3] *= (1.0 - 0.34 * bevel)

    # ---- 向下挤出的侧面（厚度）：用本体像素逐层下移，越往下越暗（像实心立牌的侧壁）
    side_mask = np.zeros((W, W), bool)
    for k in range(1, D + 1):
        side_mask[k:, :] |= m[:W - k, :]
    side_mask &= ~m
    side = np.zeros((W, W, 4), np.float32)
    if D > 0 and side_mask.any():
        filled = np.zeros((W, W), bool)
        for k in range(1, D + 1):
            src = np.zeros((W, W), bool)
            src[k:, :] = m[:W - k, :]
            take = src & side_mask & ~filled
            if not take.any():
                continue
            col = np.zeros_like(face)
            col[k:, :, :] = face[:W - k, :, :]
            tt = (k - 1) / max(1, D - 1) if D > 1 else 0.0
            shade = 0.80 - 0.40 * tt              # 0.80 -> 0.40 逐层压暗
            rgb = col[:, :, :3] * shade
            # 略偏冷一点点，和暖色顶面区分开
            rgb = rgb * 0.90 + np.array([16.0, 20.0, 44.0]) * 0.10
            side[take, :3] = rgb[take]
            side[take, 3] = 255.0
            filled |= take
        rest = side_mask & ~filled
        if rest.any():
            side[rest, :3] = np.array([44.0, 46.0, 70.0])
            side[rest, 3] = 255.0

    # ---- 落地软阴影（椭圆，模糊，最底层）
    sh_alpha = np.zeros((W, W), np.float32)
    base_bottom = oy + nh + D
    if shadow > 0:
        cx = ox + nw / 2.0
        cy = min(W - 1.5 * S, base_bottom - 0.55 * S)
        rx = max(2.0, nw * 0.47)
        ry = max(1.0 * S, D * 0.42 + 0.9 * S)
        yy, xx = np.mgrid[0:W, 0:W].astype(np.float32)
        e = ((xx - cx) / rx) ** 2 + ((yy - cy) / ry) ** 2
        em = np.clip(1.0 - e, 0.0, 1.0) ** 0.75
        sh_im = Image.fromarray(np.clip(em * shadow * 255.0, 0, 255).astype(np.uint8), "L")
        sh_im = sh_im.filter(ImageFilter.GaussianBlur(radius=max(0.6, 0.85 * S)))
        sh_alpha = np.asarray(sh_im).astype(np.float32)
    sh = np.zeros((W, W, 4), np.float32)
    sh[:, :, 0], sh[:, :, 1], sh[:, :, 2] = 10.0, 12.0, 28.0
    sh[:, :, 3] = sh_alpha

    # ---- 合成：阴影 -> 侧面 -> 顶面
    def over(top, bot):
        ta = top[:, :, 3:4] / 255.0
        ba = bot[:, :, 3:4] / 255.0
        oa = ta + ba * (1 - ta)
        safe = np.where(oa > 1e-6, oa, 1.0)
        orgb = (top[:, :, :3] * ta + bot[:, :, :3] * ba * (1 - ta)) / safe
        out = np.zeros_like(top)
        out[:, :, :3] = orgb
        out[:, :, 3] = oa[:, :, 0] * 255.0
        return out

    comp = over(side, sh)
    comp = over(face, comp)
    out_im = Image.fromarray(np.clip(comp, 0, 255).astype(np.uint8), "RGBA").resize((size, size), Image.LANCZOS)
    return out_im


def compact_to_budget(im: Image.Image, ftype: int, max_zlen: int, amin: int = 110):
    """把 28×28 RGBA 压缩到 zlib(raw) ≤ max_zlen（用于塞进很紧的帧槽，如 553B 的地面帧）。

    手段：① 半透明像素（落地阴影/Anti-alias 边）统一成「扁平阴影」（固定色 (8,10,24) + 固定 alpha）；
          ② 主体不透明像素做中位切分调色板量化（N 从 24 递减到 2；dither 关）。
    返回 (新图, zlen, colors, shadow_alpha)；找不到可行组合时返回最后尝试结果（zlen 仍可能 > max_zlen，由调用方报错）。
    """
    import numpy as np
    rgba = np.asarray(im.convert("RGBA")).copy()
    al = rgba[:, :, 3]
    body = al >= amin
    soft = (al > 0) & ~body
    ash_list = (255,) if ftype == 14 else (110, 140, 80, 170, 60)
    out = im.convert("RGBA")
    zlen = 10 ** 9
    n_ok, ash_ok = 0, 0
    for ash in ash_list:
        for n in (24, 16, 12, 10, 8, 6, 5, 4, 3, 2):
            a = rgba.copy()
            a[body, 3] = 255
            if soft.any():
                a[soft, 0] = 8; a[soft, 1] = 10; a[soft, 2] = 24; a[soft, 3] = ash
            if body.any():
                px = a[body][:, :3].astype(np.uint8)
                if px.shape[0] > 0:
                    tile = Image.fromarray(px.reshape(1, -1, 3), "RGB")
                    q = tile.quantize(colors=int(n), method=Image.MEDIANCUT, dither=Image.NONE)
                    a[body, :3] = np.asarray(q.convert("RGB")).reshape(-1, 3)
            cand = Image.fromarray(a, "RGBA")
            z = len(zlib.compress(_encode_pixels(cand, ftype), 9))
            out, zlen, n_ok, ash_ok = cand, z, n, ash
            if z <= max_zlen:
                return out, z, n, ash
    return out, zlen, n_ok, ash_ok
