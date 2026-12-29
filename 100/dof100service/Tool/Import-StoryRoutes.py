"""Build the CN100 route projection from a local DNF100CN-Perfect FreshRoot directory."""
import argparse
import gzip
import json
import re
from pathlib import Path


def load(root, name):
    file = root / name
    data = file.read_bytes()
    return json.loads(gzip.decompress(data) if name.endswith(".gz") else data)


def project(root):
    # FreshRoot/Packets.ExtendedRooms.cs loads the extended rows last.
    rooms = {r["Id"]: r for name in ("epic-quest-rooms.json.gz", "extended-quest-rooms.json")
             for r in load(root, name)}
    layouts = load(root, "epic-quest-layouts.json.gz") + load(root, "siroco-quest-layouts.json")
    targets = {(int(q), int(d), int(m)): int(code) for q, d, m, code in re.findall(
        r"\[(\d+)\]\s*=\s*new\((\d+),(\d+),\d+,(\d+)\)", (root / "StoryBoss.cs").read_text(encoding="utf-8-sig"))}
    routes, casts, companions = [], {}, {}
    stage_maps = {cell["Id"] for layout in layouts for cell in layout["Rooms"] if cell["Layer"]}
    for layout in layouts:
        layers = {}
        for cell in layout["Rooms"]:
            if cell["Layer"]:
                layers.setdefault((cell["X"], cell["Y"]), []).append(cell["Id"])
        maps = []
        for cell in layout["Rooms"]:
            if cell["Layer"]:
                continue
            layer_ids = layers.get((cell["X"], cell["Y"]), [])
            maps.append([cell["Id"], *layer_ids])
            for key in maps[-1]:
                if key not in rooms or key in casts:
                    continue
                room = rooms[key]
                enemies = set(room["Enemies"])
                # Bound by native placement, never transplant an actor ID from a different run.
                actors = [[m[1], m[3], int(m[0] in enemies)] for m in room["Monsters"] if m[3] < 5]
                if key in stage_maps or any(not enemy or grade == 3 for _, grade, enemy in actors):
                    casts[key] = actors
                if key in stage_maps and any(m[3] == 5 for m in room["Monsters"]):
                    companions[key] = [m[1] for m in room["Monsters"] if m[3] == 5]
        routes.append(dict(Quest=layout["Quest"], Dungeon=layout["Dungeon"], Maze=layout.get("Maze"),
                           First=layout["First"], Boss=layout["Boss"], Target=layout["Target"], Maps=maps,
                           BattleBoss=targets.get((layout["Quest"], layout["Dungeon"], layout["Target"]), 0)))
    return routes, casts, companions


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("freshroot", type=Path)
    args = parser.parse_args()
    routes, casts, companions = project(args.freshroot)
    target = Path(__file__).resolve().parents[1] / "Server/src/Serve100.Infrastructure/Resources/StoryRoutes.json"
    compact = lambda obj: json.dumps(obj, separators=(",", ":"))
    lines = ['{"Routes":[', ",\n".join(map(compact, routes)), '],"Casts":{',
             ",\n".join(f'"{key}":{compact(casts[key])}' for key in sorted(casts)), '},"Companions":{',
             ",\n".join(f'"{key}":{compact(companions[key])}' for key in sorted(companions)), "}}"]
    target.write_bytes(("\n".join(lines) + "\n").encode("utf-8"))
    print(f"{len(routes)} routes, {len(casts)} casts")


if __name__ == "__main__":
    main()
