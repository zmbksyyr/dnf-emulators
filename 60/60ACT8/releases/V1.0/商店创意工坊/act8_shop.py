r"""ACT8 商店工坊 —— 核心领域层 + 命令行。

数据事实（60ACT8 Script.pvf，经典 GUID 头 + Classic 内层加密）：
  * NPC 商店清单：itemshop/itemshop.lst   -> `商店号  \`文件名.shp\``
  * 商店本体：  itemshop/<文件名>.shp     -> [NPC] [type] [sell item] <一串道具 id，-1 为空位>
  * 道具索引：  stackable/stackable.lst 与 equipment/equipment.lst -> `道具 id  \`相对路径\``
  * 道具脚本：  stackable/**.stk / equipment/**.equ；名字不写死，而是 `<13::name_7742>` 引用
  * 词条表：    <类别>/<类别>.chn.str（GBK）与 .kor.str；行格式 `key>文本`
  * 图标：      [icon] `Item/stackable/consumption.img` 37  （帧号）
  * 地面掉落图：[field image] `Item/field_material_cn.img` 5
"""
from __future__ import annotations

import json
import os
import re
import sys
from typing import Dict, List, Optional

from pvf import Pvf

WORKDIR = os.path.dirname(os.path.abspath(__file__))
CONFIG_PATH = os.path.join(WORKDIR, "config.json")

DEFAULT_CLIENT_DIR = os.path.normpath(os.path.join(WORKDIR, "..", "Client"))
DEFAULT_RUNTIME_DIR = os.path.normpath(os.path.join(WORKDIR, "..", "Server", "runtime"))


def default_config() -> dict:
    return {
        "client_dir": DEFAULT_CLIENT_DIR,
        "client_pvf": os.path.join(DEFAULT_CLIENT_DIR, "Script.pvf"),
        "server_pvf": os.path.join(DEFAULT_RUNTIME_DIR, "Script.pvf"),
        "npk_dir": os.path.join(DEFAULT_CLIENT_DIR, "ImagePacks2"),
        "db_path": os.path.join(DEFAULT_RUNTIME_DIR, "dnf_citris60.sqlite"),
    }


def load_config() -> dict:
    path = os.environ.get("ACT8_SHOP_CONFIG") or CONFIG_PATH
    if os.path.exists(path):
        cfg = default_config()
        with open(path, "r", encoding="utf-8") as f:
            cfg.update(json.load(f))
        # 相对路径一律相对工坊所在目录解析，避免从其它 cwd 启动时指错
        for k in ("client_dir", "client_pvf", "server_pvf", "npk_dir", "db_path"):
            v = cfg.get(k)
            if isinstance(v, str) and v and not os.path.isabs(v):
                cfg[k] = os.path.normpath(os.path.join(WORKDIR, v))
        return cfg
    cfg = default_config()
    with open(path, "w", encoding="utf-8") as f:
        json.dump(cfg, f, ensure_ascii=False, indent=2)
    return cfg


def _read_text_any(raw: bytes) -> str:
    for enc in ("gbk", "cp949", "utf-8"):
        try:
            return raw.decode(enc)
        except UnicodeDecodeError:
            continue
    return raw.decode("gbk", "replace")


class Shop:
    def __init__(self, no: int, file: str, path: str):
        self.no = no
        self.file = file
        self.path = path
        self.npc: int = 0
        self.type: str = ""
        self.items: List[int] = []     # -1 = 空位
        self.raw: bytes = b""


class ItemInfo:
    def __init__(self):
        self.id: int = 0
        self.category: str = ""       # stackable / equipment
        self.script_path: str = ""
        self.name_key: str = ""
        self.name2_key: str = ""
        self.explain_key: str = ""
        self.flavor_key: str = ""
        self.icon_file: str = ""
        self.icon_frame: int = -1
        self.field_file: str = ""
        self.field_frame: int = -1
        self.name: str = ""
        self.name2: str = ""
        self.explain: str = ""
        self.flavor: str = ""
        self.name_inline: bool = False
        self.name2_inline: bool = False
        self.explain_inline: bool = False
        self.flavor_inline: bool = False
        self.raw: bytes = b""


