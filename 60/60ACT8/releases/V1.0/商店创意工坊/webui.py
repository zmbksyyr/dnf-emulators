"""ACT8 商店工坊 —— 本地网页版（stdlib http.server，Pillow 用于贴图帧校验）。

启动:  python act8_shop.py serve [端口，默认 6062]
打开:  http://127.0.0.1:6062/
"""
from __future__ import annotations

import json
import os
import tempfile
import threading
import urllib.parse
import zlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

from act8_shop import Studio, find_npk, load_config, npk_entry_of
import assetlib
import inventory as INV

HERE = os.path.dirname(os.path.abspath(__file__))
WEB = os.path.join(HERE, "web")

_lock = threading.Lock()
_st: Studio | None = None
_png_cache: dict = {}
_PNG_CACHE_MAX = 4000


def studio() -> Studio:
    global _st
    if _st is None:
        _st = Studio(load_config())
    return _st


def _shop_payload(st: Studio, no: int) -> dict:
    sh = st.shop(no)
    names = st.item_names(sh.items)
    items = []
    for idx, iid in enumerate(sh.items):
        items.append({
            "idx": idx,
            "id": iid,
            "name": names.get(iid, "") if iid >= 0 else "",
        })
    info = st._load_shop_index()[no]
    return {"no": no, "npc": sh.npc, "type": sh.type, "file": info.file, "items": items, "cols": 7}


def _shops_payload(st: Studio) -> list:
    out = []
    for no in sorted(st._load_shop_index()):
        sh = st.shop(no)
        n = sum(1 for i in sh.items if i >= 0)
        out.append({"no": no, "npc": sh.npc, "type": sh.type, "file": sh.file, "count": n})
    return out


def _item_payload(st: Studio, iid: int) -> dict:
    info = st.item(iid)
    if info is None:
        return {"found": False, "id": iid}
    return {
        "found": True, "id": iid,
        "name": info.name, "name2": info.name2, "explain": info.explain, "flavor": info.flavor,
        "name_key": info.name_key, "name2_key": info.name2_key,
        "explain_key": info.explain_key, "flavor_key": info.flavor_key,
        "category": info.category, "script": info.script_path,
        "icon": info.icon_file, "icon_frame": info.icon_frame,
        "field": info.field_file, "field_frame": info.field_frame,
    }


def _server_running() -> bool:
    import socket
    s = socket.socket(); s.settimeout(0.25)
    try:
        return s.connect_ex(("127.0.0.1", 7001)) == 0
    except Exception:
        return False
    finally:
        s.close()


def _inv_items(st, db: str, char_id: int, space):
    rows = INV.list_items(db, char_id, space)
    for r in rows:
        info = st.item(r["itemKey"])
        r["name"] = info.name if info else ""
        if r["enchantCard"]:
            e = st.item(r["enchantCard"])
            r["enchantName"] = e.name if e else ""
        else:
            r["enchantName"] = ""
    return rows


