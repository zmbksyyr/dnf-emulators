"""离线生成 GM 时装中文补译表；原始目录不改写，翻译缓存支持续跑。"""

import argparse
import concurrent.futures
import hashlib
import json
import pathlib
import re
import threading
import time
import urllib.error
import urllib.parse
import urllib.request

HANGUL = re.compile(r"[\u1100-\u11ff\u3130-\u318f\uac00-\ud7af]")
HAN = re.compile(r"[\u3400-\u9fff]")
VARIANT = re.compile(r"\[([A-Za-z0-9]+)타입\]")
MARKER = re.compile(r"Z\s*X\s*(\d+)\s*Z\s*X", re.I)
ENDPOINT = "https://translate.googleapis.com/translate_a/single"


def valid_translation(original, translated):
    # 批量接口偶尔把相邻行的数量带入当前行，禁止接受凭空增加的数字。
    def numbers(text):
        text = re.sub(r"(?<=\d),(?=\d{3}(?:\D|$))", "", text)
        return set(re.findall(r"\d+", text))
    extra_numbers = numbers(translated) - numbers(original)
    return bool(translated and HAN.search(translated) and not HANGUL.search(translated) and not extra_numbers)


def translate_single(value, language):
    params = {"client": "gtx", "sl": language, "tl": "zh-CN", "dt": "t", "q": value}
    request = urllib.request.Request(ENDPOINT + "?" + urllib.parse.urlencode(params), headers={"User-Agent": "Mozilla/5.0"})
    with urllib.request.urlopen(request, timeout=35) as response:
        data = json.load(response)
    return "".join(row[0] for row in data[0] if row[0]).strip()


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8"))