class Studio:
    def __init__(self, cfg: Optional[dict] = None):
        self.cfg = cfg or load_config()
        self.client_pvf = Pvf(self.cfg["client_pvf"])
        self.server_pvf = Pvf(self.cfg["server_pvf"])
        self._shops: Optional[Dict[int, Shop]] = None
        self._stack_lst: Optional[Dict[int, str]] = None
        self._equip_lst: Optional[Dict[int, str]] = None
        self._str_cache: Dict[str, Dict[str, str]] = {}
        self._en_corpus: Optional[Dict[str, str]] = None
        self._item_index: Optional[Dict[int, dict]] = None
        self._sell_map: Optional[Dict[int, List[int]]] = None

    # ------------------------------------------------------------- shops
    def _load_shop_index(self) -> Dict[int, Shop]:
        if self._shops is not None:
            return self._shops
        raw = self.client_pvf.read_bytes("itemshop/itemshop.lst")
        txt = _read_text_any(raw)
        shops: Dict[int, Shop] = {}
        for line in txt.splitlines():
            line = re.sub(r"//.*", "", line).strip()
            m = re.match(r"^(\d+)\s+`([^`]+)`", line)
            if not m:
                continue
            no = int(m.group(1))
            file = m.group(2)
            shops[no] = Shop(no, file, "itemshop/" + file.lower())
        self._shops = shops
        return shops

    def shop(self, no: int) -> Shop:
        shops = self._load_shop_index()
        if no not in shops:
            raise KeyError(f"没有商店 {no}")
        sh = shops[no]
        raw = self.client_pvf.read_bytes(sh.path)
        sh.raw = raw
        self._parse_shop(sh, raw)
        return sh

    @staticmethod
    def _parse_shop(sh: Shop, raw: bytes) -> None:
        low = raw.lower()
        m = re.search(rb"\[npc\]\s*(\d+)", low)
        if m:
            sh.npc = int(m.group(1))
        m = re.search(rb"\[type\]\s*`([^`]+)`", low)
        if m:
            sh.type = m.group(1).decode("ascii", "replace")
        m = re.search(rb"\[sell item\]", low)
        if not m:
            sh.items = []
            return
        start = raw.find(b"\n", m.end())
        start = len(raw) if start < 0 else start + 1
        # 块结束：下一个以 '[' 开头的行
        end = len(raw)
        for mm in re.finditer(rb"(?m)^\[", raw[start:]):
            end = start + mm.start()
            break
        block = raw[start:end]
        nums = []
        for line in block.split(b"\n"):
            line = line.split(b"//", 1)[0]
            for tok in re.findall(rb"-?\d+", line):
                nums.append(int(tok))
        sh.items = nums

    @staticmethod
    def _render_shop_items(items: List[int], names: Dict[int, str]) -> bytes:
        lines = [b"[sell item]"]
        for i in items:
            if i < 0:
                lines.append(b"-1")
            else:
                nm = names.get(i, "")
                if nm:
                    lines.append(f"{i}\t// {nm}".encode("gbk", "replace"))
                else:
                    lines.append(str(i).encode("ascii"))
        return b"\r\n".join(lines) + b"\r\n"

    def set_shop_items(self, no: int, items: List[int]) -> None:
        sh = self.shop(no)
        raw = sh.raw
        low = raw.lower()
        m = re.search(rb"\[sell item\]", low)
        if not m:
            raise ValueError(f"商店 {no} 没有 [sell item]")
        line_end = raw.find(b"\n", m.end())
        line_end = len(raw) if line_end < 0 else line_end
        start = line_end + 1 if line_end < len(raw) else len(raw)
        end = len(raw)
        for mm in re.finditer(rb"(?m)^\[", raw[start:]):
            end = start + mm.start()
            break
        names = self.item_names(items)
        block = self._render_shop_items(items, names)
        tail = raw[end:]
        new = raw[:m.start()] + block + tail
        sh.items = list(items)
        self.client_pvf.set_bytes(sh.path, new)
        self.server_pvf.set_bytes(sh.path, new)

    # ------------------------------------------------------------ item list
    def _load_lst(self, lst_path: str) -> Dict[int, str]:
        txt = _read_text_any(self.client_pvf.read_bytes(lst_path))
        d: Dict[int, str] = {}
        for line in txt.splitlines():
            s = line.split("//", 1)[0].strip()
            m = re.match(r"^(\d+)\s+`([^`]+)`", s)
            if m:
                d[int(m.group(1))] = m.group(2)
        return d

    def stack_lst(self) -> Dict[int, str]:
        if self._stack_lst is None:
            self._stack_lst = self._load_lst("stackable/stackable.lst")
        return self._stack_lst

    def equip_lst(self) -> Dict[int, str]:
        if self._equip_lst is None:
            self._equip_lst = self._load_lst("equipment/equipment.lst")
        return self._equip_lst

    def item_script_path(self, item_id: int) -> Optional[tuple]:
        if item_id in self.stack_lst():
            return "stackable", "stackable/" + self.stack_lst()[item_id].lower()
        if item_id in self.equip_lst():
            return "equipment", "equipment/" + self.equip_lst()[item_id].lower()
        return None

    # ---------------------------------------------------------------- strings
    def _str_tables(self, category: str) -> List[str]:
        return [f"{category}/{category}.chn.str", f"{category}/{category}.kor.str"]

    def _parse_str(self, path: str) -> Dict[str, str]:
        if path in self._str_cache:
            return self._str_cache[path]
        raw = self.client_pvf.read_bytes(path)
        d: Dict[str, str] = {}
        if raw:
            for line in _read_text_any(raw).splitlines():
                if not line or line.startswith("//"):
                    continue
                if ">" in line:
                    k, v = line.split(">", 1)
                    d[k] = v
        self._str_cache[path] = d
        return d

    def _patch_str(self, path: str, key: str, value: str) -> bool:
        raw = self.client_pvf.read_bytes(path)
        if not raw:
            return False
        # 严格探测编码：chn = GBK，kor = CP949，避免用错编码破坏整张表
        enc = "gbk"
        text = None
        for cand in ("gbk", "cp949"):
            try:
                text = raw.decode(cand)
                enc = cand
                break
            except UnicodeDecodeError:
                continue
        if text is None:
            return False
        pat = re.compile(rf"(?m)^{re.escape(key)}>[^\r\n]*")
        if pat.search(text):
            text = pat.sub(lambda _: f"{key}>{value}", text, count=1)
        elif path.endswith(".chn.str"):
            text = text + f"\r\n{key}>{value}\r\n"
        else:
            return False
        try:
            new_raw = text.encode(enc)
        except UnicodeEncodeError:
            if enc != "gbk":
                return False
            new_raw = text.encode("gb18030")
        self.client_pvf.set_bytes(path, new_raw)
        self.server_pvf.set_bytes(path, new_raw)
        self._str_cache.pop(path, None)
        return True

    def set_string(self, key: str, value: str, category: str) -> None:
        hit = False
        for p in self._str_tables(category):
            if self.client_pvf.get(p) is None:
                continue
            if self._patch_str(p, key, value):
                hit = True
        if not hit:
            self._patch_str(f"{category}/{category}.chn.str", key, value)

    # ---------------------------------------------------------------- items
    def item(self, item_id: int) -> Optional[ItemInfo]:
        loc = self.item_script_path(item_id)
        if not loc:
            return None
        cat, path = loc
        if self.client_pvf.get(path) is None:
            return None
        info = ItemInfo()
        info.id = item_id
        info.category = cat
        info.script_path = path
        raw = self.client_pvf.read_bytes(path)
        info.raw = raw
        low = raw.lower()

        def ref_after(tag: bytes) -> str:
            m = re.search(re.escape(tag) + rb"[ \t\r\n]*<\d+::([a-z0-9_]+)>", low)
            return m.group(1).decode("ascii") if m else ""

        info.name_key = ref_after(b"[name]")
        info.name2_key = ref_after(b"[name2]")
        info.explain_key = ref_after(b"[explain]")
        info.flavor_key = ref_after(b"[flavor text]")
        m = re.search(rb"\[icon\]\s*`([^`]+)`\s*(\d+)", low)
        if m:
            info.icon_file = m.group(1).decode("ascii", "replace")
            info.icon_frame = int(m.group(2))
        m = re.search(rb"\[field image\]\s*`([^`]+)`\s*(\d+)", low)
        if m:
            info.field_file = m.group(1).decode("ascii", "replace")
            info.field_frame = int(m.group(2))
        tbl = self._parse_str(f"{cat}/{cat}.chn.str")

        def literal(tag: bytes):
            m = re.search(re.escape(tag) + rb"[ \t\r\n]*`([^`]*)`", raw)
            return m.group(1).decode("gbk", "replace") if m else None

        info.name = tbl.get(info.name_key, "") if info.name_key else ""
        info.name2 = tbl.get(info.name2_key, "") if info.name2_key else ""
        info.explain = tbl.get(info.explain_key, "") if info.explain_key else ""
        info.flavor = tbl.get(info.flavor_key, "") if info.flavor_key else ""
        if not info.name_key:
            v = literal(b"[name]")
            if v is not None:
                info.name = v; info.name_inline = True
        if not info.name2_key:
            v = literal(b"[name2]")
            if v is not None:
                info.name2 = v; info.name2_inline = True
        if not info.explain_key:
            v = literal(b"[explain]")
            if v is not None:
                info.explain = v; info.explain_inline = True
        if not info.flavor_key:
            v = literal(b"[flavor text]")
            if v is not None:
                info.flavor = v; info.flavor_inline = True
        return info

    def _set_inline(self, info: ItemInfo, tag: bytes, value: str) -> None:
        raw = self.client_pvf.read_bytes(info.script_path)
        pat = re.compile(re.escape(tag) + rb"([ \t\r\n]*)`[^`]*`")
        m = pat.search(raw)
        if not m:
            raise KeyError(f"{info.script_path} 里没有 {tag!r}")
        enc = value.encode("gbk", "replace")
        new = raw[:m.start()] + tag + m.group(1) + b"`" + enc + b"`" + raw[m.end():]
        self.client_pvf.set_bytes(info.script_path, new)
        self.server_pvf.set_bytes(info.script_path, new)

    def item_names(self, ids: List[int]) -> Dict[int, str]:
        out: Dict[int, str] = {}
        for i in ids:
            if i < 0:
                continue
            loc = self.item_script_path(i)
            if not loc:
                continue
            p = f"{loc[0]}/{loc[0]}.chn.str"
            tbl = self._parse_str(p)
            info = self.item(i)
            if info is None:
                continue
            nm = info.name or tbl.get(info.name_key, "")
            out[i] = nm or self._parse_str(f"{loc[0]}/{loc[0]}.kor.str").get(info.name_key, "")
        return out

    # ------------------------------------------------------------ mutations
    def set_name(self, item_id: int, text: str) -> str:
        self._item_index = None
        info = self.item(item_id)
        if info is None or (not info.name_key and not info.name_inline):
            raise KeyError(f"道具 {item_id} 找不到或没有名字字段")
        if info.name_inline:
            self._set_inline(info, b"[name]", text)
            return "[name] inline"
        self.set_string(info.name_key, text, info.category)
        return info.name_key

    def set_name2(self, item_id: int, text: str) -> str:
        self._item_index = None
        info = self.item(item_id)
        if info is None or not info.name2_key:
            raise KeyError(f"道具 {item_id} 没有 name2 引用")
        self.set_string(info.name2_key, text, info.category)
        return info.name2_key

    def set_explain(self, item_id: int, text: str) -> str:
        info = self.item(item_id)
        if info is None or (not info.explain_key and not info.explain_inline):
            raise KeyError(f"道具 {item_id} 没有 explain 字段")
        if info.explain_inline:
            self._set_inline(info, b"[explain]", text)
            return "[explain] inline"
        self.set_string(info.explain_key, text, info.category)
        return info.explain_key

    def set_flavor(self, item_id: int, text: str) -> str:
        info = self.item(item_id)
        if info is None or (not info.flavor_key and not info.flavor_inline):
            raise KeyError(f"道具 {item_id} 没有 flavor text 字段")
        if info.flavor_inline:
            self._set_inline(info, b"[flavor text]", text)
            return "[flavor text] inline"
        self.set_string(info.flavor_key, text, info.category)
        return info.flavor_key

    # ------------------------------------------------------- 贴图（同长度原位）
    def _img_loc(self, info: ItemInfo, ground: bool):
        if ground:
            return npk_entry_of(info.field_file), info.field_frame
        return npk_entry_of(info.icon_file), info.icon_frame

    def export_item_image(self, item_id: int, out_png: str, ground: bool = False) -> None:
        from npk import Npk
        import img as imgmod
        info = self.item(item_id)
        if info is None:
            raise KeyError(f"道具 {item_id} 不存在")
        entry, frame = self._img_loc(info, ground)
        fn = find_npk(self.cfg["npk_dir"], entry)
        if not fn:
            raise FileNotFoundError(f"找不到含 {entry} 的 NPK")
        arc = Npk(os.path.join(self.cfg["npk_dir"], fn))
        blob = arc.read(entry)
        im = imgmod.decode_frame(blob, frame)
        im.save(out_png)
        return None

    def image_png_bytes(self, item_id: int, ground: bool = False) -> bytes:
        import io
        from npk import Npk
        import img as imgmod
        info = self.item(item_id)
        if info is None:
            raise KeyError(f"道具 {item_id} 不存在")
        entry, frame = self._img_loc(info, ground)
        fn = find_npk(self.cfg["npk_dir"], entry)
        if not fn:
            raise FileNotFoundError(f"找不到含 {entry} 的 NPK")
        arc = Npk(os.path.join(self.cfg["npk_dir"], fn))
        im = imgmod.decode_frame(arc.read(entry), frame)
        buf = io.BytesIO(); im.save(buf, "PNG"); return buf.getvalue()

    def frame_info(self, item_id: int, ground: bool = False) -> tuple:
        """返回目标帧的 (type, slot)。ground=True 时写入时统一用 BGRA8888(16)。"""
        from npk import Npk
        import img as imgmod
        info = self.item(item_id)
        if info is None:
            raise KeyError(f"道具 {item_id} 不存在")
        entry, frame = self._img_loc(info, ground)
        fn = find_npk(self.cfg["npk_dir"], entry)
        if not fn:
            raise FileNotFoundError(f"找不到含 {entry} 的 NPK")
        arc = Npk(os.path.join(self.cfg["npk_dir"], fn))
        f = imgmod.get_frame(arc.read(entry), frame)
        return (imgmod.TYPE_BGRA8888 if ground else f.type, f.slot)

    def frame_type(self, item_id: int, ground: bool = False) -> int:
        from npk import Npk
        import img as imgmod
        info = self.item(item_id)
        if info is None:
            raise KeyError(f"道具 {item_id} 不存在")
        entry, frame = self._img_loc(info, ground)
        fn = find_npk(self.cfg["npk_dir"], entry)
        if not fn:
            raise FileNotFoundError(f"找不到含 {entry} 的 NPK")
        arc = Npk(os.path.join(self.cfg["npk_dir"], fn))
        return imgmod.get_frame(arc.read(entry), frame).type

    # ------------------------------------------------------- 2.5D 立体化贴图
    def stylize_icon_3d(self, item_id: int, depth: float = 2.0, shadow: float = 0.55,
                        bevel: float = 0.55) -> bytes:
        """取当前图标(28×28)，生成 2.5D 立体化 PNG 字节（挤出厚度+光照+棱边+落地阴影）。"""
        import io
        from PIL import Image
        import img as imgmod
        im = Image.open(io.BytesIO(self.image_png_bytes(item_id, ground=False))).convert("RGBA")
        out = imgmod.stylize_2_5d(im, depth=depth, shadow=shadow, bevel=bevel)
        buf = io.BytesIO(); out.save(buf, "PNG"); return buf.getvalue()

    def set_item_field_3d(self, item_id: int, depth: float = 2.0, shadow: float = 0.55,
                          bevel: float = 0.55) -> dict:
        """把当前图标做 2.5D 立体化并同长度原位写进地面帧（NPK 自动备份 .bak_shopstudio）。"""
        import tempfile, os as _os
        data = self.stylize_icon_3d(item_id, depth, shadow, bevel)
        fd, tmp = tempfile.mkstemp(suffix=".png")
        try:
            with _os.fdopen(fd, "wb") as f:
                f.write(data)
            return self.patch_item_image(item_id, tmp, ground=True)
        finally:
            try: _os.remove(tmp)
            except OSError: pass

    def patch_item_image(self, item_id: int, png_path: str, ground: bool = False) -> dict:
        """同长度原位替换图标/地面帧：改 NPK 前请先退出 DNF 并停服务端。"""
        import re as _re
        from PIL import Image
        from npk import Npk
        import img as imgmod
        info = self.item(item_id)
        if info is None:
            raise KeyError(f"道具 {item_id} 不存在")
        entry, frame = self._img_loc(info, ground)
        fn = find_npk(self.cfg["npk_dir"], entry)
        if not fn:
            raise FileNotFoundError(f"找不到含 {entry} 的 NPK")
        npk_path = os.path.join(self.cfg["npk_dir"], fn)
        with open(npk_path, "rb") as f:
            raw = bytearray(f.read())
        arc = Npk(npk_path)
        e = arc.by_name[entry]
        blob = bytes(raw[e.offset:e.offset + e.size])
        im = Image.open(png_path).convert("RGBA")
        resized = False
        if im.size != (28, 28):
            im = im.resize((28, 28), Image.LANCZOS)
            resized = True
        compacted = None
        try:
            new_blob, zlen, slot = imgmod.patch_frame(blob, frame, im, ground=ground)
        except ValueError as ex:
            if "超过原帧槽" not in str(ex):
                raise
            f0 = imgmod.get_frame(blob, frame)
            ftype0 = imgmod.TYPE_BGRA8888 if ground else f0.type
            im2, z2, nc, ash = imgmod.compact_to_budget(im, ftype0, f0.slot)
            if z2 > f0.slot:
                raise
            new_blob, zlen, slot = imgmod.patch_frame(blob, frame, im2, ground=ground)
            compacted = {"colors": nc, "shadowAlpha": ash, "zlen": z2, "slot": slot}
        if len(new_blob) != len(blob):
            raise RuntimeError("内部错误：img 长度变化")
        orig = bytes(raw)
        raw[e.offset:e.offset + e.size] = new_blob
        if not os.path.exists(npk_path + ".bak_shopstudio"):
            with open(npk_path + ".bak_shopstudio", "wb") as f:
                f.write(orig)
        tmp = npk_path + ".new"
        with open(tmp, "wb") as f:
            f.write(bytes(raw))
        os.replace(tmp, npk_path)
        return {"npk": fn, "entry": entry, "frame": frame, "zlen": zlen, "slot": slot,
                "resized": resized, "compacted": compacted}


    # ------------------------------------------------------- 复制 / 新建道具
    def get_script(self, item_id: int) -> bytes:
        info = self.item(item_id)
        if info is None:
            raise KeyError(f"道具 {item_id} 不存在")
        return bytes(info.raw)

    def set_script(self, item_id: int, data: bytes) -> str:
        info = self.item(item_id)
        if info is None:
            raise KeyError(f"道具 {item_id} 不存在")
        self.client_pvf.set_bytes(info.script_path, data)
        self.server_pvf.set_bytes(info.script_path, data)
        return info.script_path

    @staticmethod
    def _fmt_str(v: str) -> str:
        v = v.replace("\r\n", "\n")
        if "%%" not in v:
            v = v.replace("%", "%%")
        return v

    def clone_item(self, src_id: int, new_id: int, name: Optional[str] = None,
                   name2: Optional[str] = None, explain: Optional[str] = None,
                   flavor: Optional[str] = None, icon_frame: Optional[int] = None,
                   field_frame: Optional[int] = None, script_path: Optional[str] = None,
                   shop_no: Optional[int] = None, slot: Optional[int] = None,
                   force: bool = False) -> dict:
        """以已有 stackable 道具为模板复制出一件全新道具（新 id / 新 .stk / 新词条 key / 登记 lst）。

        slot 为商店 1 起始 token 序号；目标格必须是 -1（force=True 才允许覆盖已有商品）。
        """
        info = self.item(src_id)
        if info is None:
            raise KeyError(f"源道具 {src_id} 不存在")
        if info.category != "stackable":
            raise ValueError("目前只支持复制 stackable 道具（袖珍罐/材料等）")
        if new_id <= 0 or new_id in self.stack_lst() or new_id in self.equip_lst():
            raise KeyError(f"新 id {new_id} 已被占用或非法")
        raw = bytes(info.raw)

        # 1) 名字/描述：引用式 <d::oldkey> 换成 <d::name_{newId}>；内联文本就地换字面量
        def swap_ref(old_key: str, prefix: str):
            if not old_key:
                return None, raw
            nk = f"{prefix}{new_id}"
            pat = re.compile(rb"<(\d+)::" + re.escape(old_key.encode()) + rb">")
            new_raw, n = pat.subn(lambda m: b"<" + m.group(1) + b"::" + nk.encode() + b">", raw)
            if not n:
                raise RuntimeError(f"脚本里没找到引用 <{old_key}>")
            return nk, new_raw

        def swap_literal(tag: bytes, value: str):
            pat = re.compile(re.escape(tag) + rb"(\s*`)[^`]*`")
            if not pat.search(raw):
                return None
            enc = value.encode("gbk", "replace")
            return pat.sub(lambda mm: tag + mm.group(1) + enc + b"`", raw, count=1)

        new_str_pairs = []
        # name
        if info.name_key:
            nk, raw = swap_ref(info.name_key, "name_")
            new_str_pairs.append((nk, self._fmt_str(name if name is not None else info.name)))
        elif info.name_inline:
            raw = swap_literal(b"[name]", name if name is not None else info.name) or raw
        else:
            raise ValueError("源道具没有 [name] 字段，无法复制")
        # name2
        if info.name2_key:
            nk, raw = swap_ref(info.name2_key, "name2_")
            new_str_pairs.append((nk, self._fmt_str(name2 if name2 is not None else info.name2)))
        elif info.name2_inline:
            raw = swap_literal(b"[name2]", name2 if name2 is not None else info.name2) or raw
        # explain
        if info.explain_key:
            nk, raw = swap_ref(info.explain_key, "explain_")
            new_str_pairs.append((nk, self._fmt_str(explain if explain is not None else info.explain)))
        elif info.explain_inline and (explain is not None or info.explain):
            raw = swap_literal(b"[explain]", explain if explain is not None else info.explain) or raw
        # flavor
        if info.flavor_key:
            nk, raw = swap_ref(info.flavor_key, "flavor_text_")
            new_str_pairs.append((nk, self._fmt_str(flavor if flavor is not None else info.flavor)))
        elif info.flavor_inline and (flavor is not None or info.flavor):
            raw = swap_literal(b"[flavor text]", flavor if flavor is not None else info.flavor) or raw

        # 2) 图标/地面帧号改写（文件不变，只改帧号）
        if icon_frame is not None:
            raw = re.sub(rb"(\[icon\]\s*`[^`]+`\s*)\d+", lambda m: m.group(1) + str(icon_frame).encode(), raw, count=1)
        if field_frame is not None:
            raw = re.sub(rb"(\[field image\]\s*`[^`]+`\s*)\d+", lambda m: m.group(1) + str(field_frame).encode(), raw, count=1)

        # 3) 新 .stk 写入 PVF（djb2 排序插入）
        path = (script_path or f"stackable/custom/c{new_id}.stk").lower().replace("\\", "/")
        if not path.startswith("stackable/"):
            path = "stackable/" + path
        if not path.endswith(".stk"):
            path += ".stk"
        if self.client_pvf.get(path) is not None or self.server_pvf.get(path) is not None:
            raise KeyError(f"脚本路径已存在: {path}")
        if self.client_pvf.get("stackable/stackable.lst") is None:
            raise RuntimeError("PVF 缺少 stackable/stackable.lst")
        self.client_pvf.add_file(path, raw)
        self.server_pvf.add_file(path, raw)

        # 4) stackable.lst 追加 `id  \`相对路径\``
        rel = path[len("stackable/"):]
        for pvf in (self.client_pvf, self.server_pvf):
            lst_raw = pvf.read_bytes("stackable/stackable.lst")
            eol = b"\r\n" if b"\r\n" in lst_raw[:4000] else b"\n"
            add = f"{new_id}\t`{rel}`".encode("ascii") + eol
            if not lst_raw.endswith((b"\n", b"\r")):
                lst_raw += eol
            pvf.set_bytes("stackable/stackable.lst", lst_raw + add)

        # 5) 词条写入（chn.str 行级替换/追加；GBK）
        for k, v in new_str_pairs:
            self._patch_str("stackable/stackable.chn.str", k, v)

        # 6) 缓存同步
        if self._stack_lst is not None:
            self._stack_lst[new_id] = rel

        # 7) 可选：放进指定商店格位
        shop_res = None
        if shop_no is not None and slot is not None:
            sh = self.shop(shop_no)
            items = list(sh.items)
            idx = slot - 1
            if idx < 0 or idx >= len(items):
                raise IndexError(f"商店 {shop_no} 没有第 {slot} 格（共 {len(items)} 格）")
            if items[idx] != -1 and not force:
                raise RuntimeError(f"商店 {shop_no} 第 {slot} 格已有商品 {items[idx]}（只允许写入空位 -1）")
            items[idx] = new_id
            self.set_shop_items(shop_no, items)
            shop_res = {"shop": shop_no, "slot": slot}

        return {
            "id": new_id, "src": src_id, "script": path, "lst_rel": rel,
            "strings": [k for k, _ in new_str_pairs], "shop": shop_res,
            "lazy": True,
        }

    # ------------------------------------------------------------ 英文名建议
    def name_corpus(self) -> Dict[str, str]:
        """从 PVF 的 chn.str 里收集 (中文名 -> 官方英文名) 成对语料。"""
        import re
        if self._en_corpus is not None:
            return self._en_corpus
        corpus: Dict[str, str] = {}
        for path in ("stackable/stackable.chn.str", "equipment/equipment.chn.str"):
            raw = self.client_pvf.read_bytes(path)
            if not raw:
                continue
            names: Dict[str, str] = {}
            names2: Dict[str, str] = {}
            for line in _read_text_any(raw).splitlines():
                if ">" not in line or line.startswith("//"):
                    continue
                k, v = line.split(">", 1)
                v = v.strip()
                if k.startswith("name2_") and k[6:].isdigit():
                    if v:
                        names2[k[6:]] = v
                elif k.startswith("name_") and k[5:].isdigit():
                    if v:
                        names[k[5:]] = v
            for idx, zh in names.items():
                en = names2.get(idx)
                if en and re.search(r"[A-Za-z]", en):
                    corpus.setdefault(zh, en)
        self._en_corpus = corpus
        return corpus

    def suggest_en(self, zh: str) -> dict:
        import en_name
        return en_name.english_name(zh, self.name_corpus())

    # ------------------------------------------------------------ 奖池 [int data]
    def get_pool(self, item_id: int) -> dict:
        import re
        info = self.item(item_id)
        if info is None:
            raise KeyError(f"道具 {item_id} 不存在")
        raw = bytes(info.raw)
        m = re.search(rb"\[int data\](.*?)\[/int data\]", raw, re.S)
        if not m:
            return {"found": False, "id": item_id}
        lines = []
        for l in m.group(1).decode("ascii", "replace").replace("\r", "").split("\n"):
            l = l.split("//", 1)[0].strip()
            if l:
                try:
                    lines.append([int(x) for x in l.split()])
                except ValueError:
                    pass
        if not lines:
            return {"found": False, "id": item_id}
        first = lines[0]
        rows_raw = lines[1:]
        if len(first) == 1:
            # 布局 A（无 [citris legacy count]）：前缀=默认物品id；行 = itemId weight（count 恒为 1）
            style, default = 2, first[0]
            rows = [{"id": r[0], "weight": r[1]} for r in rows_raw if len(r) >= 2]
        else:
            # 布局 B（[citris legacy count] 1）：前缀=默认id+默认count；行 = itemId weight count
            style, default = 3, [first[0], first[1]]
            rows = [{"id": r[0], "weight": r[1], "count": r[2]} for r in rows_raw if len(r) >= 3]
        return {
            "found": True, "id": item_id, "style": style, "default": default, "rows": rows,
            "weight_total": sum(x["weight"] for x in rows),
            "legacy": b"[citris legacy count]" in raw,
        }

    def set_pool(self, item_id: int, style: int, default, rows: List[dict]) -> dict:
        import re
        info = self.item(item_id)
        if info is None:
            raise KeyError(f"道具 {item_id} 不存在")
        raw = bytes(info.raw)
        m = re.search(rb"\[int data\].*?\[/int data\]", raw, re.S)
        if not m:
            raise KeyError(f"道具 {item_id} 的脚本没有 [int data] 段")
        eol = b"\r\n" if b"\r\n" in raw else b"\n"
        total = sum(int(r.get("weight", 0)) for r in rows)
        if total > 100000:
            raise ValueError(f"权重合计 {total} 超过 100000，客户端规则会失效（两列/三列都要求 ≤100000）")
        if style == 3:
            d = [int(x) for x in default] if isinstance(default, (list, tuple)) else [int(default), 1]
            for r in rows:
                if int(r.get("count", 1)) < 1:
                    raise ValueError(f"奖励 {r['id']} 的 count 必须 ≥1（三列布局 count=0 会让整条规则失效）")
            lines = [f"{d[0]} {d[1]}"] + [f"{int(r['id'])}\t{int(r['weight'])}\t{int(r['count'])}" for r in rows]
        else:
            d = int(default[0]) if isinstance(default, (list, tuple)) else int(default)
            lines = [f"{d}"] + [f"{int(r['id'])}\t{int(r['weight'])}" for r in rows]
        for ln in lines:
            for tok in ln.split():
                if len(tok) > 9 or not tok.lstrip("-").isdigit():
                    raise ValueError(f"数值不合法: {tok}")
        block = b"[int data]" + eol + eol.join(x.encode("ascii") for x in lines) + eol + b"[/int data]"
        new = raw[:m.start()] + block + raw[m.end():]
        self.set_script(item_id, new)
        return self.get_pool(item_id)

    # ------------------------------------------------------------ 跨商店移动/复制
    def move_between_shops(self, from_no: int, from_idx: int, to_no: int, to_idx: Optional[int] = None,
                           copy: bool = False) -> dict:
        """把源商店 from_idx 格的商品移到目标商店：to_idx 为空位->放入；有商品->互换（copy=True 时只允许空位）。"""
        s1 = self.shop(from_no)
        items1 = list(s1.items)
        if from_idx < 0 or from_idx >= len(items1) or items1[from_idx] < 0:
            raise IndexError(f"商店 {from_no} 第 {from_idx + 1} 格没有商品")
        item = items1[from_idx]
        s2 = self.shop(to_no) if to_no != from_no else s1
        items2 = items1 if to_no == from_no else list(s2.items)
        if to_idx is None:
            empties = [i for i, x in enumerate(items2) if x < 0]
            if not empties:
                raise RuntimeError(f"商店 {to_no} 没有空位（-1），请指定格位或先腾一格")
            to_idx = empties[0]
        if to_idx < 0 or to_idx >= len(items2):
            raise IndexError(f"商店 {to_no} 没有第 {to_idx + 1} 格（共 {len(items2)} 格）")
        swapped = None
        if copy:
            if items2[to_idx] >= 0:
                raise RuntimeError(f"商店 {to_no} 第 {to_idx + 1} 格已有商品 {items2[to_idx]}（复制只允许放空位）")
            items2[to_idx] = item
        else:
            if to_no == from_no:
                if items2[to_idx] >= 0:
                    items2[from_idx], items2[to_idx] = items2[to_idx], items2[from_idx]
                else:
                    items2[to_idx] = item; items2[from_idx] = -1
            else:
                if items2[to_idx] >= 0:
                    swapped = items2[to_idx]; items2[to_idx] = item; items1[from_idx] = swapped
                else:
                    items2[to_idx] = item; items1[from_idx] = -1
        if to_no == from_no:
            self.set_shop_items(from_no, items2)
        else:
            if not copy:
                self.set_shop_items(from_no, items1)
            self.set_shop_items(to_no, items2)
        return {"item": item, "swapped": swapped, "from": [from_no, from_idx], "to": [to_no, to_idx], "slot": to_idx + 1, "copy": copy}

    # ------------------------------------------------------ 脚本数值字段编辑
    def script_fields(self, item_id: int) -> List[dict]:
        """列出脚本里「单行、无引号」的简单可改字段（如 [HP MAX] 61 / [physical attack] +25）。"""
        import re
        info = self.item(item_id)
        if info is None:
            raise KeyError(f"道具 {item_id} 不存在")
        raw = self.get_script(item_id)
        text = None
        enc = "cp949"
        for c in ("cp949", "gbk"):
            try:
                text = raw.decode(c); enc = c; break
            except UnicodeDecodeError:
                continue
        if text is None:
            text = raw.decode("cp949", "replace")
        out = []
        for ln in text.replace("\r", "").split("\n"):
            m = re.match(r"^\[([^\]\r\n]+)\][ \t]+(.+?)[ \t]*$", ln)
            if not m:
                continue
            tag, val = m.group(1).strip(), m.group(2).strip()
            v = val.split("//", 1)[0].strip()
            if not v or "`" in v or "<" in v or len(v) > 40:
                continue
            if re.fullmatch(r"[+-]?\d+([\s,]+[+-]?\d+)*%?", v):
                try:
                    import tag_zh
                    z = tag_zh.zh(tag)
                except Exception:
                    z = ""
                out.append({"tag": tag, "value": v, "zh": z})
        return out

    def set_script_field(self, item_id: int, tag: str, value: str) -> str:
        """把脚本里第一个 `[tag] 旧值` 的单行字段改成新值（保留原注释/换行/编码）。"""
        import re
        info = self.item(item_id)
        if info is None:
            raise KeyError(f"道具 {item_id} 不存在")
        raw = self.get_script(item_id)
        enc = "cp949"
        text = None
        for c in ("cp949", "gbk"):
            try:
                text = raw.decode(c); enc = c; break
            except UnicodeDecodeError:
                continue
        if text is None:
            raise RuntimeError("脚本解码失败")
        pat = re.compile(r"(?m)^\[" + re.escape(tag) + r"\]([ \t]+)([^\r\n]+?)[ \t]*(\r?)$")
        m = pat.search(text)
        if not m:
            raise KeyError(f"脚本里没有 [{tag}] 单行字段")
        val = value.strip()
        if not re.fullmatch(r"[+-]?\d+([\s,]+[+-]?\d+)*%?", val):
            raise ValueError(f"值格式不合法（只允许数字，可用空格分多个）: {value}")
        newline = f"[{tag}]{m.group(1)}{val}{m.group(3)}"
        text2 = text[:m.start()] + newline + text[m.end():]
        new_raw = text2.encode(enc)
        self.set_script(item_id, new_raw)
        return val

    # ------------------------------------------------- 全量道具索引 / 检索 / 上架
    def _index_cache_path(self) -> str:
        try:
            st = os.stat(self.cfg["client_pvf"])
            sig = f"{st.st_size}:{st.st_mtime_ns}"
        except OSError:
            sig = "0"
        return os.path.join(WORKDIR, "item_index.json"), sig

    def item_index(self, refresh: bool = False) -> Dict[int, dict]:
        """全量道具名索引 {id: {name, name2, cat, script, icon, frame}}。
        内存缓存 + 磁盘缓存（按客户端 PVF 大小/mtime 失效）。首次构建 ~1.5s。"""
        if self._item_index is not None and not refresh:
            return self._item_index
        path, sig = self._index_cache_path()
        if not refresh and os.path.exists(path):
            try:
                with open(path, "r", encoding="utf-8") as f:
                    data = json.load(f)
                if data.get("sig") == sig:
                    idx = {}
                    for row in data["items"]:
                        iid, name, name2, cat, script, icon, frame = row
                        idx[int(iid)] = {"name": name, "name2": name2, "cat": cat,
                                         "script": script, "icon": icon, "frame": frame}
                    self._item_index = idx
                    return idx
            except Exception:
                pass
        idx: Dict[int, dict] = {}
        for cat, lst in (("stackable", self.stack_lst()), ("equipment", self.equip_lst())):
            for iid in lst:
                info = self.item(iid)
                if info is None:
                    continue
                idx[iid] = {"name": info.name or "", "name2": info.name2 or "", "cat": cat,
                            "script": info.script_path, "icon": info.icon_file, "frame": info.icon_frame}
        self._item_index = idx
        try:
            rows = [[i, v["name"], v["name2"], v["cat"], v["script"], v["icon"], v["frame"]] for i, v in idx.items()]
            tmp = path + ".tmp"
            with open(tmp, "w", encoding="utf-8") as f:
                json.dump({"sig": sig, "items": rows}, f, ensure_ascii=False)
            os.replace(tmp, path)
        except Exception:
            pass
        return idx

    def sell_map(self, refresh: bool = False) -> Dict[int, List[int]]:
        """道具 id -> 正在卖它的商店号列表。"""
        if self._sell_map is not None and not refresh:
            return self._sell_map
        m: Dict[int, List[int]] = {}
        for no in sorted(self._load_shop_index()):
            try:
                sh = self.shop(no)
            except Exception:
                continue
            for iid in set(x for x in sh.items if x >= 0):
                m.setdefault(iid, []).append(no)
        self._sell_map = m
        return m

    def search_items(self, q: str, limit: int = 80, category: str = "all", with_shops: bool = True) -> dict:
        """按名字/英文名/道具 id/脚本路径检索道具；带排序（精确 id > 名字精确 > 前缀 > 包含 > 英文名 > 脚本路径）。"""
        q = (q or "").strip()
        idx = self.item_index()
        total_in_index = len(idx)
        if not q:
            return {"q": q, "total": 0, "total_indexed": total_in_index, "items": []}
        ql = q.lower()
        is_num = q.isdigit()
        qn = int(q) if is_num else -1
        scored = []
        for iid, v in idx.items():
            nm = v["name"] or ""
            n2 = v["name2"] or ""
            if category != "all" and v["cat"] != category:
                continue
            score = 0
            if is_num and iid == qn:
                score = 100
            elif nm == q:
                score = 95
            elif nm.startswith(q):
                score = 85
            elif q in nm:
                score = 70
            elif ql in nm.lower():
                score = 65
            elif ql in n2.lower():
                score = 50
            elif is_num and q in str(iid):
                score = 40
            elif ql in (v["script"] or "").lower():
                score = 20
            if score:
                scored.append((score, iid, v))
        scored.sort(key=lambda t: (-t[0], t[1]))
        total = len(scored)
        smap = self.sell_map() if with_shops else {}
        items = []
        for score, iid, v in scored[:max(1, int(limit))]:
            items.append({"id": iid, "name": v["name"], "name2": v["name2"], "cat": v["cat"],
                          "script": v["script"], "icon": v["icon"], "frame": v["frame"],
                          "shops": smap.get(iid, [])})
        return {"q": q, "total": total, "total_indexed": total_in_index, "items": items}

    def place_in_shop(self, item_id: int, shop_no: int, slot: Optional[int] = None, overwrite: bool = False) -> dict:
        """GM 检索上架：把 item_id 放进商店 shop_no。slot 为 1 起始格位；留空 = 第一个空位(-1)。
        目标格已有商品时默认拒绝；overwrite=True 才替换。"""
        idx = self.item_index()
        if item_id not in idx:
            raise KeyError(f"道具 {item_id} 不存在（stackable/equipment.lst 里都没有）")
        sh = self.shop(shop_no)
        items = list(sh.items)
        if slot is None:
            empties = [i for i, x in enumerate(items) if x < 0]
            if not empties:
                raise RuntimeError(f"商店 {shop_no} 没有空位(-1)：请指定格位并勾选覆盖，或先下架一件")
            target = empties[0]
        else:
            target = int(slot) - 1
            if target < 0 or target >= len(items):
                raise IndexError(f"商店 {shop_no} 共 {len(items)} 格，没有第 {slot} 格")
        prev = items[target]
        if prev >= 0 and not overwrite:
            pname = idx.get(prev, {}).get("name", "")
            raise RuntimeError(f"商店 {shop_no} 第 {target + 1} 格已有商品 #{prev} {pname}（覆盖请勾选「覆盖」）")
        if prev == item_id:
            return {"item": item_id, "name": idx[item_id]["name"], "shop": shop_no,
                    "slot": target + 1, "idx": target, "replaced": None, "unchanged": True}
        items[target] = item_id
        self.set_shop_items(shop_no, items)
        self._sell_map = None
        return {"item": item_id, "name": idx[item_id]["name"], "shop": shop_no,
                "slot": target + 1, "idx": target,
                "replaced": (prev if prev >= 0 else None),
                "replacedName": (idx.get(prev, {}).get("name", "") if prev >= 0 else "")}

    def remove_from_shop(self, shop_no: int, slot: int) -> dict:
        """按 1 起始格位把商品下架（该格清空为 -1）。"""
        sh = self.shop(shop_no)
        items = list(sh.items)
        idx0 = int(slot) - 1
        if idx0 < 0 or idx0 >= len(items):
            raise IndexError(f"商店 {shop_no} 共 {len(items)} 格，没有第 {slot} 格")
        prev = items[idx0]
        if prev < 0:
            raise RuntimeError(f"商店 {shop_no} 第 {slot} 格本来就是空位")
        items[idx0] = -1
        self.set_shop_items(shop_no, items)
        self._sell_map = None
        return {"shop": shop_no, "slot": int(slot), "removed": prev}

    # --------------------------------------------------------------- persist
    def pending(self) -> int:
        return self.client_pvf._dirty_count + self.server_pvf._dirty_count

    def save(self) -> None:
        self._item_index = None
        self._sell_map = None
        for pvf, path in ((self.client_pvf, self.cfg["client_pvf"]), (self.server_pvf, self.cfg["server_pvf"])):
            if not pvf._dirty_count:
                continue
            blob = pvf.to_bytes()
            # 自检：用重建后的 blob 重新解析 + 抽检条目 CRC，坏包绝不落盘
            chk = Pvf.load_bytes(blob)
            if chk.file_count != len(pvf.entries):
                raise RuntimeError(f"重建自检失败：条目数 {chk.file_count} != {len(pvf.entries)}")
            ok, msg = chk.verify_sample(96)
            if not ok:
                raise RuntimeError(f"重建自检失败：{msg}（未写盘）")
            # 备份：保留最初原始包；每次保存前把「上一版好包」存为 .prev
            bak = path + ".bak_shopstudio"
            if not os.path.exists(bak):
                with open(bak, "wb") as f:
                    f.write(pvf.raw)
            with open(path + ".prev", "wb") as f:
                f.write(pvf.raw)
            tmp = path + ".new"
            with open(tmp, "wb") as f:
                f.write(blob)
            os.replace(tmp, path)
            pvf.raw = blob
            pvf.refresh_header_from_raw()      # 关键：刷新 body_base/tree_len/tree_key/file_count
            for e in pvf.entries:
                e.dirty = False
            pvf._dirty_count = 0



