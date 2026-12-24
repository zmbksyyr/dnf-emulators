import importlib.util
import contextlib
import json
from pathlib import Path
import sqlite3
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("storage", Path(__file__).with_name("storage.py"))
storage = importlib.util.module_from_spec(spec)
spec.loader.exec_module(storage)

class StorageTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name)
        self.path = self.root / "save.sqlite3"
        self.db = sqlite3.connect(self.path)
        self.db.execute("PRAGMA journal_mode=WAL")
        self.db.execute("CREATE TABLE rewards(id INTEGER PRIMARY KEY, value TEXT)")
        self.db.execute("INSERT INTO rewards VALUES(1,'claimed-once')")
        self.db.commit()

    def tearDown(self):
        self.db.close()
        self.tmp.cleanup()

    def test_online_backup_includes_committed_wal_and_is_no_clobber(self):
        target = self.root / "copy.sqlite3"
        result = storage.backup(self.path, target, reserve_gib=0)
        self.assertEqual(result["quick_check"], "ok")
        with contextlib.closing(sqlite3.connect(target)) as db:
            self.assertEqual(db.execute("SELECT value FROM rewards").fetchone()[0], "claimed-once")
        old = target.read_bytes()
        with self.assertRaises(ValueError):
            storage.backup(self.path, target, reserve_gib=0)
        self.assertEqual(old, target.read_bytes())

    def test_missing_database_never_creates_empty_save(self):
        missing = self.root / "missing.sqlite3"
        with self.assertRaises(FileNotFoundError):
            storage.report(missing)
        self.assertFalse(missing.exists())

    def test_report_does_not_change_rewards(self):
        result = storage.report(self.path)
        self.assertGreater(result["allocated_bytes"], 0)
        self.assertEqual(self.db.execute("SELECT count(*) FROM rewards").fetchone()[0], 1)

    def test_low_disk_blocks_backup_and_preserves_live_save(self):
        disk = type("Disk", (), {"free": 0})()
        with patch.object(storage.shutil, "disk_usage", return_value=disk):
            with self.assertRaises(ValueError):
                storage.backup(self.path, self.root / "rejected.sqlite3")
        self.assertFalse((self.root / "rejected.sqlite3").exists())
        self.assertEqual(self.db.execute("SELECT value FROM rewards").fetchone()[0], "claimed-once")

if __name__ == "__main__":
    unittest.main()

