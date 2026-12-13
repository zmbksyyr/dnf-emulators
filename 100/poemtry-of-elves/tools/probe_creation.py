"""Self-contained wire regression; uses an isolated temporary save directory.
Usage: python tools/probe_creation.py path/to/FreshRoot.dll
"""
import importlib.util, json, pathlib, shutil, socket, struct, subprocess, sys, tempfile, time
DLL = str(pathlib.Path(sys.argv[1]).resolve())
sys.argv = [sys.argv[0], "unused", DLL]
spec = importlib.util.spec_from_file_location("wire", pathlib.Path(__file__).with_name("probe_freshroot.py"))
w = importlib.util.module_from_spec(spec)
spec.loader.exec_module(w)
dotnet = shutil.which("dotnet")
def port():
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]
with tempfile.TemporaryDirectory(prefix="freshroot-create-") as tmp:
    root = pathlib.Path(tmp)
    cfg = {"publicAddress":"127.0.0.1", "channelPort":port(), "gamePort":port(), "gmPort":port(), "relayPort":port(), "database":{"host":"127.0.0.1", "port":1}}
    (root / "config.json").write_text(json.dumps(cfg), encoding="utf-8")
    shutil.copy(pathlib.Path(__file__).resolve().parent.parent / "channel_info_s100.etc", root / "channel_info.etc")
    subprocess.run([dotnet,DLL,"create-account","testuser","testpass123","--root",tmp], check=True, stdout=subprocess.DEVNULL)
    with (root / "stdout.log").open("w") as out:
        proc = subprocess.Popen([dotnet,DLL,"run","--root",tmp], stdout=out, stderr=subprocess.STDOUT)
        try:
            for _ in range(100):
                if (root / "state/ready").exists(): break
                if proc.poll() is not None: raise RuntimeError((root / "stdout.log").read_text())
                time.sleep(.1)
            w.CFG = cfg
            g = w.GameConn()
            g.send(1, w.login_body("testuser"))
            assert g.recv()[1] == 1
            def response(op):
                for _ in range(100):
                    cls, got, body = g.recv()
                    if cls == 1 and got == op: return body
                raise AssertionError("missing response")
            def alive():
                g.send(1715, bytes(17))
                assert response(1715)[0] == 1
            valid = bytes([0])*6 + bytes([255,0,0,0,0,0])
            for name, tail in [("unsupported", bytes([255])*12), ("short", b"x"), ("badbranch", bytes.fromhex("0000FF0006000000")), ("badreserved", bytes.fromhex("0100FF0005000000")), ("badupper", bytes.fromhex("0000FF0005010000"))]:
                g.send(5, bytes([0])+struct.pack("<I",len(name))+name.encode()+struct.pack("<I",0)+tail)
                assert response(5)[0] == 0
                alive()
                print("PASS rejected options retain connection:", name)
            g.send(5, bytes([0])+struct.pack("<I",0x7fffffff)+bytes(4))
            assert response(5)[0] == 0
            alive()
            print("PASS oversized name length retains connection")
            cases = [
                (0, 0, 5, bytes.fromhex("0000FF0005000000")),
                (1, 11, 5, bytes.fromhex("0000FF0005000000")),
                (2, 15, 0, bytes.fromhex("0000FF0000000000")),
                (3, 0, 5, bytes.fromhex("000000000000FF0005000000")),
                (4, 11, 5, bytes.fromhex("000000000000FF0005000000")),
            ]
            for slot, job, branch, tail in cases:
                name = ("new"+str(slot)).encode()
                g.send(5, bytes([slot])+struct.pack("<I",len(name))+name+struct.pack("<I",job)+tail)
                ack = response(5)
                assert ack[0] == 1, (slot, job, tail.hex(), ack.hex())
                char_id = struct.unpack_from("<H", ack, 1)[0]
                for _ in range(100):
                    cls, op, roster = g.recv()
                    if cls == 0 and op == 2: break
                else: raise AssertionError("missing roster after create")
                assert roster[1] == slot+1
                alive()
                data = json.loads((root / "state/store.json").read_text(encoding="utf-8"))
                row = next(c for c in data["Characters"] if c["Id"] == char_id)
                state = json.loads(row["StateJson"])
                assert row["Job"] == job and state["job"] == job and state["grow_type"] == branch
                print("PASS create + roster + saved job/branch", job, branch, "options", len(tail))
            g.close()
            print("PASS all creation regressions")
        finally:
            proc.terminate()
            proc.wait(timeout=15)
