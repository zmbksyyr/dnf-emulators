"""Stage the V34 inventory gold label in a standalone XUI export."""
import argparse
import re
from pathlib import Path


def widen(raw):
    # Original XUI resources use UTF-16LE. Editors may export UTF-8.
    encoding = "utf-16-le" if raw.startswith((b"\xff\xfe", b"<\0")) else "utf-8"
    xml = raw.decode(encoding)
    labels = list(re.finditer(r'<CNUIControlText ID="STR:9304" [^>]+/>', xml))
    if len(labels) != 1:
        raise ValueError("Expected one gold control (9304)")
    label = labels[0]
    control = label.group()
    if "inventory_main_bottom06" not in control or 'sortType="NUM:2"' not in control:
        raise ValueError("Not the V34 inventory gold label")
    for original, replacement in (
        ('Pos="VECTOR:156, 400"', 'Pos="VECTOR:149, 400"'),
        ('stringLenth="NUM:85"', 'stringLenth="NUM:92"'),
        ('textSize="NUM:12"', 'textSize="NUM:11"'),
    ):
        if control.count(original) != 1:
            raise ValueError("Unexpected layout or already patched")
        control = control.replace(original, replacement)
    result = (xml[:label.start()] + control + xml[label.end():]).encode(encoding)
    if len(result) != len(raw):
        raise ValueError("Unexpected length change")
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("original", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    data = widen(args.original.read_bytes())
    with args.output.open("xb") as output:
        output.write(data)
