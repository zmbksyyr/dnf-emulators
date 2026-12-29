"""把免签名格式 3 清单上传到七牛 dnf115/updates/unsigned/latest.json。

  python -I -B scripts/publish-unsigned-manifest.py <分卷目录> --config qiniu.json --sdk qiniu-sdk --check
  python -I -B scripts/publish-unsigned-manifest.py <分卷目录> --config qiniu.json --sdk qiniu-sdk

分卷目录由 split-gitee-update.ps1 生成，包含 latest.json 和 gitee/ 下的附件分卷。
先上传 Gitee 发行版附件并匿名下载核对，再执行本脚本切换清单。只写清单，不上传 ZIP。
版本必须高于线上清单版本，避免误把已安装用户降级。凭据只从 --config 读取，不打印。
"""
import argparse
import hashlib
import json
import logging
import re
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path

PREFIX = "dnf115/updates/unsigned/"


def check(ok, message):
    if not ok:
        raise SystemExit(message)


def digest_parts(folder, manifest):
    version = manifest["Version"]
    name = f"DNF115-{version}.zip"
    parts = sorted((folder / "gitee").glob(name + ".*"))
    if not parts:
        return
    check(len(parts) <= 2, "分卷数量超出当前格式")
    total = hashlib.sha256()
    for i, part in enumerate(parts):
        size = part.stat().st_size
        check(0 < size <= 64 << 20, "分卷大小无效：" + part.name)
        if i < len(parts) - 1:
            check(size == 64 << 20, "非末卷必须正好 64 MiB：" + part.name)
        with part.open("rb") as stream:
            for chunk in iter(lambda: stream.read(1 << 20), b""):
                total.update(chunk)
    check(sum(p.stat().st_size for p in parts) == manifest["Size"] and
          total.hexdigest().upper() == manifest["Sha256"], "分卷与清单大小或 SHA-256 不一致")


def public(config, key):
    url = "http://" + config["domain"].lower().rstrip("/") + "/" + key + "?v=" + str(int(time.time() / 60))
    try:
        with urllib.request.urlopen(url, timeout=20) as response:
            return response.read(4096)
    except (urllib.error.HTTPError, urllib.error.URLError, TimeoutError):
        return None


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("folder", type=Path, help="split-gitee-update.ps1 的输出目录")
    ap.add_argument("--config", type=Path, required=True, help="含 ak/sk/bucket/domain 的 qiniu.json")
    ap.add_argument("--sdk", type=Path, required=True, help="qiniu-sdk 源码目录")
    ap.add_argument("--check", action="store_true", help="只核对本地清单和分卷，不上传")
    ap.add_argument("--force", action="store_true", help="允许清单版本不高于线上版本")
    args = ap.parse_args()
    folder = args.folder.resolve(strict=True)
    raw = (folder / "latest.json").read_bytes()
    check(len(raw) <= 4096, "清单过大")
    manifest = json.loads(raw)
    version = manifest.get("Version", "")
    check(manifest.get("Format") == 3 and "Signature" not in manifest, "不是格式 3 免签名清单")
    check(re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version) and
          version == ".".join(str(int(x)) for x in version.split(".")), "版本号无效")
    check(0 < manifest.get("Size", 0) <= 128 << 20 and re.fullmatch(r"[0-9A-F]{64}", manifest.get("Sha256", "")),
          "清单大小或摘要无效")
    digest_parts(folder, manifest)
    print(f"本地清单 {version}，{manifest['Size']} 字节，SHA-256 {manifest['Sha256'][:12]}…", flush=True)

    config = json.loads(args.config.read_bytes())
    bucket, domain = config["bucket"], config["domain"].lower().rstrip("/")
    check(re.fullmatch(r"[a-z0-9.-]+", domain) and config.get("ak") and config.get("sk"), "七牛配置无效")
    sys.dont_write_bytecode = True
    sys.path.insert(0, str(args.sdk.resolve(strict=True)))
    import qiniu
    from qiniu.http.endpoint import Endpoint
    from qiniu.http.regions_provider import QueryRegionsProvider
    from qiniu.services.storage.uploaders import FormUploader

    auth = qiniu.Auth(config["ak"], config["sk"])
    regions = list(QueryRegionsProvider(config["ak"], bucket, [Endpoint("uc.qiniuapi.com")], "https"))
    check(regions, "无法查询七牛区域")
    manager = qiniu.BucketManager(auth, preferred_scheme="https", regions=regions)
    uploader = FormUploader(bucket, auth=auth, preferred_scheme="https", regions=regions)
    key = PREFIX + "latest.json"
    want = qiniu.etag(str(folder / "latest.json"))
    info, response = manager.stat(bucket, key)
    check(response.status_code in (200, 612), f"查询线上清单失败：HTTP {response.status_code}")
    have = None if response.status_code == 612 else info["hash"]
    if have == want:
        print("线上清单已经一致", flush=True)
        return
    if args.check:
        print("线上清单需要更新。核对通过，未上传。", flush=True)
        return
    if not args.force:
        current = public(config, key)
        if current:
            try:
                old = json.loads(current)
                check(tuple(int(x) for x in old["Version"].split(".")) <
                      tuple(int(x) for x in version.split(".")),
                      f"新版本 {version} 不高于线上 {old['Version']}，拒绝降级或重复发布")
            except (KeyError, ValueError, TypeError):
                check(False, "线上旧清单无法解析，未上传")
    policy = {"insertOnly": 1} if have is None else {}
    _, response = uploader.upload(key, data=raw, file_name="latest.json", mime_type="application/json",
                                  up_token=auth.upload_token(bucket, key, 300, policy))
    check(response.status_code == 200, f"清单上传失败：HTTP {response.status_code}")
    info, response = manager.stat(bucket, key)
    check(response.status_code == 200 and info["hash"] == want, "清单上传后回读不一致")
    cdn = qiniu.CdnManager(auth)
    cdn.server = "https://fusion.qiniuapi.com"
    urls = [f"http://{domain}/{key}"]
    result, response = cdn.refresh_urls(urls)
    print("清单已上传核对，CDN 刷新" + ("成功" if response.status_code == 200 and result.get("code") == 200 else "未确认"),
          flush=True)
    for attempt in range(5):
        data = public(config, key)
        if data is None:
            data = public(config, key)
        if data is not None and json.loads(data) == manifest:
            print(f"公网清单 {version} 已回读一致", flush=True)
            return
        time.sleep(5)
    raise SystemExit("公网清单暂未回读到新版本，请稍后手动核对")


if __name__ == "__main__":
    logging.disable(logging.CRITICAL)
    main()
