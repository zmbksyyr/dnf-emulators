#!/usr/bin/env python3
"""SQLite capacity report / online backup / explicit passive checkpoint.
Default is read-only report. Never deletes saves, records, backups or WAL files.
Exit 0=success, 1=operation error, 2=invalid arguments.
"""
import argparse
import contextlib
import json
import os
from pathlib import Path
import shutil
import sqlite3
import sys
import time

GIB = 1024 ** 3

@contextlib.contextmanager
def connect(path, mode):
    path = Path(path).resolve(strict=True)
    if not path.is_file():
        raise ValueError("database is not a regular file")
    db = sqlite3.connect(path.as_uri() + "?mode=" + mode, uri=True, timeout=5)
    try:
        yield db
    finally:
        db.close()

def report(path):
    path = Path(path).resolve(strict=True)
    with connect(path, "ro") as db:
        size = db.execute("PRAGMA page_size").fetchone()[0]
        pages = db.execute("PRAGMA page_count").fetchone()[0]
        free = db.execute("PRAGMA freelist_count").fetchone()[0]
        result = {"database": str(path), "allocated_bytes": size * pages,
                  "reusable_bytes": size * free,
                  "filesystem_free_bytes": shutil.disk_usage(path.parent).free}
        for suffix in ("", "-wal", "-shm"):
            p = Path(str(path) + suffix)
            result["file" + (suffix or "-main")] = p.stat().st_size if p.exists() else 0
        try:
            result["largest_tables_and_indexes"] = [
                {"name": name, "bytes": count}
                for name, count in db.execute(
                    "SELECT name,sum(pgsize) FROM dbstat GROUP BY name ORDER BY sum(pgsize) DESC LIMIT 20")
            ]
        except sqlite3.OperationalError as e:
            result["dbstat_unavailable"] = str(e)
    result["warnings"] = []
    if result["filesystem_free_bytes"] < 8 * GIB:
        result["warnings"].append("free space below 8GiB")
    if result["allocated_bytes"] >= 4 * GIB:
        result["warnings"].append("database allocation reached 4GiB review threshold")
    return result

def backup(path, destination, reserve_gib=8):
    path = Path(path).resolve(strict=True)
    destination = Path(destination).resolve()
    if destination.exists():
        raise ValueError("destination exists; choose a new backup name")
    if not destination.parent.is_dir():
        raise ValueError("destination directory must already exist")
    partial = destination.with_name(destination.name + ".partial-" + str(os.getpid()))
    # Exclusive create prevents overwriting unknown leftovers.
    fd = os.open(partial, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
    os.close(fd)
    try:
        with connect(path, "ro") as src:
            page_size = src.execute("PRAGMA page_size").fetchone()[0]
            page_count = src.execute("PRAGMA page_count").fetchone()[0]
            required = page_size * page_count + reserve_gib * GIB + 64 * 1024 ** 2
            if shutil.disk_usage(destination.parent).free < required:
                raise ValueError("insufficient space for a new full copy plus reserve")
            deadline = time.monotonic() + 600
            def progress(status, remaining, total):
                if time.monotonic() > deadline:
                    raise TimeoutError("backup exceeded 10 minutes")
                if shutil.disk_usage(destination.parent).free < reserve_gib * GIB:
                    raise OSError("backup reserve reached")
            with contextlib.closing(sqlite3.connect(partial)) as dst:
                src.backup(dst, pages=256, progress=progress, sleep=0.05)
                rows = dst.execute("PRAGMA quick_check").fetchall()
                if rows != [("ok",)]:
                    raise ValueError("backup quick_check failed: " + repr(rows))
        with partial.open("r+b") as stream:
            os.fsync(stream.fileno())
        # Hard link publishes without overwriting a concurrently created backup.
        os.link(partial, destination)
        partial.unlink()
        return {"backup": str(destination), "bytes": destination.stat().st_size, "quick_check": "ok"}
    except BaseException:
        # Keep only this invocation's partial result for inspection; never purge
        # a pre-existing backup or touch the live database.
        raise

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("database")
    parser.add_argument("--backup-to")
    parser.add_argument("--checkpoint", action="store_true",
                        help="explicit PASSIVE checkpoint; no truncate or VACUUM")
    args = parser.parse_args()
    if args.backup_to and args.checkpoint:
        parser.error("select only one operation")
    if args.backup_to:
        result = backup(args.database, args.backup_to)
    elif args.checkpoint:
        with connect(args.database, "rw") as db:
            result = {"checkpoint_busy_log_checkpointed": db.execute("PRAGMA wal_checkpoint(PASSIVE)").fetchone()}
    else:
        result = report(args.database)
    print(json.dumps(result, ensure_ascii=False, indent=2))

if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, sqlite3.Error, TimeoutError) as e:
        print(str(e), file=sys.stderr)
        sys.exit(1)