# ----------------------------------------------------------- NPK 索引与贴图替换
def _scan_npk_index(npk_dir: str) -> Dict[str, str]:
    from npk import SIGN, ENTRY_SIZE, _xor_name
    import struct
    idx: Dict[str, str] = {}
    for fn in sorted(os.listdir(npk_dir)):
        if not fn.lower().endswith(".npk"):
            continue
        p = os.path.join(npk_dir, fn)
        try:
            with open(p, "rb") as f:
                head = f.read(20)
                if head[:16] != SIGN:
                    continue
                cnt = struct.unpack_from("<I", head, 16)[0]
                table = f.read(cnt * ENTRY_SIZE)
        except OSError:
            continue
        for i in range(cnt):
            rn = table[i * ENTRY_SIZE + 8:(i + 1) * ENTRY_SIZE]
            nm = _xor_name(rn)
            if not nm or "." not in nm:
                nm = rn.split(b"\x00", 1)[0].decode("ascii", "replace")
            idx.setdefault(nm.replace("\\", "/").lower(), fn)
    return idx


def load_npk_index(npk_dir: str, refresh: bool = False) -> Dict[str, str]:
    path = os.path.join(WORKDIR, "npk_index.json")
    if not refresh and os.path.exists(path):
        try:
            with open(path, "r", encoding="utf-8") as f:
                return json.load(f)
        except Exception:
            pass
    idx = _scan_npk_index(npk_dir)
    with open(path, "w", encoding="utf-8") as f:
        json.dump(idx, f, ensure_ascii=False)
    return idx


