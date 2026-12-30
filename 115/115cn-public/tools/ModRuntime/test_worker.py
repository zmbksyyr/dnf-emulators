"""Public service tests: synthetic schema-1 packages only; no game data needed."""
import json
from pathlib import Path
import tempfile
import unittest
from zipfile import ZipFile

from worker import register


class Scripts(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.plan = self.root / "script-mods.json"
        self.entries = []

    def package(self, name, source, robot="visitor"):
        path = self.root / (name + ".dnfmod")
        mod = dict(schema=1, client="115CN", kind="script", id=name,
                   components=[dict(id="settings"), dict(id="main", requires=["settings"])],
                   server=dict(apiVersion=5, robots=[
                       dict(id=robot, component="settings", profile="profile.json", source="main.lua",
                            events=[dict(type="player.chat", contains=["来"])])]))
        with ZipFile(path, "w") as z:
            z.writestr("mod.json", json.dumps(mod))
            z.writestr("profile.json", json.dumps(dict(name="伙伴", job=0)))
            z.writestr("main.lua", source)
        self.entries.append(dict(path=str(path), components=["main"]))
        self.plan.write_text(json.dumps(dict(packages=self.entries)))
        return path

    def test_session(self):
        path = self.package("sample", """
            return {
              Start=function(self,c)
                self:SetTimer("greet",2,false)
                if self:Load("done") then self:ReturnHome() end
              end,
              OnTimer=function(self,c) self:Chat("你好") end,
              OnPlayerChat=function(self,c) self:Visit(c.event.player.actor) end,
              OnVisitArrived=function(self,c) self:Save("done",true) end,
              OnPartyInvite=function(self,c) return c.event.allowed end
            }""")
        original = path.read_bytes()
        robots, skipped = register(self.plan, self.root)
        self.assertEqual(skipped, 0)
        actor = robots["sample/visitor"]
        self.assertEqual(actor.call("Start", dict(time=1))["commands"], [])
        self.assertEqual(actor.call("Tick", dict(time=2))["commands"], [])
        self.assertEqual(actor.call("Tick", dict(time=3))["commands"], [dict(kind="chat", text="你好")])
        for text, expected in [("走", []), ("来", [dict(kind="visit", target=7, distance=60)])]:
            ctx = dict(time=4, event=dict(player=dict(actor=7), text=text))
            self.assertEqual(actor.call("OnPlayerChat", ctx)["commands"], expected)
        actor.call("OnVisitArrived", dict(time=5))
        self.assertTrue(actor.call("OnPartyInvite", dict(time=6, event=dict(allowed=True)))["accepted"])
        restored = register(self.plan, self.root)[0]["sample/visitor"]
        self.assertEqual(restored.call("Start", dict(time=7))["commands"], [dict(kind="return-home")])
        self.assertEqual(path.read_bytes(), original)

    def test_limits(self):
        self.package("badpath", "return {}", "../other")
        self.package("badlua", "while true do end")
        self.package("unavailable", 'return {Start=function(self,c) self:Chat(io.read()) end}')
        self.package("valid", "return {}")
        robots, skipped = register(self.plan, self.root)
        self.assertEqual(skipped, 2)
        with self.assertRaises(Exception):
            robots["unavailable/visitor"].call("Start", dict(time=1))
        self.assertEqual(robots["valid/visitor"].call("Start", dict(time=1))["commands"], [])


if __name__ == "__main__":
    unittest.main()