def write_json(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_suffix(path.suffix + ".tmp")
    temporary.write_text(json.dumps(value, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    temporary.replace(path)


def split_name(name, terms, pattern):
    """固定词在本地还原，不交给通用翻译重写；款式字母保持原样。"""
    name = VARIANT.sub(lambda match: "[" + match[1] + "款]", name)
    # 款式标记独立保护；同一衣服的不同款式共享译名，禁止远端改写括号或字母。
    pieces = re.split(r"(\[[A-Za-z0-9]+款\])", name)
    if len(pieces) > 1:
        result = []
        for piece in pieces:
            if re.fullmatch(r"\[[A-Za-z0-9]+款\]", piece):
                result.append((False, piece))
            elif piece:
                result.extend(split_name(piece, terms, pattern))
        return result
    result = []
    cursor = 0
    for match in pattern.finditer(name):
        if text := name[cursor:match.start()].strip():
            result.append((bool(HANGUL.search(text)), text))
        term = match[1]
        result.append((False, terms[term] + ("的" if match[2] else "")))
        cursor = match.end()
    if text := name[cursor:].strip():
        result.append((bool(HANGUL.search(text)), text))
    return result


def translate_batch(batch, halt, language="ko"):
    if halt.is_set():
        raise RuntimeError("批量翻译已停止，缓存可继续使用")
    query = "\n".join(f"ZX{i}ZX {value}" for i, value in enumerate(batch))
    params = {"client": "gtx", "sl": language, "tl": "zh-CN", "dt": "t", "q": query}
    url = ENDPOINT + "?" + urllib.parse.urlencode(params)
    for attempt in range(3):
        try:
            request = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
            with urllib.request.urlopen(request, timeout=35) as response:
                data = json.load(response)
            translated = "".join(row[0] for row in data[0] if row[0])
            matches = list(MARKER.finditer(translated))
            if [int(match[1]) for match in matches] != list(range(len(batch))):
                raise ValueError("返回条目编号不完整，未接受错位译文")
            results = {}
            for index, match in enumerate(matches):
                end = matches[index + 1].start() if index + 1 < len(matches) else len(translated)
                value = translated[match.end():end].strip(" \n\r\t:：")
                if not valid_translation(batch[index], value):
                    value = translate_single(batch[index], language)
                if valid_translation(batch[index], value):
                    results[batch[index]] = value
            return results
        except urllib.error.HTTPError as error:
            if error.code in (403, 429):
                halt.set()
                raise RuntimeError(f"翻译服务返回 {error.code}，停止请求并保留缓存") from error
            if attempt == 2:
                raise
        except (ValueError, OSError):
            if attempt == 2:
                raise
        time.sleep(1 + attempt * 2)


def main():
    root = pathlib.Path(__file__).resolve().parent.parent
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--catalog", type=pathlib.Path, default=root / "configs/avatar.catalog.json")
    parser.add_argument("--glossary", type=pathlib.Path, default=root / "configs/avatar.glossary.zh.json")
    parser.add_argument("--cache", type=pathlib.Path, default=root / "runtime/avatar-source/translation-cache.jsonl")
    parser.add_argument("--output", type=pathlib.Path, default=root / "runtime/avatar-source/avatar.names.zh.json")
    parser.add_argument("--translate", action="store_true", help="将未缓存的名称片段发送给翻译服务")
    parser.add_argument("--workers", type=int, default=3)
    parser.add_argument("--batch-size", type=int, default=12, help="每批片段数量；小批次减少条目串行和数量污染")
    args = parser.parse_args()
    catalog = read_json(args.catalog)
    glossary_bytes = args.glossary.read_bytes()
    glossary = json.loads(glossary_bytes)
    terms = glossary["terms"]
    pattern = re.compile(r"(?<![가-힣])(" + "|".join(re.escape(key) for key in sorted(terms, key=lambda key: (-len(key), key))) + r")(의)?(?![가-힣])")
    names = sorted({entry["name"] for entry in catalog["items"].values() if HANGUL.search(entry["name"])})
    parts = {name: split_name(name, terms, pattern) for name in names}
    fragments = sorted({text for segments in parts.values() for needed, text in segments if needed})
    cache = {}
    if args.cache.exists():
        for line in args.cache.read_text(encoding="utf-8").splitlines():
            try:
                row = json.loads(line)
                if valid_translation(row["ko"], row["zh"]):
                    cache[row["ko"]] = row["zh"]
            except (ValueError, KeyError):
                continue
    cache.update(glossary.get("fragment_overrides", {}))
    missing = [text for text in fragments if text not in cache]
    print(f"韩文名称 {len(names)} 种；规范词 {len(terms)} 条；去重待译片段 {len(missing)} / {len(fragments)}", flush=True)
    batches, batch, size = [], [], 0
    for text in missing:
        length = len(urllib.parse.quote(text)) + 32
        if batch and (size + length > 9000 or len(batch) >= max(1, min(80, args.batch_size))):
            batches.append(batch)
            batch, size = [], 0
        batch.append(text)
        size += length
    if batch:
        batches.append(batch)
    failures = []
    if missing and args.translate:
        args.cache.parent.mkdir(parents=True, exist_ok=True)
        halt = threading.Event()
        with args.cache.open("a", encoding="utf-8") as output, concurrent.futures.ThreadPoolExecutor(max_workers=max(1, min(3, args.workers))) as pool:
            pending = {pool.submit(translate_batch, batch, halt): batch for batch in batches}
            for number, future in enumerate(concurrent.futures.as_completed(pending), 1):
                try:
                    values = future.result()
                    for ko, zh in values.items():
                        output.write(json.dumps({"ko": ko, "zh": zh, "source": "Google 翻译（韩语→简体中文）"}, ensure_ascii=False) + "\n")
                    output.flush()
                    cache.update(values)
                except Exception as error:
                    failures.append({"fragments": pending[future], "error": str(error)})
                    print(f"批次未通过：{error}", flush=True)
                if number % 20 == 0 or number == len(pending):
                    print(f"批次 {number}/{len(pending)}，缓存 {len(cache)} 个片段，失败批次 {len(failures)}", flush=True)
    remaining = [text for text in fragments if text not in cache]
    write_json(args.output.with_suffix(".audit.json"), {"名称总数": len(names), "术语数": len(terms), "片段总数": len(fragments), "未完成片段": remaining, "失败批次": failures, "sources": glossary["sources"]})
    if remaining:
        raise SystemExit(f"尚有 {len(remaining)} 个片段未完成，未发布不完整词库；缓存保留")
    translated_names = {}
    for original, segments in parts.items():
        translated = "".join(cache[text] if needed else text for needed, text in segments)
        translated = re.sub(r"\s+", " ", translated).strip()
        for old, new in glossary.get("normalizations", {}).items():
            translated = translated.replace(old, new)
        body = re.sub(r"\[[A-Za-z0-9]+款\]", "", translated)
        if HANGUL.search(translated) or not HAN.search(body):
            raise ValueError(f"译名没有通过中文检查：{original} → {translated}")
        variants = VARIANT.findall(original)
        if any(f"[{variant}款]" not in translated for variant in variants):
            raise ValueError(f"款式标识丢失：{original}")
        translated_names[original] = {"name": translated, "source": "DNF术语规范补译"}
    for entry in catalog["items"].values():
        original = entry["name"]
        if original in translated_names:
            continue
        normalized = original
        for old, new in glossary.get("normalizations", {}).items():
            normalized = normalized.replace(old, new)
        if normalized != original:
            translated_names[original] = {"name": normalized, "source": "DNF术语统一"}
    result = {"version": 1, "catalog_source_checksum": catalog["source"]["checksum"], "glossary_sha256": hashlib.sha256(glossary_bytes).hexdigest(), "sources": glossary["sources"], "items": translated_names}
    write_json(args.output, result)
    covered = sum(entry["name"] in translated_names for entry in catalog["items"].values())
    print(f"中文表已生成：{len(translated_names)} 种名称，覆盖 {covered} 件时装：{args.output}", flush=True)


if __name__ == "__main__":
    main()