def npk_entry_of(img_field_path: str) -> str:
    """脚本里 `Item/stackable/consumption.img` -> NPK 内部 `sprite/item/stackable/consumption.img`"""
    p = img_field_path.lower().replace("\\", "/").lstrip("/")
    if p.startswith("item/"):
        p = "sprite/" + p
    if not p.startswith("sprite/"):
        p = "sprite/" + p
    return p


def find_npk(npk_dir: str, entry: str):
    entry = npk_entry_of(entry)
    idx = load_npk_index(npk_dir)
    fn = idx.get(entry)
    if not fn:
        idx = load_npk_index(npk_dir, refresh=True)
        fn = idx.get(entry)
    return fn


# ---------------------------------------------------------------------- CLI
def cli(argv: List[str]) -> int:
    if not argv or argv[0] in ("-h", "--help", "help"):
        print(__doc__)
        print(
            "命令：\n"
            "  shops                         列出全部 NPC 商店\n"
            "  shop <商店号>                 打印商店网格（8 列）\n"
            "  item <道具id>                 打印道具名字/描述/图标引用\n"
            "  set-name <id> <文本>          改名字（同时写客户端+服务端 PVF）\n"
            "  new-item <新id> --from <模板id> [--name ..] [--name2 ..] [--explain ..] [--flavor ..]\n"
            "              [--icon-frame N] [--field-frame N] [--path 相对路径] [--shop 15 --slot 9]  复制出新道具\n"
            "  item-script-get <id> <out> | item-script-set <id> <in>   导出/整体替换道具脚本（改奖池用）\n"
            "  script-fields <id>            列出脚本可改数值字段（装备的 [HP MAX]、[physical attack] 等）\n"
            "  script-set <id> \"<字段名>\" \"<新值>\"   按游戏脚本字段改数值（如 HP MAX 300->500；影响同名物品）\n"
            "  inv-chars | inv-list <角色id> [space] | inv-set <角色> <space> <slot> 字段=值...\n"
            "  inv-del <角色> <space> <slot> | inv-add <角色> <space> <slot> <道具id> [数量]  背包/金库物品编辑\n"
            "  set-name2 <id> <文本>        改英文/第二名字（[name2]）\n"
            "  set-explain <id> <文本>       改描述（[explain]）\n"
            "  set-flavor <id> <文本>        改说明（[flavor text]）\n"
            "  shop-swap <商店号> <i> <j>    交换两个格位（i/j 为 0 起始下标）\n"
            "  shop-move <商店号> <i> <j>    把 i 格移到 j 格（其余顺移）\n"
            "  shop-set <商店号> <i> <id>    指定格写道具（-1 = 清空）\n"
            "  shop-move-to <源店> <源格0起> <目标店> [目标格0起] [--copy]  跨店移动/复制商品\n"
            "  search <关键词/道具id> [--cat stackable|equipment] [--limit N]   GM 全量检索道具（名字/英文名/ID/脚本路径）\n"
            "  shop-place <道具id> <商店号> [--slot 1起格位] [--force]         把检索到的物品上架商店（留空=第一个空位）\n"
            "  shop-find <关键词>            按名字搜商店里的商品\n"
            "  en-name <中文名>              根据中文名给英文名(name2)建议（语料精确匹配/词典/音译）\n"
            "  pool-get <id> [out.json]      打印奖池 [int data]（默认项 + 奖励行 + 权重合计）\n"
            "  pool-add <id> <奖励id> <权重> <数量>  /  pool-del <id> <奖励id>  /  pool-set <id> <json>\n"
            "  make-icon <输入图> <输出28.png> [--crop x,y,w,h] [--trim] [--keybg] [--tol 24] [--q 1555|none]\n"
            "            [--strip] [--erode N] [--defringe] [--keep]   去背景/去白边/收缩/只留主体\n"
            "            [--3d] [--depth 2] [--shadow 55] [--bevel 55]  立体化 2.5D（默认 quant=none 保留半透明阴影）\n"
            "                                截图/任意 PNG -> 28x28 图标 PNG（可预览/下载）\n"
            "  icon-3d <id> <out.png> [--depth 2] [--shadow 55] [--bevel 55]   当前图标 -> 2.5D 立体化 PNG（预览/备用）\n"
            "  set-field-3d <id> [--depth 2] [--shadow 55] [--bevel 55]        当前图标 2.5D 立体化并原位写进地面帧（掉落地贴图）\n"
            "  set-icon <id> <28x28.png>     同长度原位替换 [icon] 帧（ARGB1555/BGRA 按帧类型）\n"
            "  set-field <id> <28x28.png>    同长度原位替换 [field image] 地面帧（BGRA+模板帧头）\n"
            "  icon-get <id> <out.png>       导出当前图标；field-get <id> <out.png> 导出地面贴图\n"
            "  lib-list [sprite|png]          素材库列表（贴图库=游戏提取 / png库=自己放的PNG，两个目录分开）\n"
            "  lib-extract <id> [--field]     把道具图标/地面贴图提取成28x28 PNG存入贴图库\n"
            "  lib-extract-shop <商店号> [--field]  提取整家店商品的图标到贴图库\n"
            "  lib-add <png文件...>           把 PNG 放进 PNG 库（原图保存）\n"
            "  lib-apply <sprite|png> <文件> <id> [--field]  把库里的一张图原位写进道具图标/地面帧\n"
            "  find-npk <内部路径>           查某 img 在哪个 NPK（如 sprite/item/stackable/consumption.img）\n"
            "  npk-list <npk> | npk-extract <npk> <条目> <out>\n"
            "  serve [端口=6062]             启动网页版\n"
        )
        return 0

    cmd = argv[0]
    if cmd == "serve":
        from webui import serve
        port = int(argv[1]) if len(argv) > 1 else 6062
        serve(port)
        return 0

    if cmd.startswith("npk-"):
        return _npk_cli(argv)

    st = Studio()
    if cmd == "shops":
        shops = st._load_shop_index()
        for no in sorted(shops):
            sh = st.shop(no)
            n = sum(1 for i in sh.items if i >= 0)
            print(f"{no:>5}  npc={sh.npc:<4} {sh.type:<14} 商品={n:<3} {sh.file}")
        return 0
    if cmd == "shop":
        no = int(argv[1])
        sh = st.shop(no)
        names = st.item_names(sh.items)
        print(f"商店 {no}  npc={sh.npc}  type={sh.type}  文件={sh.path}  共 {len(sh.items)} 格（7 列）")
        for r in range(0, len(sh.items), 7):
            cells = []
            for i in sh.items[r:r + 7]:
                if i < 0:
                    cells.append(f"{'--':>18}")
                else:
                    nm = names.get(i, "?")
                    cells.append(f"{i}:{nm[:12]}".ljust(18))
            print("  ".join(cells))
        return 0
    if cmd == "item":
        info = st.item(int(argv[1]))
        if not info:
            print("找不到道具")
            return 1
        print(f"id={info.id} 类别={info.category} 脚本={info.script_path}")
        print(f"name_key={info.name_key}  name={info.name}")
        print(f"explain_key={info.explain_key}  explain={info.explain[:120]}")
        print(f"flavor_key={info.flavor_key}  flavor={info.flavor[:120]}")
        print(f"icon={info.icon_file} frame={info.icon_frame}  field={info.field_file} frame={info.field_frame}")
        return 0
    if cmd == "new-item":
        return _cli_new_item(argv)

    if cmd == "set-name":
        iid = int(argv[1]); st.set_name(iid, " ".join(argv[2:]))
        st.save(); print(f"已改 {iid} 名字并写入双端 PVF")
        return 0
    if cmd == "item-script-get":
        iid = int(argv[1]); data = st.get_script(iid)
        with open(argv[2], "wb") as f: f.write(data)
        print(f"已导出 {iid} 脚本 {len(data)} 字节 -> {argv[2]}")
        return 0
    if cmd == "item-script-set":
        iid = int(argv[1]); data = open(argv[2], "rb").read()
        p = st.set_script(iid, data); st.save()
        print(f"已替换 {iid} 脚本 {p} ({len(data)}B) 并写入双端 PVF")
        return 0
    if cmd == "set-name2":
        iid = int(argv[1]); st.set_name2(iid, " ".join(argv[2:]))
        st.save(); print(f"已改 {iid} name2 并写入双端 PVF")
        return 0
    if cmd == "set-explain":
        iid = int(argv[1]); st.set_explain(iid, " ".join(argv[2:]))
        st.save(); print(f"已改 {iid} 描述并写入双端 PVF")
        return 0
    if cmd == "set-flavor":
        iid = int(argv[1]); st.set_flavor(iid, " ".join(argv[2:]))
        st.save(); print(f"已改 {iid} flavor 并写入双端 PVF")
        return 0
    if cmd in ("shop-swap", "shop-move", "shop-set"):
        no, i, j = int(argv[1]), int(argv[2]), int(argv[3])
        sh = st.shop(no)
        items = list(sh.items)
        if i < 0 or i >= len(items):
            print("下标越界"); return 1
        if cmd == "shop-swap":
            items[i], items[j] = items[j], items[i]
        elif cmd == "shop-move":
            v = items.pop(i); items.insert(j, v)
        else:
            items[i] = j
        st.set_shop_items(no, items)
        st.save()
        print(f"商店 {no} 已更新，共 {len(items)} 格")
        return 0
    if cmd == "shop-move-to":
        src, idx, dst = int(argv[1]), int(argv[2]), int(argv[3])
        rest = [a for a in argv[4:] if not a.startswith("--")]
        dst_idx = int(rest[0]) if rest else None
        res = st.move_between_shops(src, idx, dst, dst_idx, copy=("--copy" in argv))
        st.save()
        print(f"{'复制' if res['copy'] else '移动'} #{res['item']}：商店{src} 第{idx+1}格 -> 商店{dst} 第{res['slot']}格" + (f"（与 #{res['swapped']} 互换）" if res['swapped'] else ""))
        return 0
    if cmd in ("search", "gm-search", "item-search"):
        f = _flags(argv[1:])
        kwparts = []
        i = 1
        while i < len(argv):
            if argv[i].startswith("--"):
                i += 2 if (i + 1 < len(argv) and not argv[i + 1].startswith("--")) else 1
            else:
                kwparts.append(argv[i]); i += 1
        kw = " ".join(kwparts)
        res = st.search_items(kw, limit=int(f.get("limit", 30)), category=f.get("cat", "all"))
        print(f"检索「{kw}」命中 {res['total']} 条（索引 {res['total_indexed']} 件），显示前 {len(res['items'])} 条：")
        for it in res["items"]:
            where = ("  已在商店 " + ",".join(map(str, it["shops"]))) if it["shops"] else ""
            print(f"  #{it['id']}  [{it['cat']}]  {it['name'] or '(无名)'}  | {it['name2']}{where}")
        return 0
    if cmd == "shop-place":
        iid, no = int(argv[1]), int(argv[2])
        f = _flags(argv[3:])
        res = st.place_in_shop(iid, no, slot=int(f["slot"]) if "slot" in f else None,
                               overwrite=("force" in f) or ("overwrite" in f))
        st.save()
        rep = f"（替换了 #{res['replaced']} {res.get('replacedName','')}）" if res.get("replaced") else ""
        print(f"已上架 #{res['item']} {res['name']} -> 商店 {no} 第 {res['slot']} 格{rep}，并保存双端 PVF")
        return 0
    if cmd == "shop-find":
        kw = " ".join(argv[1:])
        for no in sorted(st._load_shop_index()):
            sh = st.shop(no)
            names = st.item_names(sh.items)
            hits = [(i, x) for i, x in enumerate(sh.items) if x >= 0 and kw in names.get(x, "")]
            if hits:
                print(f"商店 {no} ({sh.file}): " + ", ".join(f"[{i}]{x}:{names.get(x,'')}" for i, x in hits))
        return 0
    if cmd in ("set-icon", "set-field"):
        iid = int(argv[1]); st.patch_item_image(iid, argv[2], ground=(cmd == "set-field"))
        print(f"已同长度替换 {iid} 的{'地面贴图' if cmd == 'set-field' else '图标'}帧")
        return 0
    if cmd == "script-fields":
        for f in st.script_fields(int(argv[1])):
            print(f"  [{f['tag']}] {f['value']}")
        return 0
    if cmd == "script-set":
        tag, val = argv[2], argv[3]
        st.set_script_field(int(argv[1]), tag, val)
        st.save()
        print(f"已把 #{argv[1]} 的 [{tag}] 改为 {val}（双端 PVF）")
        return 0
    if cmd.startswith("inv-"):
        return _cli_inv(argv)
    if cmd in ("icon-3d", "set-field-3d"):
        f = _flags(argv[2:])
        iid = int(argv[1])
        dp = float(f.get("depth", 2) or 0); sh = float(f.get("shadow", 55) or 0) / 100.0; bv = float(f.get("bevel", 55) or 0) / 100.0
        if cmd == "icon-3d":
            data = st.stylize_icon_3d(iid, dp, sh, bv)
            with open(argv[2], "wb") as fh: fh.write(data)
            print(f"已生成 2.5D 立体化图标 -> {argv[2]}（depth={dp} shadow={int(sh*100)}% bevel={int(bv*100)}%）")
        else:
            r = st.set_item_field_3d(iid, dp, sh, bv)
            print(f"已把 #{iid} 的 2.5D 地面贴图原位写入 {r['npk']} 帧{r['frame']}（zlib {r['zlen']} ≤ 槽 {r['slot']}）")
        return 0
    if cmd in ("icon-get", "field-get"):
        iid = int(argv[1]); out = argv[2]
        st.export_item_image(iid, out, ground=(cmd == "field-get"))
        print(f"已导出 -> {out}")
        return 0
    if cmd == "make-icon":
        return _cli_make_icon(argv)
    if cmd.startswith("lib-"):
        return _cli_lib(argv)
    if cmd == "en-name":
        print(json.dumps(st.suggest_en(" ".join(argv[1:])), ensure_ascii=False)); return 0
    if cmd in ("pool-get", "pool-add", "pool-del", "pool-set"):
        return _cli_pool(st, argv)
    if cmd == "find-npk":
        print(find_npk(load_config()["npk_dir"], argv[1]))
        return 0
    print(f"未知命令 {cmd}")
    return 2


