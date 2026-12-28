"""按客户端宠物定义生成 GM 编号补译；不修改 PVF，保留原名、路径与翻译来源。"""

import argparse
import concurrent.futures
import json
import pathlib
import re
import threading

from translate_avatar_names import HANGUL, HAN, read_json, translate_batch, write_json


def segments(name, terms):
    # 非韩文部分逐字保留，等级、数量、括号和 SD 等型号不交给翻译接口。
    pattern = re.compile(r"(?<![가-힣])(" + "|".join(re.escape(key) for key in sorted(terms, key=lambda key: (-len(key), key))) + r")(의)?(?![가-힣])")
    result = []
    def append_unmatched(part):
        for text in re.split(r"([가-힣]+(?:[ ]+[가-힣]+)*)", part):
            if text:
                result.append((bool(HANGUL.search(text)), text))
    cursor = 0
    for match in pattern.finditer(name):
        append_unmatched(name[cursor:match.start()])
        result.append((False, terms[match[1]] + ("的" if match[2] else "")))
        cursor = match.end()
    append_unmatched(name[cursor:])
    return result


def main():
    root = pathlib.Path(__file__).resolve().parent.parent
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--resources", type=pathlib.Path, required=True)
    parser.add_argument("--glossary", type=pathlib.Path, default=root / "configs/pet.glossary.zh.json")
    parser.add_argument("--output", type=pathlib.Path, default=root / "configs/item.names.zh.json")
    parser.add_argument("--cache", type=pathlib.Path, default=root.parent / "runtime/pet-translations.json")
    parser.add_argument("--translate", action="store_true", help="联网补译未收录的韩文片段；运行 GM 本身不联网翻译")
    args = parser.parse_args()
    catalog = read_json(args.resources / "item.names.source.json")
    slots = read_json(args.resources / "equipment.slots.json")["slots"]
    published = read_json(args.output)
    glossary = read_json(args.glossary)
    terms = read_json(root / "configs/item.glossary.zh.json")["terms"]
    # 旧词表使用汉字“眞”，宠物定义使用韩文“진”。沿用职业译名而非机器直译。
    for original, translated in list(terms.items()):
        if original.startswith("眞 "):
            terms["진 " + original[2:]] = translated
    terms.update(glossary["terms"])
    pets = {key: row for key, row in catalog["items"].items() if slots.get(key, {}).get("cell") == "[creature]"}
    pending = {key: row for key, row in pets.items() if HANGUL.search(row["name"])}
    parts = {key: segments(row["name"], terms) for key, row in pending.items()}
    fragments = sorted({text for rows in parts.values() for needed, text in rows if needed})
    cache = read_json(args.cache) if args.cache.exists() else {}
    cache.update(glossary.get("fragments", {}))
    missing = [text for text in fragments if text not in cache]
    print(f"宠物共 {len(pets)} 件，韩文 {len(pending)} 件，待译片段 {len(missing)} 个", flush=True)
    if args.translate and missing:
        halt = threading.Event()
        batches = [missing[i:i + 12] for i in range(0, len(missing), 12)]
        with concurrent.futures.ThreadPoolExecutor(max_workers=3) as pool:
            futures = [pool.submit(translate_batch, batch, halt) for batch in batches]
            for number, future in enumerate(concurrent.futures.as_completed(futures), 1):
                try:
                    cache.update(future.result())
                    write_json(args.cache, cache)
                except Exception as error:
                    print(f"片段补译失败：{error}", flush=True)
                print(f"完成批次 {number}/{len(batches)}", flush=True)
    missing = [text for text in fragments if text not in cache]
    if missing:
        raise SystemExit("未发布不完整词典，尚缺片段：" + json.dumps(missing, ensure_ascii=False))
    overrides = dict(published.get("item_overrides", {}))
    for key, row in pending.items():
        name = "".join(cache[text] if needed else text for needed, text in parts[key]).strip()
        name = re.sub(r"(?<=[\u3400-\u9fff]) +(?=[\u3400-\u9fff])", "", name)
        name = name.replace("的之卵", "之卵")
        if HANGUL.search(name) or any(char in name for char in "\r\n\t") or not name or (not HAN.search(name) and name not in terms.values()):
            raise ValueError(f"中文名称未通过校验：{key} {name}")
        if re.findall(r"\d+", name) != re.findall(r"\d+", row["name"]):
            raise ValueError(f"数量或等级被改写：{key} {name}")
        for marker in re.findall(r"\[[^가-힣]*\]", row["name"]):
            if marker not in name:
                raise ValueError(f"型号标记丢失：{key} {marker}")
        original = row.get("original") or row["name"]
        if not original or not row.get("path"):
            raise ValueError(f"缺少物品身份信息：{key}")
        source = "项目术语补译／音译（非国服官方定名）"
        if any(needed and text not in glossary.get("fragments", {}) for needed, text in parts[key]):
            source = "项目术语＋机器补译（非国服官方定名）"
        overrides[key] = {"name": name, "original": original, "path": row["path"], "source": source}
    published["item_overrides"] = overrides
    published["pet_translation_sources"] = glossary["sources"]
    # 只追加编号覆盖，不重新生成现有物品/时装补译表。
    temporary = args.output.with_suffix(args.output.suffix + ".tmp")
    temporary.write_text(json.dumps(published, ensure_ascii=False, indent=0) + "\n", encoding="utf-8")
    temporary.replace(args.output)
    print(f"已更新 {len(pending)} 件宠物的编号映射，保留 {len(published['items'])} 条原有补译", flush=True)


if __name__ == "__main__":
    main()
