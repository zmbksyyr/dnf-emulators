"""从本机隔离 GM 的只读目录提取怪物与原始概率。不会请求角色、账号和修改接口。"""

import argparse
import collections
import gzip
import http.client
import json
from pathlib import Path


def expect(condition, message):
    if not condition:
        raise ValueError(message)


def get(client, route):
    client.request("GET", "/api/" + route, headers={
        "Origin": f"http://127.0.0.1:{client.port}", "X-GM-Request": "1"
    })
    reply = client.getresponse()
    content = reply.read()
    expect(reply.status in (200, 400, 404, 409, 422), f"{route} HTTP {reply.status}")
    obj = json.loads(content)
    if reply.status == 200:
        return obj
    reason = obj.get("reason")
    expect(reason in ("gm_drop_dungeon_unavailable", "gm_drop_difficulty_invalid"),
           f"{route} 未识别错误 {reason}")
    return reason


def select(data, keys):
    return {k: data[k] for k in keys.split()}


def row(src):
    item = select(src, "monster name level kind maps equipmentOriginal worldOriginal")
    expect(all(type(i) is int for i in item["maps"]), "地图编号类型不正确")
    item["mob"] = [select(m, "item name weight") for m in src["mob"]]
    item["independent"] = [
        select(m, "item name type probability attempts pool refusal") for m in src["independent"]
    ]
    return item


def export(client):
    catalog = get(client, "dungeon-difficulty/catalog")
    levels = catalog["difficulties"]
    expect(len(levels) == 5, "非当前五档难度目录")
    output = {"difficulties": levels, "maps": {}}
    counts = collections.Counter()
    for dungeon in sorted({d["id"] for d in catalog["dungeons"]}):
        expect(type(dungeon) is int and 0 < dungeon <= 2147483647, "副本编号无效")
        for index, label in enumerate(levels):
            result = get(client, f"drop-preview?dungeonId={dungeon}&difficulty={index}")
            if isinstance(result, str):
                counts[result] += 1
                # 完全缺少普通地图时不可依靠换难度生成地图。
                if result == "gm_drop_dungeon_unavailable":
                    break
                continue
            expect(result["dungeonId"] == dungeon and result["difficulty"] == label, "难度与目录不匹配")
            for k in ("equipmentScale", "worldScale", "independentScale"):
                expect(output.setdefault(k, result[k]) == result[k] > 0, "概率单位不一致")
            entry = output["maps"].setdefault(str(dungeon), {"name": result["name"]})
            entry[str(index)] = [row(r) for r in result["rows"]]
            counts["预览"] += 1
            counts["怪物行"] += len(result["rows"])
    expect(counts["预览"] and counts["怪物行"], "没有可用掉落数据")
    print(f"共 {len(output['maps'])} 个副本，{counts['预览']} 个难度组合，{counts['怪物行']} 条怪物记录")
    return output


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", type=int, required=True, help="已核对的隔离 GM 回环 HTTP 端口")
    parser.add_argument("--output", type=Path, required=True, help="新文件 drop-preview.json.gz")
    args = parser.parse_args()
    expect(1 <= args.port <= 65535, "无效端口")
    expect(args.output.name == "drop-preview.json.gz" and not args.output.exists(), "输出文件必须为新建目录包")
    client = http.client.HTTPConnection("127.0.0.1", args.port, timeout=30)
    try:
        data = export(client)
    finally:
        client.close()
    payload = json.dumps(data, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8")
    encoded = gzip.compress(payload, compresslevel=9, mtime=0)
    with args.output.open("xb") as out:
        out.write(encoded)
    print(f"压缩后 {len(encoded)} 字节")


if __name__ == "__main__":
    main()
