"""Compile the author's animation program using the exact merged PVF index maps.

This does not copy the 110 native addresses or supply gameplay parameters.
Duplicate fields (notably pstat) retain their original order.
"""
import argparse
import hashlib
import json
import re
from decimal import Decimal
from pathlib import Path

RETIRED_TP = frozenset(range(321, 327))
VARIANTS = ("", "aggr.", "vp.", "vpaggr.", "vp2.", "vp2aggr.")


def parse(text):
    sections = []
    seen = set()
    current = None
    for number, line in enumerate(text.splitlines(), 1):
        line = line.strip()
        if not line or line.startswith(";"):
            continue
        if line.startswith("["):
            match = re.fullmatch(r"\[(general|skill (\d+))\]", line)
            if not match or line in seen:
                raise ValueError(f"line {number}: invalid/duplicate section")
            seen.add(line)
            current = {"id": int(match[2]) if match[2] else None, "fields": []}
            sections.append(current)
        elif "=" in line and current is not None:
            key, value = line.split("=", 1)
            if not key.strip():
                raise ValueError(f"line {number}: empty field")
            current["fields"].append([key.strip(), value.strip()])
        else:
            raise ValueError(f"line {number}: malformed field")
    return sections


def map_index(mapping, tag, value):
    number = int(value)
    if number == -1:
        return "-1"
    if number < 0 or str(number) not in mapping[tag]:
        raise ValueError(f"unmapped {tag} index {number}")
    return str(mapping[tag][str(number)])


def remap_actions(value, mapping):
    actions = []
    for action in value.split("|"):
        parts = action.split(":")
        if parts[0] == "attack" and len(parts) == 3:
            parts[1] = map_index(mapping, "[etc attack info]", parts[1])
            if not Decimal(parts[2]).is_finite():
                raise ValueError("invalid attack weight")
        elif parts[0] == "move" and len(parts) == 3:
            int(parts[1]); int(parts[2])
        elif parts[0] == "effect" and len(parts) >= 2 and parts[1]:
            effect = action[len("effect:"):]
            path, separator, offset = effect.partition("@")
            if separator and not re.fullmatch(r"-?\d+(?::-?\d+)?", offset):
                raise ValueError("invalid effect offset")
            if path.startswith(("/", "\\")) or ".." in path.replace("\\", "/").split("/"):
                raise ValueError("invalid effect path")
        else:
            raise ValueError(f"unknown/malformed animation action: {action}")
        actions.append(":".join(parts))
    return "|".join(actions)