def _flags(args: List[str]) -> Dict[str, str]:
    out: Dict[str, str] = {}
    i = 0
    while i < len(args):
        if args[i].startswith("--"):
            k = args[i][2:].lower()
            if i + 1 < len(args) and not args[i + 1].startswith("--"):
                out[k] = args[i + 1]; i += 2
            else:
                out[k] = "1"; i += 1
        else:
            i += 1
    return out


def _cli_new_item(argv: List[str]) -> int:
    st = Studio()
    new_id = int(argv[1])
    f = _flags(argv[2:])
    if "from" not in f:
        print("用法: new-item <新id> --from <模板id> [--name 名字] [--name2 英文名] [--explain 描述] [--flavor 说明] [--icon-frame 帧] [--field-frame 帧] [--path 相对路径] [--shop 商店号 --slot 1起始格] [--force]")
        return 2
    res = st.clone_item(
        int(f["from"]), new_id,
        name=f.get("name"), name2=f.get("name2"), explain=f.get("explain"), flavor=f.get("flavor"),
        icon_frame=int(f["icon-frame"]) if "icon-frame" in f else None,
        field_frame=int(f["field-frame"]) if "field-frame" in f else None,
        script_path=f.get("path"),
        shop_no=int(f["shop"]) if "shop" in f else None,
        slot=int(f["slot"]) if "slot" in f else None,
        force="force" in f,
    )
    st.save()
    print("已复制新道具:", res)
    return 0


