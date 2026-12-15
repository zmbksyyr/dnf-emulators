#!/usr/bin/env python3
"""Split the feature ledger into balanced, disjoint shards for parallel agents.

The ledger is the source of truth. Shards are generated task views; agents edit
their own shard file and submit results back to the integrator. This script is
deterministic: same ledger + same shard count => same feature-to-shard mapping.
"""
from __future__ import annotations

import argparse
import collections
import csv
import datetime
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parent
LEDGER = ROOT / "feature-ledger-2026-12-15.csv"
SHARDS = ROOT / "shards"
TASKS = ROOT / "tasks"
ASSIGNMENTS = ROOT / "assignments.json"
INBOX = ROOT / "new-features-inbox.csv"

CATEGORY_WEIGHT = {
    "Module": 8, "Handler": 7, "Service": 7, "Store": 6,
    "Other": 3, "Catalog": 2, "Packet": 2, "Resource": 1, "Test": 0,
}
CATEGORY_ORDER = {k: i for i, k in enumerate(CATEGORY_WEIGHT)}

SHARD_COLUMNS = [
    "shard", "owner", "领取状态", "功能键", "代表文件/类", "类别",
    "S9A1", "上游", "_bteam", "移植包", "refServer100", "精灵之诗", "115CN",
    "生产运行时命中", "跨版本新增候选", "生产独有", "已抓成功opcode",
    "当前状态", "证据", "其他同名文件", "检查结果", "备注",
]


def load_ledger():
    with LEDGER.open(encoding="utf-8-sig", newline="") as f:
        return list(csv.DictReader(f))


def weight(row):
    w = CATEGORY_WEIGHT.get(row.get("类别", ""), 1)
    if row.get("生产运行时命中") == "是":
        w += 3
    if row.get("跨版本新增候选") == "是":
        w += 2
    if row.get("S9A1") == "是":
        w += 1
    return w


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--shards", type=int, default=8, help="number of shards")
    ap.add_argument("--prefix", default="agent", help="owner prefix")
    args = ap.parse_args()
    n = max(1, args.shards)

    rows = load_ledger()
    pending = [r for r in rows if r.get("当前状态") == "待抓"]
    completed = [r for r in rows if r.get("当前状态") != "待抓"]

    # High-priority/expensive features first, then greedy load balancing.
    ranked = sorted(
        pending,
        key=lambda r: (
            -weight(r),
            CATEGORY_ORDER.get(r.get("类别", ""), 99),
            r.get("功能键", ""),
        ),
    )
    buckets = [{"rows": [], "weight": 0} for _ in range(n)]
    for row in ranked:
        target = min(range(n), key=lambda i: (buckets[i]["weight"], len(buckets[i]["rows"]), i))
        buckets[target]["rows"].append(row)
        buckets[target]["weight"] += weight(row)

    SHARDS.mkdir(parents=True, exist_ok=True)
    TASKS.mkdir(parents=True, exist_ok=True)

    shard_meta = []
    for i, bucket in enumerate(buckets, 1):
        shard = f"shard-{i:02d}"
        owner = f"{args.prefix}-{i:02d}"
        rows_out = []
        for row in sorted(bucket["rows"], key=lambda r: (
            CATEGORY_ORDER.get(r.get("类别", ""), 99), r.get("功能键", ""))):
            out = {"shard": shard, "owner": owner, "领取状态": "待领取"}
            out.update({k: row.get(k, "") for k in SHARD_COLUMNS if k in row})
            out["检查结果"] = ""
            out["备注"] = ""
            rows_out.append(out)
        path = SHARDS / f"{shard}.csv"
        with path.open("w", encoding="utf-8-sig", newline="") as f:
            w = csv.DictWriter(f, fieldnames=SHARD_COLUMNS)
            w.writeheader()
            w.writerows(rows_out)

        cats = collections.Counter(r.get("类别", "") for r in bucket["rows"])
        top = [r.get("功能键", "") for r in sorted(bucket["rows"], key=lambda r: -weight(r))[:10]]
        meta = {
            "shard": shard,
            "owner": owner,
            "claim_status": "待领取",
            "file": f"shards/{shard}.csv",
            "task_file": f"tasks/{shard}.md",
            "count": len(bucket["rows"]),
            "weight": bucket["weight"],
            "categories": dict(cats),
            "top_priority": top,
        }
        shard_meta.append(meta)

        task_md = [
            f"# 检测任务 {shard}",
            "",
            f"- 负责人：`{owner}`（领取后改为实际小组/agent 名）",
            f"- 任务文件：`shards/{shard}.csv`",
            f"- 行数：{len(bucket['rows'])}；权重：{bucket['weight']}",
            f"- 分类：{', '.join(f'{k}={v}' for k, v in cats.most_common())}",
            "",
            "## 优先检查",
            "",
        ]
        for key in top:
            task_md.append(f"- `{key}`")
        task_md += [
            "",
            "## 认领与提交",
            "",
            "1. 在 `assignments.json` 把本 shard 的 `owner` 改为实际名称、`claim_status` 改为 `已领取`，提交一次小 commit。",
            "2. 只修改本 shard 的 CSV；不要改 `feature-ledger-2026-12-15.csv` 或其他 shard。",
            "3. 每次检查后填写 `检查结果`（通过/缺/新增/不适用）、`当前状态`、`已抓成功opcode`、`证据`、`备注`。",
            "4. 发现总账没有的功能，写入 `new-features-inbox.csv`，不要直接插入总账。",
            "5. 完成后 push 自己的分支并开 PR 到 `scan/coordination-2026-12-15`，由集成者合并回总账。",
        ]
        (TASKS / f"{shard}.md").write_text("\n".join(task_md) + "\n", encoding="utf-8")

    if not INBOX.exists():
        with INBOX.open("w", encoding="utf-8-sig", newline="") as f:
            w = csv.writer(f)
            w.writerow(["发现人", "日期", "功能键", "来源/依据", "代表文件/类", "可能opcode", "生产验证", "建议归并到", "备注"])

    assignments = {
        "schema": 1,
        "generated_at": datetime.datetime.now(datetime.timezone.utc).isoformat(),
        "branch": "scan/coordination-2026-12-15",
        "ledger": "feature-ledger-2026-12-15.csv",
        "shard_count": n,
        "pending_count": len(pending),
        "completed_count": len(completed),
        "rule": "按类别/生产命中/跨版本候选加权，按权重排序后贪心均衡分配；同一功能只属于一个 shard",
        "shards": shard_meta,
    }
    ASSIGNMENTS.write_text(json.dumps(assignments, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"wrote {n} shards, pending={len(pending)}, completed={len(completed)}")
    for s in shard_meta:
        print(s["shard"], s["owner"], s["count"], s["weight"], s["categories"])


if __name__ == "__main__":
    main()
