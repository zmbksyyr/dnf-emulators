"""制作装备栏按钮汉化；仅改指定按钮的文字像素，保留其它帧。"""
import hashlib
import io
import struct
import zlib

from PIL import Image, ImageDraw, ImageFont


LABELS = {315: '百科辞典', 396: '故事簿', 609: '怪物图鉴', 648: '装备模拟', 655: '装备库'}
COLORS = ((169, 135, 89, 255), (227, 212, 154, 255),
          (227, 212, 154, 255), (129, 129, 129, 255))


def build_inventory_image(original, font_data):
    if hashlib.sha256(original).hexdigest() != '0fd7071e4c03cf8a51dffa1110705183581468c7664a02465081bd8a4fe9a524':
        raise ValueError('必须使用已核实的英文原版装备栏图集')
    if original[:16] != b'Neople Img File\0' or struct.unpack_from('<II', original, 24) != (2, 680):
        raise ValueError('装备栏图集版本不匹配')
    index_size = struct.unpack_from('<I', original, 16)[0]
    header = bytearray(original[:32 + index_size])
    font = ImageFont.truetype(io.BytesIO(font_data), 10)
    cursor, offset, payload, changed = len(header), 32, [], set()
    for number in range(680):
        kind = struct.unpack_from('<I', original, offset)[0]
        if kind == 17:
            offset += 8
            continue
        fields = struct.unpack_from('<9I', original, offset)
        color, compression, width, height, size, x, y, canvas_w, canvas_h = fields
        if color not in (14, 15, 16) or compression not in (5, 6):
            raise ValueError('装备栏图集帧格式不匹配')
        if compression == 5:
            size = width * height * (4 if color == 16 else 2)
        data = original[cursor:cursor + size]
        if len(data) != size:
            raise ValueError('装备栏图集帧越界')
        base = next((base for base in LABELS if base <= number < base + 4), None)
        if base is not None:
            if color != 16 or compression != 6 or (canvas_w, canvas_h) != (45, 51):
                raise ValueError('按钮尺寸或像素格式已变化')
            image = Image.frombytes('RGBA', (width, height), zlib.decompress(data), 'raw', 'BGRA')
            before = image.copy()
            # 文字行之外保持逐像素不变；取同一按钮下方的干净背景行，保留两侧边框。
            pressed = int(number - base == 2)
            top, bottom = 33 + pressed - y, 45 + pressed - y
            background = image.crop((0, bottom, width, bottom + 1))
            for row in range(top, bottom):
                image.paste(background, (0, row))
            label = LABELS[base]
            mask = Image.new('1', image.size)
            drawing = ImageDraw.Draw(mask)
            drawing.fontmode = '1'
            box = font.getbbox(label)
            text_width = round(font.getlength(label))
            if text_width > width or box[3] - box[1] > bottom - top:
                raise ValueError('中文按钮文字超出原版范围')
            drawing.text(((canvas_w - text_width) // 2 - x, top - box[1]), label,
                         font=font, fill=1)
            image.paste(COLORS[number - base], (0, 0), mask)
            if (image.crop((0, 0, width, top)).tobytes() != before.crop((0, 0, width, top)).tobytes()
                    or image.crop((0, bottom, width, height)).tobytes()
                    != before.crop((0, bottom, width, height)).tobytes()):
                raise ValueError('按钮图标或边框被改动')
            pixels = image.tobytes('raw', 'BGRA')
            data = min((zlib.compress(pixels, level) for level in range(1, 10)), key=len)
            if zlib.decompress(data) != pixels:
                raise ValueError('按钮压缩回读失败')
            struct.pack_into('<I', header, offset + 16, len(data))
            changed.add(number)
        payload.append(data)
        cursor += size
        offset += 36
    result = bytes(header) + b''.join(payload)
    expected = {base + state for base in LABELS for state in range(4)}
    if cursor != len(original) or offset != len(header) or changed != expected:
        raise ValueError('装备栏图集结构或修复数量异常')
    if len(result) > len(original):
        raise ValueError('汉化图集超出原版空间，拒绝移动其它图片条目')
    return result
