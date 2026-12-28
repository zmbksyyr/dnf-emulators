import importlib.util
import json
from pathlib import Path
import shutil
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("gateway", Path(__file__).with_name("gateway.py"))
gateway = importlib.util.module_from_spec(spec)
spec.loader.exec_module(gateway)


class GatewayHandshakeTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.home = Path(self.tmp.name)
        self.root = self.home / "release"
        (self.root / "bin").mkdir(parents=True)
        (self.root / "bin/wireprobe").write_bytes(b"test-executable-v1")
        source = Path(__file__).resolve().parents[2] / "configs"
        shutil.copytree(source / "fixtures", self.root / "configs/fixtures")
        shutil.copyfile(source / "responses.linux.json", self.root / "configs/responses.linux.json")
        names = ("pvf-default.json", "character-rules.odyssey-release.json",
                 "experience.compat90.json", "drop.compat90.json", "inventory.next29.json",
                 "equipment-wear.current35.json", "cards.compat90.json",
                 "account-options.current35.json", "tutorial-routes.current35.json",
                 "tutorial-dungeons.current36.json", "vault.generated.json")
        for name in names:
            shutil.copyfile(source / name, self.root / "configs" / name)
        real_path = Path

        def mapped_path(value):
            if str(value) in ("/home/dfo115", "/home"):
                return self.home
            return real_path(value)

        self.mapping = patch.object(gateway, "Path", mapped_path)
        self.mapping.start()

    def tearDown(self):
        self.mapping.stop()
        self.tmp.cleanup()

    def plan(self):
        return gateway.plan(self.root, "192.0.2.104")[2]

    def test_launch_includes_paired_handshake_and_response_map(self):
        args = self.plan()
        self.assertEqual(args[args.index("-fixture") + 1], str(self.root / "configs/fixtures/channelinfo.bin"))
        self.assertEqual(args[args.index("-responses") + 1], str(self.root / "configs/responses.linux.json"))
        self.assertEqual(args[args.index("-game-listen") + 1], "0.0.0.0:7101")

    def test_cache_is_on_release_and_invalidates_with_executable(self):
        _, first, _ = gateway.plan(self.root, "192.0.2.104")
        self.assertEqual(first["DFO_PVF_CACHE_DIR"], str(self.root / "runtime/pvf-cache"))
        (self.root / "bin/wireprobe").write_bytes(b"test-executable-v2")
        _, second, _ = gateway.plan(self.root, "192.0.2.104")
        self.assertNotEqual(first["DFO_PVF_CACHE_IDENTITY"], second["DFO_PVF_CACHE_IDENTITY"])

    def test_missing_greeting_blocks_launch(self):
        (self.root / "configs/fixtures/channelinfo.bin").unlink()
        with self.assertRaises(FileNotFoundError):
            self.plan()

    def test_empty_greeting_blocks_launch(self):
        (self.root / "configs/fixtures/channelinfo.bin").write_bytes(b"")
        with self.assertRaisesRegex(ValueError, "wire frame"):
            self.plan()

    def test_corrupt_frame_size_blocks_launch(self):
        frame = self.root / "configs/fixtures/login-normal22.bin"
        data = bytearray(frame.read_bytes())
        data[3:7] = b"\x00" * 4
        frame.write_bytes(data)
        with self.assertRaisesRegex(ValueError, "wire frame"):
            self.plan()

    def test_missing_login_response_blocks_launch(self):
        path = self.root / "configs/responses.linux.json"
        data = json.loads(path.read_text())
        del data["1"]
        path.write_text(json.dumps(data))
        with self.assertRaisesRegex(ValueError, "mapping"):
            self.plan()

    def test_wrong_login_response_file_blocks_launch(self):
        path = self.root / "configs/responses.linux.json"
        data = json.loads(path.read_text())
        data["1"] = "configs/fixtures/precheck_ok.bin"
        path.write_text(json.dumps(data))
        with self.assertRaisesRegex(ValueError, "unexpected"):
            self.plan()

    def test_vault_initialization_service_is_enabled(self):
        args = self.plan()
        self.assertEqual(args[args.index("-vault-rules") + 1], str(self.root / "configs/vault.generated.json"))

    def test_missing_vault_policy_blocks_incomplete_town_launch(self):
        (self.root / "configs/vault.generated.json").unlink()
        with self.assertRaisesRegex(ValueError, "vault.generated"):
            self.plan()

    def test_wire_encoding_matches_paired_client(self):
        with patch.dict(gateway.os.environ, {}, clear=True):
            env = gateway.plan(self.root, "192.0.2.104")[1]
            self.assertEqual(env["DFO_WIRE_TEXT_UTF8"], "1")

    def test_gbk_override_blocks_mixed_encoding_launch(self):
        with patch.dict(gateway.os.environ, {"DFO_WIRE_TEXT_UTF8": "0"}):
            with self.assertRaisesRegex(ValueError, "UTF-8 client"):
                self.plan()


if __name__ == "__main__":
    unittest.main(verbosity=2)
