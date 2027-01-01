#!/usr/bin/env python3
"""Configure the community deployment for one public IPv4. Stop the player gateway first."""
import hashlib
import ipaddress
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile


def save(path, data):
    if isinstance(data, dict):
        data = json.dumps(data, ensure_ascii=False, indent=2) + "\n"
    with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", dir=path.parent, delete=False) as out:
        tmp = Path(out.name)
        try:
            out.write(data)
            out.flush()
            os.fsync(out.fileno())
            out.close()
            os.replace(tmp, path)
        finally:
            if tmp.exists():
                tmp.unlink()


def load(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def tls_pin(private, host):
    tls = private / "tls"
    tls.mkdir(mode=0o700, exist_ok=True)
    cert, key = tls / "player.crt", tls / "player.key"
    if cert.exists() != key.exists():
        raise SystemExit("请先配齐 tls/player.crt 和 tls/player.key，已有文件已保留。")
    if not cert.exists():
        subprocess.run([
            "openssl", "req", "-x509", "-newkey", "rsa:3072", "-nodes", "-days", "365",
            "-subj", "/CN=" + host, "-addext", "subjectAltName=IP:" + host,
            "-addext", "basicConstraints=critical,CA:FALSE",
            "-addext", "keyUsage=critical,digitalSignature,keyEncipherment",
            "-addext", "extendedKeyUsage=serverAuth", "-keyout", str(key), "-out", str(cert)
        ], check=True, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
    der = subprocess.check_output(["openssl", "x509", "-in", str(cert), "-outform", "DER"])
    return hashlib.sha256(der).hexdigest()


def main():
    if len(sys.argv) != 3:
        raise SystemExit("用法为 python3 -B configure-public.py <私有部署目录> <公网IPv4>")
    os.umask(0o077)
    private = Path(sys.argv[1]).resolve(strict=True)
    address = ipaddress.IPv4Address(sys.argv[2])
    if not address.is_global or address.is_multicast:
        raise SystemExit("请填写玩家能直连的公网 IPv4。")
    host = str(address)
    origin = "https://" + host + ":18084"
    env_file = private / "game.env"
    env = env_file.read_text(encoding="utf-8")
    setting = "export MO90_PUBLIC_IPV4=" + host
    pattern = r"(?m)^[ \t]*(?:export[ \t]+)?MO90_PUBLIC_IPV4=.*$"
    env, count = re.subn(pattern, setting, env)
    if not count:
        env = env.rstrip("\n") + "\n" + setting + "\n"
    gateway_file = private / "gateway.json"
    gateway = load(gateway_file)
    gateway.update(listen="0.0.0.0:18084", certificate="tls/player.crt", key="tls/player.key")
    pin = tls_pin(private, host)
    hub = gateway.get("launcher_hub")
    if hub:
        profile_file = private / hub["profile_file"]
        state_file = private / hub["data_dir"] / "state.json"
        profile = load(profile_file)
        update = dict(ApiUrl=origin, SettingsUrl=origin + "/launcher/settings.json",
                      GameHost=host, BootstrapPort=17001, ChannelServerId=0, CertificateSha256=pin)
        if state_file.exists():
            state = load(state_file)
            published = state["published"]
            previous = published["profile"]
            if any(previous.get(k) != profile.get(k) for k in ("UpdatePublicKey", "ExeSha256", "PvfSha256")):
                raise SystemExit("发布状态和配套文件的签名公钥或资源摘要冲突，请先处理原发布。")
            # The gateway omits zero-valued ChannelServerId when saving published state.
            if any(previous.get(k, 0 if k == "ChannelServerId" else None) != v for k, v in update.items()):
                old_origin = previous["ApiUrl"].rstrip("/")
                for entry in list(state.get("sources") or []) + [published.get("content")]:
                    if entry and entry.get("endpoint", "").rstrip("/") == old_origin:
                        entry.update(endpoint=origin, certificateSha256=pin)
                bundle = published.get("launcher")
                if bundle and bundle.get("url", "").startswith(old_origin + "/"):
                    bundle["url"] = origin + bundle["url"][len(old_origin):]
                previous.update(update)
                published["sequence"] += 1
                save(state_file, state)
        profile.update(update)
        save(profile_file, profile)
    save(env_file, env)
    save(gateway_file, gateway)
    print("Public player configuration installed.")


if __name__ == "__main__":
    main()