def _cli_inv(argv: List[str]) -> int:
    import inventory as INV
    cfg = load_config()
    db = cfg["db_path"]
    cmd = argv[0]
    if cmd == "inv-chars":
        for c in INV.list_chars(db):
            print(f"角色 {c['id']}: {c['name']} (job {c['job']}, lv {c['level']}, account {c['account']}, 金库容量 {c['cargo_capacity']})")
        return 0
    if cmd == "inv-list":
        ch = int(argv[1]); sp = int(argv[2]) if len(argv) > 2 else None
        st = Studio()
        for it in INV.list_items(db, ch, sp):
            info = st.item(it["itemKey"]); nm = info.name if info else "?"
            print(f"[{it['space']}:{it['spaceName']}] slot{it['slot']:>3} #{it['itemKey']} {nm[:18]} cnt={it['count']} dur={it['durability']} enh={it['enhanceType']}/{it['enhanceValue']} upgrade={it['upgrade']} reseal={it['reseal']} sealed={it['sealed']} ench={it['enchantCard']}")
        return 0
    if cmd == "inv-set":
        ch, sp, slot = int(argv[1]), int(argv[2]), int(argv[3])
        fields = {}
        for kv in argv[4:]:
            k, v = kv.split("=", 1); fields[k] = int(v)
        print("OK", INV.update_item(db, ch, sp, slot, fields))
        return 0
    if cmd == "inv-del":
        print("OK", INV.delete_item(db, int(argv[1]), int(argv[2]), int(argv[3]))); return 0
    if cmd == "inv-add":
        print("OK", INV.add_item(db, int(argv[1]), int(argv[2]), int(argv[3]), int(argv[4]),
                                 int(argv[5]) if len(argv) > 5 else 1)); return 0
    print("未知 inv 命令"); return 2


