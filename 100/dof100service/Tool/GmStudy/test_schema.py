"""合成输入回归。运行 py -3 -B Tool/GmStudy/test_schema.py。"""

import json
import sqlite3
import unittest
from contextlib import closing
from pathlib import Path
from tempfile import TemporaryDirectory

import schema


class SchemaTests(unittest.TestCase):
    def setUp(self):
        root = TemporaryDirectory()
        self.addCleanup(root.cleanup)
        self.dir = Path(root.name)
        self.reference = self.dir / "参考 #1 %.db"
        self.local = self.dir / "local.db"
        self.out = self.dir / "output"
        with closing(sqlite3.connect(self.local)) as db:
            db.execute("CREATE TABLE local_entry_accounts(account TEXT PRIMARY KEY,cera INTEGER)")
            db.execute("INSERT INTO local_entry_accounts VALUES('SECRET_LOCAL',100)")
            db.commit()

    def test_empty_copy_preserves_full_ddl_without_source_data(self):
        with closing(sqlite3.connect(self.reference)) as db:
            db.executescript("""
                PRAGMA user_version=2;
                CREATE TABLE account(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL UNIQUE);
                CREATE TABLE native_cash_wallet(account_id INTEGER REFERENCES account(id), cash INT CHECK(cash>=0));
                CREATE UNIQUE INDEX by_account ON native_cash_wallet(account_id) WHERE cash>0;
                CREATE VIEW wallet AS SELECT cash FROM native_cash_wallet;
                CREATE TRIGGER starter AFTER INSERT ON account BEGIN
                    INSERT INTO native_cash_wallet VALUES(new.id, 1);
                END;
                INSERT INTO account(name) VALUES('SECRET_SOURCE');
            """)
            expected = set(db.execute("SELECT type, name, sql FROM sqlite_schema"))
        initial = {p: p.read_bytes() for p in self.dir.iterdir()}
        schema.generate(self.reference, self.local, self.out)
        self.assertEqual(initial, {p: p.read_bytes() for p in self.dir.iterdir() if p.is_file()})
        for p in self.out.iterdir():
            self.assertNotIn(b"SECRET_", p.read_bytes())
        with closing(sqlite3.connect(self.out / schema.EMPTY_DB)) as db:
            self.assertEqual(expected, set(db.execute("SELECT type, name, sql FROM sqlite_schema")))
            self.assertEqual((2,), db.execute("PRAGMA user_version").fetchone())
            for table in ("account", "native_cash_wallet", "sqlite_sequence"):
                self.assertEqual((0,), db.execute("SELECT COUNT(*) FROM " + table).fetchone())
        data = json.loads((self.out / schema.MANIFEST).read_text(encoding="utf-8"))
        self.assertEqual(["account", "native_cash_wallet"], [r["table"] for r in data["comparison"]])
        self.assertEqual({"cash": "local_entry_accounts.cera"}, data["comparison"][1]["mapping"])
        self.assertIn("未映射字段", (self.out / schema.REPORT).read_text(encoding="utf-8"))

    def test_read_committed_wal_only(self):
        with closing(sqlite3.connect(self.reference)) as db:
            db.execute("PRAGMA journal_mode=WAL")
            db.execute("CREATE TABLE in_wal(secret TEXT)")
            db.execute("INSERT INTO in_wal VALUES('SECRET_WAL')")
            db.commit()
            db.execute("BEGIN")
            db.execute("CREATE TABLE pending(id INTEGER)")
            wal = Path(str(self.reference) + "-wal")
            before = self.reference.read_bytes(), wal.read_bytes()
            schema.generate(self.reference, self.local, self.out)
            self.assertEqual(before, (self.reference.read_bytes(), wal.read_bytes()))
            self.assertNotIn(b"SECRET_WAL", (self.out / schema.EMPTY_DB).read_bytes())
            with closing(sqlite3.connect(self.out / schema.EMPTY_DB)) as check:
                self.assertEqual([("in_wal",)], check.execute("SELECT name FROM sqlite_schema").fetchall())
            db.rollback()
        self.assertFalse(wal.exists())
        schema.read_schema(self.reference)
        self.assertFalse(wal.exists())
        self.assertFalse(Path(str(self.reference) + "-shm").exists())

    def test_incomplete_sidecars_and_existing_destination(self):
        with closing(sqlite3.connect(self.reference)) as db:
            db.execute("CREATE TABLE t(id INTEGER)")
        for suffix in ("-wal", "-shm", "-journal"):
            with self.subTest(suffix=suffix):
                sidecar = Path(str(self.reference) + suffix)
                sidecar.touch()
                with self.assertRaises(ValueError):
                    schema.generate(self.reference, self.local, self.out)
                sidecar.unlink()
                self.assertFalse(self.out.exists())
                with self.assertRaises(ValueError):
                    schema.generate(self.reference, self.local, sidecar)
                self.assertFalse(sidecar.exists())
        self.out.mkdir()
        existing = self.out / schema.EMPTY_DB
        existing.write_bytes(b"keep")
        with self.assertRaises(FileExistsError):
            schema.generate(self.reference, self.local, self.out)
        self.assertEqual(b"keep", existing.read_bytes())
        with self.assertRaises(FileNotFoundError):
            schema.generate(self.dir / "missing.db", self.local, self.dir / "new")
        self.assertFalse((self.dir / "missing.db").exists())

    def test_reject_scripts_virtual_tables_and_select_during_ddl(self):
        self.reference.write_text("CREATE TABLE injected(id INT);", encoding="utf-8")
        with self.assertRaises(sqlite3.DatabaseError):
            schema.generate(self.reference, self.local, self.out)
        self.assertFalse(self.out.exists())
        for i, statement in enumerate((
            "ATTACH DATABASE 'unexpected' AS other",
            "CREATE VIRTUAL TABLE injected USING fts5(body)",
            "CREATE TABLE injected AS SELECT randomblob(10)",
            "CREATE TABLE injected(id INT); INSERT INTO injected VALUES(1)",
        )):
            with self.subTest(statement=statement):
                source = schema.read_schema(self.local)
                source["objects"][0]["sql"] = statement
                with self.assertRaises((ValueError, sqlite3.Error, sqlite3.Warning)):
                    schema.materialize(source, self.dir / f"test-{i}.db")

    def test_no_false_mapping_on_drift(self):
        with closing(sqlite3.connect(self.reference)) as db:
            db.execute("CREATE TABLE native_cash_wallet(balance INTEGER)")
            db.execute("CREATE TABLE other(id INTEGER)")
        result = schema.generate(self.reference, self.local, self.out)
        for entry in result["comparison"]:
            self.assertEqual("待核实", entry["status"])
            self.assertFalse(entry["mapping"])


if __name__ == "__main__":
    unittest.main()
