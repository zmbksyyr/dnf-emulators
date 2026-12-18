"""Apply a byte delta with source, per-range, resize and final hash checks.

Omit --output to verify only in memory. An explicit output must be a NEW file.
The delta reproduces recorded machine bytes, not the original high-level builder.
"""
from pathlib import Path
import argparse
import hashlib
import json


def apply_delta(original, manifest):
    if len(original) != manifest['source']['length'] or hashlib.sha256(original).hexdigest() != manifest['source']['sha256']:
        raise ValueError('Source identity mismatch')
    old_length, new_length = manifest['resize']['old_length'], manifest['resize']['new_length']
    if old_length != len(original) or new_length != manifest['target']['length']:
        raise ValueError('Resize metadata mismatch')
    previous_end = 0
    for patch in manifest['patches']:
        offset = patch['offset']
        before, after = bytes.fromhex(patch['before_hex']), bytes.fromhex(patch['after_hex'])
        if offset < previous_end or offset < 0 or offset + len(after) > new_length:
            raise ValueError('Overlapping or out-of-range patch')
        if offset < old_length:
            if len(before) != len(after) or offset + len(before) > old_length:
                raise ValueError('Existing ranges must preserve length; use resize for size changes')
        elif before:
            raise ValueError('Appended ranges cannot claim original bytes')
        if original[offset:offset+len(before)] != before:
            raise ValueError(f'Original byte mismatch at {offset:#x}')
        previous_end = offset + len(after)
    image = bytearray(original[:new_length])
    if new_length > len(image):
        image.extend(bytes(new_length-len(image)))
    for patch in manifest['patches']:
        offset = patch['offset']
        after = bytes.fromhex(patch['after_hex'])
        image[offset:offset+len(after)] = after
    actual = hashlib.sha256(image).hexdigest()
    if len(image) != new_length or actual != manifest['target']['sha256']:
        raise ValueError('Result hash or length mismatch')
    return image


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--original', required=True, type=Path)
    parser.add_argument('--delta', type=Path, default=Path(__file__).with_name('client-final-byte-delta.json'))
    parser.add_argument('--output', type=Path, help='optional NEW file; omitted by default')
    args = parser.parse_args()
    manifest = json.loads(args.delta.read_text(encoding='utf-8'))
    original = args.original.read_bytes()
    image = apply_delta(original, manifest)
    if args.output is not None:
        if args.output.resolve() == args.original.resolve():
            raise SystemExit('Refusing to overwrite source')
        with args.output.open('xb') as stream:
            stream.write(image)
    print(json.dumps(dict(status='PASS', source_sha256=hashlib.sha256(original).hexdigest(),
                          result_sha256=hashlib.sha256(image).hexdigest(),
                          result_length=len(image), patch_ranges=len(manifest['patches']),
                          output=str(args.output) if args.output else None,
                          executable_written=args.output is not None,
                          scope='byte identity only; no live client test'), indent=2))


if __name__ == '__main__':
    main()
