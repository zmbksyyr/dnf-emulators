#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
技能词条生成器 · 技能表抓取脚本（只读 PVF）

从 PVFUT 27001 REST 接口读取各职业 skill/*.lst 与技能 .skl，
生成 data/skills.json 与 data/skills.js（页面双击即用，无需联网）。

用法：
  python tools/fetch_skills.py
  set PVF_BASE=http://127.0.0.1:27001/Api/PvfUtiltiy && python tools/fetch_skills.py

注意：
  - 只调用 GetFileContent 读取原文，不写 PVF、不重封包。
  - PVF 必须已由业主在 PVFUT 中加载为 115US 正式包。
"""

import concurrent.futures
import datetime
import json
import os
import sys
import urllib.parse
import urllib.request

BASE = os.environ.get("PVF_BASE", "http://127.0.0.1:27001/Api/PvfUtiltiy").rstrip("/")
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUTDIR = os.path.join(ROOT, "data")

JOBS = [
    ("swordman", "swordmanskill.lst", "swordman", "鬼剑士", False),
    ("atswordman", "atswordmanskill.lst", "at swordman", "剑魂", True),
    ("demonicswordman", "dsswordmanskill.lst", "demonic swordman", "鬼泣", True),
    ("fighter", "fighterskill.lst", "fighter", "格斗家", True),
    ("atfighter", "atfighterskill.lst", "at fighter", "散打", True),
    ("gunner", "gunnerskill.lst", "gunner", "神枪手", True),
    ("atgunner", "atgunnerskill.lst", "at gunner", "枪炮师", True),
    ("mage", "mageskill.lst", "mage", "魔法师", True),
    ("atmage", "atmageskill.lst", "at mage", "元素师", True),
    ("priest", "priestskill.lst", "priest", "圣职者", True),
    ("atpriest", "atpriestskill.lst", "at priest", "圣骑士", False),
    ("thief", "thiefskill.lst", "thief", "盗贼", True),
    ("knight", "knight.lst", "knight", "守护者", False),
    ("demoniclancer", "demoniclancerskill.lst", "demonic lancer", "魔枪士", True),
    ("gunblader", "gunbladerskill.lst", "gun blader", "枪剑士", False),
    ("archer", "archerskill.lst", "archer", "弓箭手", True),
    ("creatormage", "creatormageskill.lst", "creator mage", "缔造者", True),
]
TYPE_CODE = {"passive": 0, "active": 1, "vp1": 2, "vp2": 3, "default": 4}


def fetch(path):
    url = BASE + "/GetFileContent?filePath=" + urllib.parse.quote(path, safe="")
    for _ in range(3):
        try:
            with urllib.request.urlopen(url, timeout=30) as resp:
                obj = json.loads(resp.read().decode("utf-8"))
            return None if obj.get("IsError") else obj.get("Data")
        except Exception:
            pass
    return None


def parse_name(txt):
    lines = txt.split("\n")
    for i, ln in enumerate(lines):
        if ln.strip() == "[name]":
            for j in range(i + 1, min(i + 6, len(lines))):
                s = lines[j].strip()
                if not s or s.startswith("//"):
                    continue
                return s.strip("`")
    return ""


def parse_scalar(txt, tag):
    lines = txt.split("\n")
    for i, ln in enumerate(lines):
        if ln.strip() == tag:
            for j in range(i + 1, min(i + 4, len(lines))):
                s = lines[j].strip()
                if not s or s.startswith("//"):
                    continue
                return s.split("\t")[0].strip("`")
    return ""


def parse_skill(job, sid, relpath):
    parts = relpath.split("/")
    base = parts[-1]
    txt = fetch("skill/%s/%s" % (job, base))
    if not txt and len(parts) > 1:
        txt = fetch("skill/" + "/".join([parts[0].lower()] + parts[1:]))
    if not txt:
        return None
    lvl = parse_scalar(txt, "[required level]")
    return {
        "job": job, "id": int(sid), "name": parse_name(txt),
        "level": int(lvl) if lvl.isdigit() else None,
        "type": parse_scalar(txt, "[type]").strip("[]"),
        "file": relpath,
    }


def main():
    skills, fails = [], []
    for job, lst, token, label, verified in JOBS:
        data = fetch("skill/" + lst)
        if not data:
            fails.append(lst)
            continue
        items = []
        for ln in data.split("\n"):
            cols = ln.strip().split("\t")
            if len(cols) >= 2 and cols[0].isdigit() and cols[1].strip():
                items.append((cols[0], cols[1].strip().strip("`")))
        with concurrent.futures.ThreadPoolExecutor(max_workers=10) as ex:
            recs = list(ex.map(lambda it: (it[0], parse_skill(job, it[0], it[1])), items))
        for sid, rec in recs:
            if rec:
                rec["token"] = token
                rec["tokenVerified"] = verified
                skills.append(rec)
            else:
                fails.append("%s/%s" % (job, sid))

    skills.sort(key=lambda s: (s["job"], s["level"] or 0, s["id"]))
    os.makedirs(OUTDIR, exist_ok=True)
    payload = {
        "generatedFrom": "Script.pvf (115US)",
        "count": len(skills),
        "skills": skills,
    }
    with open(os.path.join(OUTDIR, "skills.json"), "w", encoding="utf-8") as f:
        json.dump(payload, f, ensure_ascii=False, indent=0)

    job_index = {j[0]: i for i, j in enumerate(JOBS)}
    rows = [[job_index[s["job"]], s["id"], s["name"],
             s["level"] if s["level"] is not None else -1,
             TYPE_CODE.get(s["type"], 4), s["file"]] for s in skills if s["job"] in job_index]
    js = {
        "meta": {
            "pvf": "115US天青整合/天青整合115us/115us/client/Script.pvf",
            "bytes": 847609330,
            "sha256": "60E9BD1D61F6BA5847E16C1F875E56C76EEF7B75D76E0F51F47241CC86396BFA",
            "skillCount": len(rows),
            "optionSampleCount": 2385,
            "generated": datetime.date.today().isoformat(),
        },
        "jobs": [{"folder": j[0], "token": j[2], "label": j[3], "tokenVerified": j[4]} for j in JOBS],
        "skills": rows,
    }
    with open(os.path.join(OUTDIR, "skills.js"), "w", encoding="utf-8", newline="\n") as f:
        f.write("/* 由 tools/fetch_skills.py 从 PVF 生成，勿手改 */\n")
        f.write("window.SKILL_DATA=")
        json.dump(js, f, ensure_ascii=False, separators=(",", ":"))
        f.write(";\n")

    print("skills:", len(skills), "fails:", len(fails))
    if fails:
        print("fails:", fails[:20])


if __name__ == "__main__":
    main()
