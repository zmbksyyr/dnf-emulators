"""Read-only API 5 packages; the server makes the final decision on every action."""
import base64
import gzip
import io
import json
import os
from pathlib import Path
import sys
import tempfile

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT))
from host import Actor
from packages import load_package, _stat


def integer(value, limit, minimum=0):
    if type(value) is not int or not minimum <= value <= limit:
        raise ValueError("number out of range")
    return value


def descriptor(robot):
    fields, spawn = robot.profile, robot.spawn
    name = fields["name"]
    if not isinstance(name, str) or not name.isprintable() or not 1 <= len(name.encode("gbk")) <= 12:
        raise ValueError("invalid name")
    if "legacySnapshot" in fields:
        data = base64.b64decode(fields["legacySnapshot"], validate=True)
        with gzip.GzipFile(fileobj=io.BytesIO(data)) as stream:
            decoded = stream.read((1 << 20) + 1)
        if len(decoded) > 1 << 20:
            raise ValueError("oversized profile")
        fields = {**json.loads(decoded), **fields}
    return dict(key=robot.package_id + "/" + robot.robot_id, name=name,
                job=integer(fields["job"], 17), growth=integer(fields.get("growth", 0), 15),
                level=integer(fields.get("level", 1), 115, 1), awakening=integer(fields.get("awakening", 0), 3),
                town=integer(spawn.get("town", 38), 65535), area=integer(spawn.get("area", 0), 65535),
                x=integer(spawn.get("x", 1500), 65535), y=integer(spawn.get("y", 230), 65535))


class Visitor:
    def __init__(self, robot, data):
        self.robot = robot
        self.info = descriptor(robot)
        # Both identifiers have already passed the package ID grammar.
        for folder in (data, data / "script-mods", data / "script-mods" / ("p-" + robot.package_id)):
            folder.mkdir(exist_ok=True)
            _stat(folder)
        self.path = folder / ("r-" + robot.robot_id + ".json")
        self.start()

    def start(self):
        store = {}
        if self.path.exists():
            if _stat(self.path).st_size > 4096:
                raise ValueError("oversized store")
            store = json.loads(self.path.read_bytes())
            if not isinstance(store, dict):
                raise ValueError("invalid store")
        self.actor = Actor(self.robot, store)

    def save(self):
        encoded = json.dumps(self.actor.store, ensure_ascii=False, allow_nan=False, separators=(",", ":")).encode()
        with tempfile.NamedTemporaryFile(dir=self.path.parent, delete=False) as tmp:
            tmp.write(encoded)
        try:
            os.replace(tmp.name, self.path)
        finally:
            Path(tmp.name).unlink(missing_ok=True)

    def call(self, callback, context):
        event = context.pop("event", {})
        if callback == "Start":
            self.start()
        actor = self.actor
        if callback == "Tick":
            actions = actor.due(**context)
            result, extra = actor.fire("Update", **context)
            actions.extend(extra)
        elif callback == "OnPlayerChat":
            result, actions = actor.player_chat(event["text"], event["player"], mode=event.get("mode", 3), **context)
        else:
            result, actions = actor.fire(callback, event=event, **context)
        commands = []
        for action in actions:
            kind = action["kind"]
            if kind in ("chat", "party-chat"):
                text = action["text"]
                if text.isprintable() and len(text.encode("gbk")) <= 255:
                    commands.append(dict(kind=kind, text=text))
            elif kind in ("follow", "visit", "escort"):
                commands.append(dict(kind=kind, target=integer(action["target"], 2147483647, 1),
                                     distance=integer(action.get("distance", 60), 65535)))
            elif kind in ("return-home", "idle", "stop-visit"):
                commands.append(dict(kind=kind))
        if any(a["kind"] == "save" for a in actions):
            self.save()
        return dict(accepted=result if isinstance(result, bool) else None, commands=commands)


def register(plan, data):
    if _stat(plan).st_size > 1 << 20:
        raise ValueError("invalid plan")
    packages = json.loads(plan.read_text(encoding="utf-8-sig"))["packages"]
    visitors, rejected = {}, 0
    if not isinstance(packages, list) or len(packages) > 32:
        raise ValueError("invalid package count")
    for entry in packages:
        try:
            path = Path(entry["path"])
            if not path.is_absolute():
                raise ValueError("expected full path")
            robots = load_package(path, entry["components"])
        except Exception:
            rejected += 1
            continue
        for robot in robots:
            try:
                if len(visitors) >= 32:
                    raise ValueError("visitor limit")
                visitor = Visitor(robot, data)
                key = visitor.info["key"]
                if key in visitors:
                    raise ValueError("duplicate visitor")
                visitors[key] = visitor
            except Exception:
                rejected += 1
    return visitors, rejected


def serve(plan, data):
    visitors, count = register(plan, data)
    print(json.dumps(dict(robots=[v.info for v in visitors.values()], rejected=count)), flush=True)
    for line in sys.stdin:
        try:
            request = json.loads(line)
            response = visitors[request["key"]].call(request["callback"], request["context"])
        except Exception:
            response = dict(commands=None)
        print(json.dumps(response, allow_nan=False), flush=True)


if __name__ == "__main__":
    serve(Path(sys.argv[1]), ROOT.parent / "data")
