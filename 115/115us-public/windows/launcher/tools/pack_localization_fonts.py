"""打包中等字重的矢量中文正文与粗体标题，保留正常数字及原生字形提示。"""
import argparse
import hashlib
import io
import json
from pathlib import Path

from fontTools.pens.t2CharStringPen import T2CharStringPen
from fontTools.pens.transformPen import TransformPen
from fontTools.ttLib import TTFont
from PIL import ImageFont

FONT_LICENSE = Path(__file__).with_name('font-OFL.txt')
# 官方原始正文：https://github.com/notofonts/noto-cjk/blob/main/Sans/OTF/SimplifiedChinese/NotoSansCJKsc-Medium.otf

# 文件名和家族名属于客户端资源接口；正文使用真实 500 字重，标题使用 700 字重。
FAMILIES = {
    'DNFBitBitv2.ttf': ('DNF Bit Bit v2', 'Regular'),
    'DNFForgedBlade-Bold.ttf': ('DNF Forged Blade', 'Bold'),
    'DNFForgedBlade-Light.ttf': ('DNF Forged Blade', 'Light'),
    'DNFForgedBlade-Medium.ttf': ('DNF Forged Blade', 'Medium'),
    'MPLUSRounded1c-Bold.ttf': ('M PLUS Rounded 1c', 'Bold'),
    'NotoSansCJKsc-Bold.otf': ('Noto Sans CJK SC', 'Bold'),
    'NotoSansCJKsc-Regular.otf': ('Noto Sans CJK SC', 'Regular'),
    'NotoSansKR-Bold.ttf': ('Noto Sans KR', 'Bold'),
    'NotoSansKR-Medium.ttf': ('Noto Sans KR', 'Medium'),
    'NotoSansKR-Regular.ttf': ('Noto Sans KR', 'Regular'),
    'NotoSansSC-Bold.otf': ('Noto Sans SC', 'Bold'),
    'NotoSansSC-Light.otf': ('Noto Sans SC', 'Light'),
    'NotoSansSC-Regular.otf': ('Noto Sans SC', 'Regular'),
    'NotoSerifSC-Black.otf': ('Noto Serif SC', 'Black'),
    'NotoSerifSC-Bold.otf': ('Noto Serif SC', 'Bold'),
    'NotoSerifSC-SemiBold.otf': ('Noto Serif SC', 'SemiBold'),
}


def compact_level_prefix(font):
    """只收紧等级前缀，数字和中文的 CFF 字形及提示程序保持原样。"""
    cmap, glyphs = font.getBestCmap(), font.getGlyphSet()
    top = font['CFF '].cff.topDictIndex[0]
    for character in 'Lv ':
        name = cmap[ord(character)]
        old_width, bearing = font['hmtx'].metrics[name]
        width = round(font['head'].unitsPerEm * (32 if character == ' ' else 64) / 256)
        scale = width / old_width
        charstring = top.CharStrings[name]
        pen = T2CharStringPen(width - charstring.private.nominalWidthX, glyphs)
        glyphs[name].draw(TransformPen(pen, (scale, 0, 0, 1, 0, 0)))
        top.CharStrings[name] = pen.getCharString(charstring.private, charstring.globalSubrs)
        font['hmtx'].metrics[name] = (width, round(bearing * scale))