def _cli_lib(argv: List[str]) -> int:
    import assetlib
    cmd = argv[0]
    if cmd == "lib-list":
        which = argv[1] if len(argv) > 1 else "sprite"
        for e in assetlib.list_lib(which):
            if which == "sprite":
                print(f"{e['file']}  <#{e['itemId']} {e['itemName']} {e['kind']} {e['img']}:{e['frame']}>")
            else:
                print(f"{e['file']}  {e['w']}x{e['h']}  {e['origName']}")
        return 0
    if cmd == "lib-extract":
        st = Studio()
        e = assetlib.extract_item(st, int(argv[1]), ground=("--field" in argv))
        print("已入贴图库:", e["file"], "(重复)" if e.get("dup") else "")
        return 0
    if cmd == "lib-extract-shop":
        st = Studio()
        res = assetlib.extract_shop(st, int(argv[1]), ground=("--field" in argv))
        ok = sum(1 for x in res if "file" in x)
        print(f"已提取 {ok} 张贴图到贴图库（失败 {len(res) - ok}）")
        return 0
    if cmd == "lib-add":
        for p in argv[1:]:
            e = assetlib.add_png_file(p)
            print("已入 PNG 库:", e["file"], "(重复)" if e.get("dup") else "")
        return 0
    if cmd == "lib-apply":
        st = Studio()
        which, fn, iid = argv[1], argv[2], int(argv[3])
        r = assetlib.apply_to_item(st, which, fn, iid, ground=("--field" in argv))
        print(f"已写入 #{iid}: {r['npk']} {r['entry']} 帧{r['frame']} (zlib {r['zlen']} <= slot {r['slot']})")
        return 0
    print("未知 lib 命令")
    return 2


