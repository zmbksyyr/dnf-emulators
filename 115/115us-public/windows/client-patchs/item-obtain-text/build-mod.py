"""Package the independently removable item text plugin. No client writes."""
import hashlib
import json
from pathlib import Path
import zipfile


def main():
    root = Path(__file__).resolve().parent
    dll = root / "dist/ItemObtainText.dll"
    data = dll.read_bytes()
    manifest = {
        "schema": 2,
        "id": "qol.item-obtain-text",
        "version": "1.0.4",
        "name": "物品获得提示中文语序",
        "author": "DFO 115us",
        "description": "将个人物品获得提示调整为获得[物品名]数量个；仅显示，不修改奖励。",
        "permissions": ["client.file.write"],
        "requires": ["qol.client-host"],
        "layers": {"client": {"ops": [{
            "kind": "file.add",
            "target": ".115us-mods/ItemObtainText.dll",
            "source": "client/ItemObtainText.dll",
            "size": len(data),
            "sha256": hashlib.sha256(data).hexdigest(),
        }]}},
    }
    output = root / ("dist/item-obtain-text-%s.zip" % manifest["version"])
    with zipfile.ZipFile(output, "w", zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("mod.json", json.dumps(manifest, ensure_ascii=False, indent=2) + "\n")
        archive.writestr("client/ItemObtainText.dll", data)
        archive.write(root / "README.md", "README.md")
    print(f"PACKED {len(data)} bytes SHA256 {hashlib.sha256(data).hexdigest()}")


if __name__ == "__main__":
    main()