def font_alias(font, filename, family, style):
    """提供客户端所需家族别名，保留字形表供资源包去重。"""
    full_name = family if style == 'Regular' else family + ' ' + style
    postscript = Path(filename).stem
    names = {1: family, 2: style, 3: 'DFO-ZH-20260927-4;' + postscript,
             4: full_name, 5: 'Version 4.000; DFO ZH', 6: postscript,
             13: FONT_LICENSE.read_text(encoding='utf-8'), 16: family, 17: style}
    font['name'].names = [row for row in font['name'].names if row.nameID not in names]
    for number, text in names.items():
        font['name'].setName(text, number, 3, 1, 0x409)
        font['name'].setName(text, number, 1, 0, 0)
    font['head'].fontRevision = 4.0


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', required=True, type=Path, help='含原版 NotoSansCJKsc 常规和粗体的目录')
    parser.add_argument('--body-font', required=True, type=Path, help='原版 Noto Sans CJK SC Medium 500 字重正文')
    parser.add_argument('--output', required=True, type=Path)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    templates, manifest = {}, {}
    # 正文固定到官方 2.004 版本，避免反复压缩已生成的字体或混用未知字形。
    if hashlib.sha256(args.body_font.read_bytes()).hexdigest() != 'ca094f6b0001fb048ca39ddd797a0cdb0179e1e55c6561e111c49c3e6a61d7b7':
        raise ValueError('正文源与已核对的 Noto Sans CJK SC Medium 2.004 不一致')
    for path, weight in ((args.body_font, 500), (args.source / 'NotoSansCJKsc-Bold.otf', 700)):
        with TTFont(path,
                    recalcTimestamp=False, recalcBBoxes=False) as font:
            if font['OS/2'].usWeightClass != weight:
                raise ValueError('源字体字重不匹配：' + str(path))
            if 'CFF ' not in font or 'EBDT' in font:
                raise ValueError('必须使用矢量 CFF 字体：' + str(path))
            if weight == 500:
                compact_level_prefix(font)
            buffer = io.BytesIO()
            font.save(buffer)
            templates[weight] = buffer.getvalue()
    for filename, (family, style) in FAMILIES.items():
        weight = 700 if style in ('Bold', 'Black', 'SemiBold') else 500
        output = args.output / filename
        with TTFont(io.BytesIO(templates[weight]), recalcTimestamp=False, recalcBBoxes=False) as font:
            font_alias(font, filename, family, style)
            font.save(output)
        # 回读核对字形与真实字重；正常数字不能再被技能标签的宽度限制全局压缩。
        with TTFont(output) as font:
            cmap = font.getBestCmap()
            if font['name'].getDebugName(1) != family or font['OS/2'].usWeightClass != weight:
                raise ValueError('字体家族或字重校验失败：' + filename)
            if any(ord(ch) not in cmap for ch in '汉化装备技能契约剑觉奥德赛剧情模式开始'):
                raise ValueError('中文字体缺少必需字形：' + filename)
            source_path = args.body_font if weight == 500 else args.source / 'NotoSansCJKsc-Bold.otf'
            with TTFont(source_path) as original:
                original_cmap = original.getBestCmap()
                for ch in '0123456789':
                    name, before_name = cmap[ord(ch)], original_cmap[ord(ch)]
                    if font['hmtx'].metrics[name] != original['hmtx'].metrics[before_name]:
                        raise ValueError('数字字宽校验失败：' + filename)
                    after_cs = font['CFF '].cff.topDictIndex[0].CharStrings[name]
                    before_cs = original['CFF '].cff.topDictIndex[0].CharStrings[before_name]
                    after_cs.decompile()
                    before_cs.decompile()
                    if after_cs.program != before_cs.program:
                        raise ValueError('数字轮廓或提示程序校验失败：' + filename)
            if 'EBDT' in font or 'EBLC' in font:
                raise ValueError('不能重新引入点阵替换：' + filename)
        if weight == 500:
            # 旧实机记录的等级标签为 13 像素、宽 32；不能用假设的 18 像素三位数
            # 约束去压缩整个游戏的数字。覆盖原生字号两位/三位数与觉醒短标签。
            label_font = ImageFont.truetype(str(output), 13)
            if max(label_font.getlength('Lv ' + str(level)) for level in range(1000)) > 32:
                raise ValueError('原生技能标签仍会截断：' + filename)
            if any(label_font.getlength(text) > 32 for text in ('1觉', '2觉')):
                raise ValueError('觉醒短标签超宽：' + filename)
            del label_font
        with output.open('rb') as source:
            manifest[filename] = hashlib.file_digest(source, 'sha256').hexdigest()
        print('已打包：' + filename, flush=True)
    (args.output.parent / 'fonts.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding='utf-8')


if __name__ == '__main__':
    main()