def _cli_pool(st: Studio, argv: List[str]) -> int:
    cmd = argv[0]
    iid = int(argv[1])
    if cmd == "pool-get":
        pool = st.get_pool(iid)
        print(json.dumps(pool, ensure_ascii=False))
        if len(argv) > 2:
            with open(argv[2], "w", encoding="utf-8") as f:
                json.dump(pool, f, ensure_ascii=False, indent=2)
        return 0
    pool = st.get_pool(iid)
    if not pool.get("found"):
        print("该道具没有 [int data] 奖池段"); return 1
    style = pool["style"]
    if cmd == "pool-add":
        rid, weight = int(argv[2]), int(argv[3])
        cnt = int(argv[4]) if len(argv) > 4 else 1
        rows = pool["rows"]
        hit = False
        for r in rows:
            if r["id"] == rid:
                r["weight"] = weight
                if style == 3:
                    r["count"] = cnt
                hit = True
                break
        if not hit:
            rows.append({"id": rid, "weight": weight, "count": cnt} if style == 3 else {"id": rid, "weight": weight})
        res = st.set_pool(iid, style, pool["default"], rows)
    elif cmd == "pool-del":
        rid = int(argv[2])
        rows = [r for r in pool["rows"] if r["id"] != rid]
        res = st.set_pool(iid, style, pool["default"], rows)
    else:  # pool-set <id> <json file>
        with open(argv[2], "r", encoding="utf-8") as f:
            newp = json.load(f)
        res = st.set_pool(iid, int(newp.get("style", style)), newp["default"], newp["rows"])
    st.save()
    tot = res.get("weight_total")
    print(f"已保存奖池: {iid} 共 {len(res['rows'])} 行" + (f"，权重合计 {tot}" if tot is not None else ""))
    if tot is not None and tot != 100000:
        print("注意：权重合计不是 100000")
    return 0


def _cli_make_icon(argv: List[str]) -> int:
    from PIL import Image
    import img as imgmod
    if len(argv) < 3:
        print("用法: make-icon <输入图> <输出.png> [--crop x,y,w,h] [--trim] [--keybg] [--tol 24] [--q 1555|none]")
        return 2
    src, out = argv[1], argv[2]
    f = _flags(argv[3:])
    im = Image.open(src).convert("RGBA")
    if "trim" in f:
        im = imgmod.trim_to_content(im, int(f.get("tol", 24)))
    elif "crop" in f:
        x, y, w, h = [int(v) for v in f["crop"].split(",")]
        im = im.crop((x, y, x + w, y + h))
    use3d = ("3d" in f) or ("d3d" in f)
    quant = f.get("q") or ("none" if use3d else "1555")
    res = imgmod.prepare_icon(im, quant=quant, keybg="keybg" in f, key_tol=int(f.get("tol", 24)),
                              strip_bg="strip" in f, erode=int(f.get("erode", 0) or 0),
                              defringe=1 if "defringe" in f else 0, keep_main="keep" in f)
    if use3d:
        res = imgmod.stylize_2_5d(res, depth=float(f.get("depth", 2) or 0),
                                  shadow=float(f.get("shadow", 55) or 0) / 100.0,
                                  bevel=float(f.get("bevel", 55) or 0) / 100.0)
    res.save(out)
    print(f"已生成 28x28 {'2.5D 立体化 ' if use3d else ''}图标 -> {out} (quant={quant}, keybg={'keybg' in f}"
          + (f", depth={f.get('depth',2)} shadow={f.get('shadow',55)}% bevel={f.get('bevel',55)}%" if use3d else "") + ")")
    return 0


def _npk_cli(argv: List[str]) -> int:
    from npk import Npk
    cfg = load_config()
    cmd = argv[0]
    if cmd == "npk-list":
        n = Npk(argv[1])
        for e in n.entries:
            print(f"{e.size:>10}  {e.name}")
        return 0
    if cmd == "npk-extract":
        n = Npk(argv[1])
        data = n.read(argv[2])
        with open(argv[3], "wb") as f:
            f.write(data)
        print(f"已导出 {len(data)} 字节 -> {argv[3]}")
        return 0
    if cmd == "npk-replace":
        n = Npk(argv[1])
        with open(argv[3], "rb") as f:
            data = f.read()
        n.replace(argv[2], data)
        n.save()
        print(f"已替换 {argv[2]} -> {len(data)} 字节; 原文件备份为 .bak_shopstudio")
        return 0
    if cmd == "npk-install":
        import shutil
        dst = os.path.join(cfg["npk_dir"], os.path.basename(argv[1]))
        if os.path.exists(dst) and not os.path.exists(dst + ".bak_shopstudio"):
            shutil.copy2(dst, dst + ".bak_shopstudio")
        shutil.copy2(argv[1], dst)
        print(f"已安装 {dst}")
        return 0
    print("未知 npk 命令")
    return 2


if __name__ == "__main__":
    sys.exit(cli(sys.argv[1:]))
