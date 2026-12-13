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
            for name, tail in [("unsupported", bytes([255])*12), ("short", b"x")]:
                g.send(5, bytes([0])+struct.pack("<I",len(name))+name.encode()+struct.pack("<I",0)+tail)
                assert response(5)[0] == 0
                alive()
                print("PASS rejected options retain connection:", name)
            g.send(5, bytes([0])+struct.pack("<I",0x7fffffff)+bytes(4))
            assert response(5)[0] == 0
            alive()
            print("PASS oversized name length retains connection")
            for slot, job in enumerate([0, 15]):
                name = ("new"+str(job)).encode()
                g.send(5, bytes([slot])+struct.pack("<I",len(name))+name+struct.pack("<I",job)+valid)
                assert response(5)[0] == 1
                alive()
                print("PASS create and roster job", job)
            g.close()
            print("PASS all creation regressions")
        finally:
            proc.terminate()
            proc.wait(timeout=15)
