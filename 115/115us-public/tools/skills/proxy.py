#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
技能词条生成器 · 最小本地代理（只用 Python 标准库）

用途：
  1. 静态托管本目录（index.html / assets / data）；
  2. 把 /pvf/* 转发到 PVFUT 27001 Client API，绕开浏览器跨域/私网限制；
  3. /pvf/packinfo 读取当前加载包路径、字节数并计算外壳 SHA256。

说明：
  页面本身把技能表固化在 data/skills.js，双击 index.html 即可用，不需要本代理。
  只有想从浏览器直接查询 PVF、或重新抓取技能表时才需要启动它。

启动：
  python proxy.py
  python proxy.py 8810
  set PVF_UPSTREAM=http://127.0.0.1:27001/Api/PvfUtiltiy && python proxy.py

打开：
  http://127.0.0.1:8810/index.html
  API 基址填 http://127.0.0.1:8810/pvf
"""

import hashlib
import json
import os
import sys
import threading
import urllib.error
import urllib.parse
import urllib.request
from http.server import ThreadingHTTPServer, SimpleHTTPRequestHandler

ROOT = os.path.dirname(os.path.abspath(__file__))
UPSTREAM = os.environ.get("PVF_UPSTREAM", "http://127.0.0.1:27001/Api/PvfUtiltiy").rstrip("/")

PACK_CACHE = {}
PACK_LOCK = threading.Lock()


def upstream_json(path):
    with urllib.request.urlopen(UPSTREAM + path, timeout=15) as resp:
        return json.loads(resp.read().decode("utf-8"))


def file_sha256(path, force=False):
    st = os.stat(path)
    key = (os.path.abspath(path), st.st_size, st.st_mtime_ns)
    if not force:
        with PACK_LOCK:
            if key in PACK_CACHE:
                return PACK_CACHE[key], st, True
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(4 * 1024 * 1024), b""):
            h.update(chunk)
    sha = h.hexdigest().upper()
    with PACK_LOCK:
        PACK_CACHE.clear()
        PACK_CACHE[key] = sha
    return sha, st, False


class Handler(SimpleHTTPRequestHandler):
    server_version = "SkillEtcGenProxy/1.0"

    def __init__(self, *args, **kwargs):
        super().__init__(*args, directory=ROOT, **kwargs)

    def log_message(self, fmt, *args):
        sys.stdout.write("[proxy] " + (fmt % args) + "\n")

    def end_headers(self):
        self.send_header("Access-Control-Allow-Origin", "*")
        self.send_header("Access-Control-Allow-Methods", "GET, POST, OPTIONS")
        self.send_header("Access-Control-Allow-Headers", "Content-Type")
        super().end_headers()

    def do_OPTIONS(self):
        self.send_response(204)
        self.end_headers()

    def _proxy(self, method):
        suffix = self.path[len("/pvf"):]
        if not suffix.startswith("/"):
            suffix = "/" + suffix
        url = UPSTREAM + suffix
        length = int(self.headers.get("Content-Length", "0") or 0)
        body = self.rfile.read(length) if length else None
        req = urllib.request.Request(url, data=body, method=method)
        try:
            with urllib.request.urlopen(req, timeout=30) as resp:
                data = resp.read()
                self.send_response(resp.status)
                self.send_header("Content-Type", resp.headers.get("Content-Type", "application/json;charset=UTF-8"))
                self.send_header("Content-Length", str(len(data)))
                self.end_headers()
                self.wfile.write(data)
        except urllib.error.HTTPError as e:
            data = e.read()
            self.send_response(e.code)
            self.send_header("Content-Type", "application/json;charset=UTF-8")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)
        except Exception as e:
            msg = ('{"Data":null,"IsError":true,"Msg":"proxy upstream error: %s","ErrorId":-1}'
                   % str(e).replace('"', "'")).encode("utf-8")
            self.send_response(502)
            self.send_header("Content-Type", "application/json;charset=UTF-8")
            self.send_header("Content-Length", str(len(msg)))
            self.end_headers()
            self.wfile.write(msg)

    def _packinfo(self):
        qs = urllib.parse.parse_qs(urllib.parse.urlparse(self.path).query)
        force = qs.get("refresh", ["0"])[0].lower() in ("1", "true", "yes")
        try:
            info = upstream_json("/GetPvfPackFilePath")
            path = (info.get("Data") or "").strip()
            if not path:
                raise RuntimeError("GetPvfPackFilePath 返回空路径")
            if not os.path.isfile(path):
                raise RuntimeError("当前包文件不存在: " + path)
            sha, st, cached = file_sha256(path, force)
            payload = {
                "Data": {
                    "path": path, "size": st.st_size, "mtime": int(st.st_mtime),
                    "sha256": sha, "cached": cached, "method": "sha256(shell file)",
                },
                "IsError": False, "Msg": None, "ErrorId": 0,
            }
            code = 200
        except Exception as e:
            payload = {"Data": None, "IsError": True, "Msg": "packinfo: %s" % e, "ErrorId": -1}
            code = 502
        data = json.dumps(payload, ensure_ascii=False).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json;charset=UTF-8")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        if self.path.split("?", 1)[0] == "/pvf/packinfo":
            return self._packinfo()
        if self.path.startswith("/pvf"):
            return self._proxy("GET")
        return super().do_GET()

    def do_POST(self):
        if self.path.startswith("/pvf"):
            return self._proxy("POST")
        self.send_error(405, "Only /pvf supports POST")


def main():
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 8810
    print("技能词条生成器代理")
    print("  dir :", ROOT)
    print("  pvf :", UPSTREAM)
    print("  打开: http://127.0.0.1:%d/index.html" % port)
    print("  包信息: http://127.0.0.1:%d/pvf/packinfo" % port)
    print("  Ctrl+C 停止")
    ThreadingHTTPServer(("127.0.0.1", port), Handler).serve_forever()


if __name__ == "__main__":
    main()
