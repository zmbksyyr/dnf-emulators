#!/usr/bin/env python3
"""Merge shard results back into the feature ledger and assignments.

Run after shard owners have updated their shard CSVs. Only copies the
review/status columns; feature identity columns in the ledger are preserved.
"""
from __future__ import annotations

import csv
import datetime
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parent
LEDGER = ROOT / "feature-ledger-2026-12-15.csv"
SHARDS = ROOT / "shards"
ASSIGNMENTS = ROOT / "assignments.json"
EXTRA_COLUMNS = ["负责人", "领取状态", "检查结果", "备注"]
COPY_FIELDS = ["当前状态", "检查结果", "负责人", "领取状态", "备注", "已抓成功opcode", "证据"]


def load_csv(path):
    with path.open(encoding="utf-8-sig", newline="") as f:
        return list(csv.DictReader(f))


def write_csv(path, rows, fieldnames):
    with path.open("w", encoding="utf-8-sig", newline="") as f:
        w = csv.DictWriter(f, fieldnames=fieldnames)
        w.writeheader()
        w.writerows(rows)


def main():
    ledger = load_csv(LEDGER)
    fields = list(ledger[0].keys())
    for c in EXTRA_COLUMNS:
        if c not in fields:
            fields.append(c)
    by_key = {r["功能键"]: r for r in ledger}
    changed = 0
    shard_rows = {}
    for path in sorted(SHARDS.glob("shard-*.csv")):
        rows = load_csv(path)
        shard_rows[path.stem] = rows
        for sr in rows:
            key = sr.get("功能键", "")
            lr = by_key.get(key)
            if lr is None:
                continue
            before = tuple(lr.get(k, "") for k in COPY_FIELDS)
            for k in COPY_FIELDS:
                v = sr.get(k, "")
                if k == "负责人":
                    v = v or sr.get("owner", "")
                if not v:
                    continue
                # Do not downgrade an already-captured ledger row from a
                # static-only shard pass.
                if k == "当前状态" and sr.get("检查结果") in ("静态核对", "别名-待合并") and lr.get("当前状态", "") != "待抓":
                    continue
                lr[k] = v
            if tuple(lr.get(k, "") for k in COPY_FIELDS) != before:
                changed += 1

    write_csv(LEDGER, ledger, fields)

    if ASSIGNMENTS.exists():
        a = json.loads(ASSIGNMENTS.read_text(encoding="utf-8"))
        for meta in a.get("shards", []):
            rows = shard_rows.get(meta["shard"].replace("shard-", "shard-"), [])
            if not rows:
                continue
            owners = [r.get("owner", "") for r in rows if r.get("owner")]
            if owners:
                meta["owner"] = max(set(owners), key=owners.count)
            statuses = {r.get("领取状态", "") for r in rows if r.get("领取状态")}
            if statuses and statuses <= {"已完成"}:
                meta["claim_status"] = "已完成"
            elif statuses:
                meta["claim_status"] = "进行中"
        a["integrated_at"] = datetime.datetime.now(datetime.timezone.utc).isoformat()
        ASSIGNMENTS.write_text(json.dumps(a, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    print(f"ledger rows={len(ledger)} changed={changed}")


if __name__ == "__main__":
    main()