def compile_program(text, mapping):
    skills = []
    sections = parse(text)
    general = next((s["fields"] for s in sections if s["id"] is None), [])
    base = []
    for key, value in general:
        if key.startswith("base."):
            tag = "[etc attack info]" if re.fullmatch(r"base\.(atk\d+|dashatk|jumpatk)", key) else "[etc motion]"
            if re.fullmatch(r"base\.cancel\d+", key):
                if int(value) < 0:
                    raise ValueError("invalid base cancel frame")
            else:
                value = map_index(mapping, tag, value)
            base.append([key, value])
    if len({k for k, _ in base}) != len(base):
        raise ValueError("duplicate base motion field")
    for section in sections:
        skill_id = section["id"]
        if skill_id is None or skill_id in RETIRED_TP:
            continue
        fields = []
        # Native base-action consumers skip unlearned skills. Tension (285)
        # unlocks at level 25; the mandatory level-one OneTwo (286) must expose
        # the same class base actions before Tension is learned.
        if skill_id in (285, 286):
            fields.extend(base)
        for key, value in section["fields"]:
            if key == "tp":
                continue
            bare = key
            for prefix in VARIANTS[1:]:
                if key.startswith(prefix):
                    bare = key[len(prefix):]
                    break
            if re.fullmatch(r"phase\d+", bare):
                parts = value.split(",")
                if len(parts) != 4:
                    raise ValueError(f"skill {skill_id}: malformed phase")
                parts[0] = map_index(mapping, "[etc motion]", parts[0])
                parts[1] = map_index(mapping, "[etc attack info]", parts[1])
                if not Decimal(parts[2]).is_finite():
                    raise ValueError("invalid phase weight")
                int(parts[3])
                value = ",".join(parts)
            elif bare.startswith("on."):
                value = remap_actions(value, mapping)
            elif bare in ("myway_motion", "weaving.forward", "weaving.back", "weaving.duck", "weaving.sway"):
                value = map_index(mapping, "[etc motion]", value)
            elif bare == "mh":
                groups = value.split("|")
                for i, group in enumerate(groups):
                    parts = group.split(",")
                    if len(parts) != 3 or int(parts[1]) < 1:
                        raise ValueError(f"skill {skill_id}: malformed multi-hit rule")
                    int(parts[2])
                    parts[0] = map_index(mapping, "[etc attack info]", parts[0])
                    groups[i] = ",".join(parts)
                value = "|".join(groups)
            elif bare == "scale_col":
                # Legacy level-info damage column; modern CN damage groups
                # replace this lookup. Keep provenance without consuming it.
                int(value)
                key = "author." + key
            fields.append([key, value])
        def one(key, default=None):
            values = [v for k, v in fields if k == key]
            if len(values) > 1:
                raise ValueError(f"skill {skill_id}: duplicate singleton {key}")
            if not values and default is None:
                raise ValueError(f"skill {skill_id}: missing {key}")
            return values[0] if values else default
        if skill_id == 296:
            source_stats = [v for k, v in fields if k == "pstat"]
            if source_stats != ["0,2,0.1,1", "50,0,-0.1,0", "44,1,0.01,0"]:
                raise ValueError("Holy Fist passive metadata changed; review US stat mapping")
            # US enum 50/44 means magic defense/status resistance. US GOOD
            # HIT (51) uses a negative miss contribution; STUCK (45) has
            # tenths of a displayed percent. Numbers remain native columns.
            fields.extend([["native.pstat", "51,0,-0.1,0"],
                           ["native.pstat", "45,1,0.1,0"]])
        phases = int(one("phases"))
        passive = one("passive", "0") == "1"
        if not passive and (phases < 1 or phases > 7):
            raise ValueError(f"skill {skill_id}: invalid phase count")
        for n in range(phases):
            one(f"phase{n}")
        skills.append({"id": skill_id, "state": int(one("state")), "passive": passive,
                       "fields": fields})
    ids = [x["id"] for x in skills]
    if len(set(ids)) != len(ids):
        raise ValueError("duplicate skill id")
    return sorted(skills, key=lambda x: x["id"])


def write_header(skills, target):
    quote = lambda value: json.dumps(value, ensure_ascii=True)
    lines = ["// Generated by build-behavior.py; do not edit.", "#pragma once",
             '#include "behavior.h"', "namespace fi115::generated {"]
    for skill in skills:
        lines.append(f'inline constexpr Field fields_{skill["id"]}[] = {{')
        lines += [f"    {{{quote(k)}, {quote(v)}}}," for k, v in skill["fields"]]
        lines.append("};")
    lines.append("inline constexpr Program programs[] = {")
    for s in skills:
        lines.append(f'    {{{s["id"]}, {s["state"]}, {str(s["passive"]).lower()}, fields_{s["id"]}, {len(s["fields"])}}},')
    lines += ["};", "}"]
    target.write_text("\n".join(lines) + "\n", encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--author", type=Path, required=True)
    parser.add_argument("--remap", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    if args.output.exists():
        raise ValueError("output must be a new directory")
    skills = compile_program(args.author.read_text("utf-8-sig"), json.loads(args.remap.read_text("utf-8")))
    if len(skills) != 36 or sum(s["passive"] for s in skills) != 10:
        raise ValueError("expected 26 active and 10 passive skills after retiring TP")
    args.output.mkdir(parents=True)
    write_header(skills, args.output / "behavior.generated.h")
    data = {"author_sha256": hashlib.sha256(args.author.read_bytes()).hexdigest(),
            "remap_sha256": hashlib.sha256(args.remap.read_bytes()).hexdigest(),
            "skills": skills, "retired_tp": sorted(RETIRED_TP),
            "native_addresses_imported": False,
            "gameplay_values_source": "native PVF getters; author pvalues are reference only"}
    (args.output / "behavior.json").write_text(json.dumps(data, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"compiled {len(skills)} skills; active=26 passive=10; TP retired=6")


if __name__ == "__main__":
    main()
