"""Offline API 5 behavior host. Emits requested actions, never writes game state."""
import json
from collections import deque
from pathlib import Path

from lupa.lua54 import LuaRuntime, lua_type

from packages import Robot


_ADAPTER = Path(__file__).with_name("behavior.lua").read_bytes()


def _runtime(mib):
    return LuaRuntime(register_eval=False, register_builtins=False, max_memory=mib << 20)


def _size(data):
    return len(json.dumps(data, ensure_ascii=False, allow_nan=False, separators=(",", ":")).encode())


def _plain(value, depth=0, budget=None):
    """Bound the expansion of cyclic/shared Lua tables before converting to JSON."""
    if budget is None:
        budget = [65536]
    budget[0] -= 1
    if depth > 8 or budget[0] < 0:
        raise ValueError("result too large or cyclic")
    if lua_type(value) != "table":
        if type(value) not in (type(None), str, int, float, bool):
            raise ValueError("non-data Lua value")
        if isinstance(value, str):
            budget[0] -= len(value.encode())
        return value
    result = {}
    for key, item in value.items():
        if type(key) not in (str, int) or len(result) >= 256:
            raise ValueError("invalid table key or size")
        if type(key) is str:
            budget[0] -= len(key.encode())
        result[key] = _plain(item, depth + 1, budget)
    if result and set(result) == set(range(1, len(result) + 1)):
        return [result[i] for i in range(1, len(result) + 1)]
    if any(type(k) is not str for k in result):
        raise ValueError("sparse table")
    return result


class Tactics:
    """One simulated seat for one run. Frame times are ms, actor event times are seconds."""

    def __init__(self, robot, slot):
        if not robot.tactics or slot not in (1, 2, 3):
            raise ValueError("missing tactics source or invalid seat")
        self.robot, self.slot = robot, slot
        self.vm = _runtime(16)
        self.think, self.interval = self.vm.execute(_ADAPTER, robot.tactics, True, name="@api5", mode="t")
        self.messages = deque(maxlen=8)
        self.last, self.next_at = None, 0
        self.notes = []

    def tick(self, time_ms, *, me, enemies, leader, ready, active=None, **extra):
        if time_ms < self.next_at:
            return None
        messages = [text for at, text in self.messages if 0 <= time_ms - at < 10000]
        self.messages.clear()
        frame = dict(time=time_ms, dt=0 if self.last is None else time_ms - self.last,
                     slot=self.slot, name=self.robot.profile.get("name"), config=self.robot.config,
                     me=me, enemies=enemies, leader=leader, messages=messages or None, **extra)
        decision, notes = self.think(self.vm.table_from(frame, recursive=True),
                                     self.vm.table_from(ready), self.vm.table_from(active or {}))
        self.notes = [_plain(notes[i]) for i in range(1, len(notes) + 1)]
        decision = _plain(decision)
        if decision is not None and not isinstance(decision, dict):
            raise ValueError("invalid tactics decision")
        hold = (decision or {}).get("hold", 0)
        self.last, self.next_at = time_ms, time_ms + max(self.interval, min(hold, 5000))
        return decision