class Handler(BaseHTTPRequestHandler):
    server_version = "ACT8ShopStudio/1.1"

    # ------------------------------------------------------------ helpers
    def _send(self, code: int, body: bytes, ctype: str = "application/json; charset=utf-8", note: str = ""):
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        if note:
            self.send_header("X-Act8-Compacted", note)
        self.end_headers()
        self.wfile.write(body)

    def _json(self, obj, code: int = 200):
        self._send(code, json.dumps(obj, ensure_ascii=False).encode("utf-8"))

    def _read_json(self) -> dict:
        n = int(self.headers.get("Content-Length") or 0)
        raw = self.rfile.read(n) if n else b"{}"
        return json.loads(raw.decode("utf-8"))

    def log_message(self, fmt, *args):
        pass

    # --------------------------------------------------------------- GET
    def do_GET(self):
        u = urllib.parse.urlparse(self.path)
        q = urllib.parse.parse_qs(u.query)
        path = u.path
        try:
            if path in ("/", "/index.html"):
                with open(os.path.join(WEB, "index.html"), "rb") as f:
                    self._send(200, f.read(), "text/html; charset=utf-8")
                return
            if path == "/api/lib/file":
                which = (q.get("lib") or ["sprite"])[0]
                self._send(200, assetlib.read_lib(which, q["file"][0]), "image/png")
                return
            if path == "/api/icon":
                iid = int(q["id"][0])
                kind = (q.get("kind") or ["icon"])[0]
                key = (iid, kind)
                blob = _png_cache.get(key)
                if blob is None:
                    with _lock:
                        st = studio()
                        blob = st.image_png_bytes(iid, ground=(kind == "field"))
                    if len(_png_cache) > _PNG_CACHE_MAX:
                        _png_cache.clear()
                    _png_cache[key] = blob
                self._send(200, blob, "image/png")
                return
            with _lock:
                st = studio()
                if path == "/api/search":
                    kw = (q.get("q") or [""])[0]
                    lim = int((q.get("limit") or ["80"])[0])
                    cat = (q.get("cat") or ["all"])[0]
                    self._json(st.search_items(kw, limit=lim, category=cat))
                elif path == "/api/shops":
                    self._json(_shops_payload(st))
                elif path == "/api/shop":
                    self._json(_shop_payload(st, int(q["no"][0])))
                elif path == "/api/item":
                    self._json(_item_payload(st, int(q["id"][0])))
                elif path == "/api/status":
                    self._json({
                        "pending": st.pending(),
                        "client_pvf": st.cfg["client_pvf"],
                        "server_pvf": st.cfg["server_pvf"],
                        "npk_dir": st.cfg["npk_dir"],
                    })
                elif path == "/api/inv/chars":
                    self._json({"serverRunning": _server_running(), "chars": INV.list_chars(st.cfg["db_path"])})
                elif path == "/api/inv/items":
                    ch = int(q["char"][0])
                    sp = int(q["space"][0]) if q.get("space") else None
                    self._json({"items": _inv_items(st, st.cfg["db_path"], ch, sp), "serverRunning": _server_running()})
                elif path == "/api/script/fields":
                    self._json({"fields": st.script_fields(int(q["id"][0]))})
                elif path == "/api/lib/list":
                    self._json(assetlib.list_lib((q.get("lib") or ["sprite"])[0]))
                elif path == "/api/name/en":
                    zh = (q.get("zh") or [""])[0]
                    self._json(st.suggest_en(zh))
                elif path == "/api/pool":
                    self._json(st.get_pool(int(q["id"][0])))
                elif path == "/api/npk/find":
                    entry = npk_entry_of(q["entry"][0])
                    fn = find_npk(st.cfg["npk_dir"], entry)
                    self._json({"npk": fn, "entry": entry})
                else:
                    self._json({"error": "not found"}, 404)
        except Exception as ex:  # noqa: BLE001
            self._json({"error": str(ex)}, 500)

    # -------------------------------------------------------------- POST
    def do_POST(self):
        u = urllib.parse.urlparse(self.path)
        q = urllib.parse.parse_qs(u.query)
        path = u.path
        try:
            if path == "/api/image/upload":
                self._image_upload(q)
                return
            if path == "/api/lib/png-upload":
                n = int(self.headers.get("Content-Length") or 0)
                data = self.rfile.read(n)
                name = (q.get("name") or ["upload.png"])[0]
                self._json({"ok": True, "entry": assetlib.add_png(data, name)})
                return
            if path == "/api/icon/make":
                self._icon_make(q)
                return
            if path == "/api/icon/bbox":
                self._icon_bbox(q)
                return
            body = self._read_json()
            with _lock:
                st = studio()
                if path == "/api/shop":
                    items = [int(x) for x in body["items"]]
                    st.set_shop_items(int(body["no"]), items)
                    self._json({"ok": True, "shop": _shop_payload(st, int(body["no"]))})
                elif path == "/api/shop/place":
                    res = st.place_in_shop(int(body["id"]), int(body["shop"]),
                                           slot=int(body["slot"]) if body.get("slot") not in (None, "", 0) else None,
                                           overwrite=bool(body.get("overwrite")))
                    self._json({"ok": True, "result": res, "shop": _shop_payload(st, int(body["shop"])),
                                "pending": st.pending(), "item": _item_payload(st, int(body["id"]))})
                elif path == "/api/shop/remove":
                    res = st.remove_from_shop(int(body["shop"]), int(body["slot"]))
                    self._json({"ok": True, "result": res, "shop": _shop_payload(st, int(body["shop"])),
                                "pending": st.pending()})
                elif path == "/api/shop/move":
                    res = st.move_between_shops(int(body["fromShop"]), int(body["fromIdx"]), int(body["toShop"]),
                                                int(body["toIdx"]) if body.get("toIdx") is not None else None,
                                                copy=bool(body.get("copy")))
                    out = {"ok": True, "result": res, "from": _shop_payload(st, int(body["fromShop"]))}
                    if int(body["toShop"]) != int(body["fromShop"]):
                        out["to"] = _shop_payload(st, int(body["toShop"]))
                    self._json(out)
                elif path == "/api/item/clone":
                    nid = int(body["newId"])
                    res = st.clone_item(
                        int(body["src"]), nid,
                        name=body.get("name"), name2=body.get("name2"),
                        explain=body.get("explain"), flavor=body.get("flavor"),
                        shop_no=int(body["shop"]) if body.get("shop") else None,
                        slot=int(body["slot"]) if body.get("slot") else None,
                    )
                    resp = {"ok": True, "result": res, "pending": st.pending(), "item": _item_payload(st, nid)}
                    if body.get("shop"):
                        resp["shop"] = _shop_payload(st, int(body["shop"]))
                    self._json(resp)
                elif path == "/api/item":
                    iid = int(body["id"])
                    if "name" in body:
                        st.set_name(iid, body["name"])
                    if "name2" in body and body["name2"] is not None:
                        try:
                            st.set_name2(iid, body["name2"])
                        except KeyError:
                            pass
                    if "explain" in body:
                        st.set_explain(iid, body["explain"])
                    if "flavor" in body:
                        st.set_flavor(iid, body["flavor"])
                    self._json({"ok": True, "item": _item_payload(st, iid), "pending": st.pending()})
                elif path == "/api/pool":
                    res = st.set_pool(int(body["id"]), int(body["style"]), body["default"], body["rows"])
                    self._json({"ok": True, "pool": res, "pending": st.pending()})
                elif path == "/api/inv/update":
                    fields = {k: int(v) for k, v in (body.get("fields") or {}).items()}
                    INV.update_item(st.cfg["db_path"], int(body["char"]), int(body["space"]), int(body["slot"]), fields)
                    self._json({"ok": True, "items": _inv_items(st, st.cfg["db_path"], int(body["char"]), int(body["space"]))})
                elif path == "/api/inv/delete":
                    INV.delete_item(st.cfg["db_path"], int(body["char"]), int(body["space"]), int(body["slot"]))
                    self._json({"ok": True, "items": _inv_items(st, st.cfg["db_path"], int(body["char"]), int(body["space"]))})
                elif path == "/api/inv/add":
                    INV.add_item(st.cfg["db_path"], int(body["char"]), int(body["space"]), int(body["slot"]), int(body["itemKey"]), int(body.get("count") or 1))
                    self._json({"ok": True, "items": _inv_items(st, st.cfg["db_path"], int(body["char"]), int(body["space"]))})
                elif path == "/api/script/field":
                    iid = int(body["id"])
                    st.set_script_field(iid, body["tag"], str(body["value"]))
                    self._json({"ok": True, "pending": st.pending(), "fields": st.script_fields(iid)})
                elif path == "/api/lib/extract":
                    kind = body.get("kind", "icon")
                    self._json({"ok": True, "entry": assetlib.extract_item(st, int(body["id"]), ground=(kind == "field"))})
                elif path == "/api/lib/extract-shop":
                    kind = body.get("kind", "icon")
                    res = assetlib.extract_shop(st, int(body["shop"]), ground=(kind == "field"))
                    self._json({"ok": True, "count": len(res), "entries": res})
                elif path == "/api/lib/delete":
                    self._json({"ok": assetlib.delete_lib(body["lib"], body["file"])})
                elif path == "/api/lib/apply":
                    kind = body.get("kind", "icon")
                    res = assetlib.apply_to_item(st, body["lib"], body["file"], int(body["id"]), ground=(kind == "field"))
                    res["ok"] = True
                    self._json(res)
                elif path == "/api/save":
                    st.save()
                    self._json({"ok": True, "pending": st.pending()})
                elif path == "/api/reload":
                    import act8_shop as A
                    global _st
                    _st = A.Studio(load_config())
                    _png_cache.clear()
                    self._json({"ok": True})
                else:
                    self._json({"error": "not found"}, 404)
        except Exception as ex:  # noqa: BLE001
            self._json({"error": str(ex)}, 500)

    def _image_upload(self, q):
        """同长度原位替换一帧：PNG(28x28 RGBA) -> ARGB1555/BGRA(zlib) 写入原帧槽。"""
        iid = int(q["id"][0])
        kind = (q.get("kind") or ["icon"])[0]
        n = int(self.headers.get("Content-Length") or 0)
        data = self.rfile.read(n)
        fd, tmp = tempfile.mkstemp(suffix=".png")
        try:
            with os.fdopen(fd, "wb") as f:
                f.write(data)
            with _lock:
                st = studio()
                res = st.patch_item_image(iid, tmp, ground=(kind == "field"))
            _png_cache.pop((iid, kind), None)
            res["ok"] = True
            self._json(res)
        finally:
            try:
                os.remove(tmp)
            except OSError:
                pass

    def _icon_make(self, q):
        """截图/任意 PNG -> 可选自动裁切或按矩形裁切 -> 28x28 -> 按目标帧类型量化 -> 返回 PNG。"""
        import io
        from PIL import Image
        import img as imgmod
        n = int(self.headers.get("Content-Length") or 0)
        data = self.rfile.read(n)
        iid = int(q["id"][0])
        kind = (q.get("kind") or ["icon"])[0]
        tol = int((q.get("tol") or ["24"])[0])
        im = Image.open(io.BytesIO(data)).convert("RGBA")
        if (q.get("trim") or ["0"])[0] == "1":
            im = imgmod.trim_to_content(im, tol)
        elif "x" in q and "w" in q:
            x, y, w, h = [int(q[k][0]) for k in ("x", "y", "w", "h")]
            x0 = max(0, min(im.width - 1, x)); y0 = max(0, min(im.height - 1, y))
            x1 = min(im.width, x + w); y1 = min(im.height, y + h)
            if x1 > x0 and y1 > y0:
                im = im.crop((x0, y0, x1, y1))
        try:
            with _lock:
                ftype = studio().frame_type(iid, ground=(kind == "field"))
        except Exception:
            ftype = 16 if kind == "field" else 14
        quant = "1555" if ftype == 14 else "none"
        out = imgmod.prepare_icon(im, quant=quant,
                                  keybg=(q.get("keybg") or ["0"])[0] == "1", key_tol=tol,
                                  strip_bg=(q.get("strip") or ["0"])[0] == "1",
                                  erode=int((q.get("erode") or ["0"])[0]),
                                  defringe=1 if (q.get("defringe") or ["0"])[0] == "1" else 0,
                                  keep_main=(q.get("keep") or ["0"])[0] == "1")
        if (q.get("d3d") or q.get("3d") or ["0"])[0] == "1":
            out = imgmod.stylize_2_5d(
                out,
                depth=float((q.get("depth") or ["2"])[0]),
                shadow=float((q.get("shadow") or ["55"])[0]) / 100.0,
                bevel=float((q.get("bevel") or ["55"])[0]) / 100.0,
            )
        # 预览即终稿：若输出超过目标帧槽，则自动压色（与上传时 patch_item_image 的自动压缩一致）
        note = ""
        try:
            with _lock:
                ftype2, slot = studio().frame_info(iid, ground=(kind == "field"))
            z = zlib.compress(imgmod._encode_pixels(out, ftype2), 9)
            if len(z) > slot:
                out, z2, nc, ash = imgmod.compact_to_budget(out, ftype2, slot)
                note = f"colors={nc};shadowAlpha={ash};zlen={z2};slot={slot}"
        except Exception:
            pass
        buf = io.BytesIO()
        out.save(buf, "PNG")
        self._send(200, buf.getvalue(), "image/png", note)

    def _icon_bbox(self, q):
        import io
        from PIL import Image
        import numpy as np
        import img as imgmod
        n = int(self.headers.get("Content-Length") or 0)
        data = self.rfile.read(n)
        tol = int((q.get("tol") or ["24"])[0])
        im = Image.open(io.BytesIO(data)).convert("RGBA")
        a = np.asarray(im).astype(np.int16)
        bg = imgmod._bg_color(im)
        diff = np.abs(a[:, :, :3] - bg).max(axis=2)
        ys, xs = np.where((diff > tol) | (a[:, :, 3] > 8))
        if len(xs) == 0:
            self._json({"x": 0, "y": 0, "w": im.width, "h": im.height, "imageW": im.width, "imageH": im.height})
            return
        side = int(max(xs.max() - xs.min() + 1, ys.max() - ys.min() + 1))
        cx = int((xs.min() + xs.max()) // 2); cy = int((ys.min() + ys.max()) // 2)
        x0 = max(0, min(im.width - side, cx - side // 2)); y0 = max(0, min(im.height - side, cy - side // 2))
        self._json({"x": x0, "y": y0, "w": min(side, im.width), "h": min(side, im.height),
                    "imageW": im.width, "imageH": im.height})


def serve(port: int = 6062):
    st = studio()
    print(f"[ACT8商店工坊] 客户端PVF: {st.cfg['client_pvf']}")
    print(f"[ACT8商店工坊] 服务端PVF: {st.cfg['server_pvf']}")
    print(f"[ACT8商店工坊] 已载入 {len(st._load_shop_index())} 家商店，打开 http://127.0.0.1:{port}/")
    srv = ThreadingHTTPServer(("127.0.0.1", port), Handler)
    if not os.environ.get("ACT8_NO_BROWSER"):
        import webbrowser
        threading.Timer(0.8, lambda: webbrowser.open(f"http://127.0.0.1:{port}/")).start()
    try:
        srv.serve_forever()
    except KeyboardInterrupt:
        pass
