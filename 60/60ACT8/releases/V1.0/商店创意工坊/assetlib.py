"""素材库：两个独立的库。

1) 贴图库 assets/sprite_lib/  —— 从游戏已有道具提取的贴图（28×28 PNG + 来源信息）
2) PNG 库   assets/png_lib/     —— 用户自己放的 PNG/截图（原图保存，不改像素）

各自有独立的目录与 index.json：
    sprite_lib/index.json : [{"file","itemId","itemName","kind","img","frame","createdAt"}]
    png_lib/index.json    : [{"file","origName","w","h","sha1","createdAt"}]
"""
from __future__ import annotations

import hashlib
import io
import json
import os
import re
import time
from typing import Dict, List, Optional

from PIL import Image

WORKDIR = os.path.dirname(os.path.abspath(__file__))
ASSETS = os.path.join(WORKDIR, "assets")
SPRITE_DIR = os.path.join(ASSETS, "sprite_lib")
PNG_DIR = os.path.join(ASSETS, "png_lib")


def _dir(which: str) -> str:
    d = SPRITE_DIR if which == "sprite" else PNG_DIR
    os.makedirs(d, exist_ok=True)
    return d


def _now() -> str:
    return time.strftime("%Y-%m-%d %H:%M:%S")


def _safe(name: str) -> str:
    s = re.sub(r"[\\/:*?\"<>|\r\n\t]+", "_", name).strip() or "unnamed"
    return s[:60]


def _load_index(which: str) -> List[dict]:
    p = os.path.join(_dir(which), "index.json")
    if os.path.exists(p):
        try:
            with open(p, "r", encoding="utf-8") as f:
                return json.load(f)
        except Exception:
            return []
    return []


def _save_index(which: str, idx: List[dict]) -> None:
    p = os.path.join(_dir(which), "index.json")
    tmp = p + ".new"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(idx, f, ensure_ascii=False, indent=1)
    os.replace(tmp, p)


def list_lib(which: str) -> List[dict]:
    out = []
    d = _dir(which)
    for e in _load_index(which):
        fp = os.path.join(d, e["file"])
        e = dict(e)
        e["exists"] = os.path.exists(fp)
        out.append(e)
    return out


def add_png(data: bytes, orig_name: str = "image.png") -> dict:
    """放进 PNG 库（原图保存；按内容 sha1 去重）。"""
    im = Image.open(io.BytesIO(data))
    im.load()
    sha = hashlib.sha1(data).hexdigest()
    idx = _load_index("png")
    for e in idx:
        if e.get("sha1") == sha and os.path.exists(os.path.join(PNG_DIR, e["file"])):
            return {**e, "dup": True}
    stem = _safe(os.path.splitext(os.path.basename(orig_name))[0])[:40] or "img"
    fn = f"{time.strftime('%m%d_%H%M%S')}_{sha[:6]}_{stem}.png"
    with open(os.path.join(PNG_DIR, fn), "wb") as f:
        f.write(data)
    entry = {"file": fn, "origName": orig_name, "w": im.width, "h": im.height, "sha1": sha, "createdAt": _now()}
    idx.insert(0, entry)
    _save_index("png", idx)
    return entry


def add_png_file(path: str) -> dict:
    with open(path, "rb") as f:
        return add_png(f.read(), os.path.basename(path))


def read_lib(which: str, filename: str) -> bytes:
    fp = os.path.join(_dir(which), os.path.basename(filename))
    if not os.path.exists(fp):
        raise FileNotFoundError(filename)
    with open(fp, "rb") as f:
        return f.read()


def delete_lib(which: str, filename: str) -> bool:
    idx = _load_index(which)
    keep = [e for e in idx if e["file"] != filename]
    if len(keep) == len(idx):
        return False
    fp = os.path.join(_dir(which), os.path.basename(filename))
    try:
        os.remove(fp)
    except OSError:
        pass
    _save_index(which, keep)
    return True


def extract_item(st, item_id: int, ground: bool = False) -> dict:
    """把道具当前图标/地面贴图解码成 28×28 PNG 存入贴图库（同图去重）。"""
    info = st.item(item_id)
    if info is None:
        raise KeyError(f"道具 {item_id} 不存在")
    kind = "field" if ground else "icon"
    png = st.image_png_bytes(item_id, ground=ground)
    sha = hashlib.sha1(png).hexdigest()
    idx = _load_index("sprite")
    for e in idx:
        if e.get("itemId") == item_id and e.get("kind") == kind and e.get("sha1") == sha \
                and os.path.exists(os.path.join(SPRITE_DIR, e["file"])):
            return {**e, "dup": True}
    fn = f"{kind}_{item_id}_{_safe(info.name or 'item')}_{sha[:6]}.png"
    with open(os.path.join(SPRITE_DIR, fn), "wb") as f:
        f.write(png)
    entry = {
        "file": fn, "itemId": item_id, "itemName": info.name, "kind": kind, "sha1": sha,
        "img": info.field_file if ground else info.icon_file,
        "frame": info.field_frame if ground else info.icon_frame,
        "createdAt": _now(),
    }
    idx.insert(0, entry)
    _save_index("sprite", idx)
    return entry


def extract_shop(st, shop_no: int, ground: bool = False, limit: int = 500) -> List[dict]:
    sh = st.shop(shop_no)
    out = []
    seen = set()
    for iid in sh.items:
        if iid < 0 or iid in seen:
            continue
        seen.add(iid)
        try:
            out.append(extract_item(st, iid, ground=ground))
        except Exception as ex:  # noqa: BLE001
            out.append({"itemId": iid, "error": str(ex)})
        if len(out) >= limit:
            break
    return out


def apply_to_item(st, which: str, filename: str, item_id: int, ground: bool = False) -> dict:
    """把库里的一张图同长度原位写进指定道具的图标/地面帧。

    - 贴图库：已是 28×28 PNG，直接写；若目标帧 type16 而图是 1555 量化过的也照写（RGBA→目标 type 重新编码）。
    - PNG 库：任意尺寸 PNG，先按目标帧类型量化/缩放成 28×28 再写。
    """
    import tempfile
    import img as imgmod
    from PIL import Image
    raw = read_lib(which, filename)
    im = Image.open(io.BytesIO(raw)).convert("RGBA")
    ftype = st.frame_type(item_id, ground=ground)
    quant = "1555" if ftype == imgmod.TYPE_ARGB1555 else "none"
    if which == "png" or im.size != (28, 28):
        im = imgmod.prepare_icon(im, quant=quant)
    fd, tmp = tempfile.mkstemp(suffix=".png")
    try:
        with os.fdopen(fd, "wb") as f:
            f.write(b"")
        im.save(tmp, "PNG")
        res = st.patch_item_image(item_id, tmp, ground=ground)
    finally:
        try:
            os.remove(tmp)
        except OSError:
            pass
    res["lib"] = which
    res["file"] = filename
    return res