class Actor:
    """One VM per (package, robot), including when several definitions share a source."""

    def __init__(self, robot: Robot, store=None):
        self.robot = robot
        self.identity = (robot.package_id, robot.robot_id)
        self.store = {} if store is None else store
        self.timers = {}
        self.combat = None
        self.vm = _runtime(4)
        self.dispatch = self.vm.execute(_ADAPTER, robot.source, name="@api5", mode="t")

    def begin_combat(self, slot, time):
        # A real client must report a ready seat. Here the test supplies that fact.
        self.combat = Tactics(self.robot, slot)
        self.started_at = time
        return self.combat

    def _commit(self, commands, time):
        # Commit only local storage and timers, after validating the entire batch.
        store, timers = self.store.copy(), self.timers.copy()
        for action in commands:
            kind = action["kind"]
            if kind == "save":
                key = action.get("key")
                if not isinstance(key, str) or not key:
                    raise ValueError("missing storage key")
                if "value" in action:
                    store[key] = action["value"]
                else:
                    store.pop(key, None)
            elif kind in ("timer", "cancel-timer"):
                name = action.get("name")
                if not isinstance(name, str) or not name:
                    raise ValueError("missing timer name")
                if kind == "cancel-timer":
                    timers.pop(name, None)
                else:
                    seconds = action.get("seconds")
                    if type(seconds) is not int or not 1 <= seconds <= 31536000:
                        raise ValueError("invalid timer interval")
                    timers[name] = (time + seconds, seconds, action["repeating"], 0)
            elif kind in ("chat", "party-chat", "log", "tactics-message"):
                text = action.get("text")
                if not isinstance(text, str) or not text:
                    raise ValueError("missing message")
                if kind == "chat" and len(text.encode("cp936")) > 255:
                    raise ValueError("chat too long")
                if kind == "tactics-message" and (len(text.encode()) > 256 or not text.isprintable()):
                    raise ValueError("invalid tactics message")
            elif kind in ("escort", "visit", "follow"):
                if type(action.get("target")) is not int or action["target"] <= 0:
                    raise ValueError("missing target")
        if len(timers) > 8 or _size(store) > 4096:
            raise ValueError("timer or private storage limit")
        self.store.clear()
        self.store.update(store)
        self.timers = timers

    def fire(self, callback, time=0, event=None, **state):
        if self.dispatch is None:
            raise RuntimeError("disabled after callback error")
        definition = self.robot
        snapshot = dict(town=definition.spawn.get("town"), area=definition.spawn.get("area"),
                        online=[], inParty=False, inDungeon=False)
        snapshot.update(state)
        snapshot.update(time=time, event=event or {}, home=definition.spawn, store=self.store,
                        profile=definition.profile, config=definition.config)
        try:
            result, pending = self.dispatch(callback, self.vm.table_from(snapshot, recursive=True))
            result = _plain(result)
            commands = [_plain(pending[i]) for i in range(1, len(pending) + 1)]
            if _size([result, commands]) > 65536:
                raise ValueError("oversize callback result")
            self._commit(commands, time)
            if callback == "OnDungeonExit":
                self.combat = None
            if self.combat and snapshot["inDungeon"]:
                for c in commands:
                    if c["kind"] == "tactics-message":
                        self.combat.messages.append(((time - self.started_at) * 1000, c["text"]))
            return result, commands
        except Exception:
            self.dispatch = None
            self.timers.clear()
            raise

    def player_chat(self, text, player, time, **state):
        """Global subscription only. OnChat is a separate, local event."""
        for rule in self.robot.events:
            rule = {"type": rule} if isinstance(rule, str) else rule
            if rule["type"] != "player.chat":
                continue
            terms = rule.get("contains", [])
            if not isinstance(terms, list) or len(terms) > 32 or not all(isinstance(t, str) for t in terms):
                raise ValueError("invalid chat filter")
            if terms and not any(t in text for t in terms):
                continue
            event = dict(type="player.chat", text=text, player=player, mode=state.pop("mode", 3),
                         delayed=state.pop("delayed", False))
            return self.fire("OnPlayerChat", time, event, **state)
        return None, []

    def due(self, time, **state):
        """Advance a simulated clock. A timer replaced by another callback is not fired twice."""
        commands = []
        for name, entry in sorted(self.timers.items(), key=lambda t: t[1][0]):
            at, interval, repeat, count = entry
            if at > time or self.timers.get(name) is not entry:
                continue
            if repeat:
                self.timers[name] = (time + interval, interval, True, count + 1)
            else:
                del self.timers[name]
            _, actions = self.fire("OnTimer", time, dict(name=name, count=count + 1), **state)
            commands.extend(actions)
        return commands
