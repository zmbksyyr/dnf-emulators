package modkit

// pvfstringfix.go —— 跨归档**移植片段**时，把脚本里的字符串重新编码。
//
// # 为什么必须有这一步
//
// 单元里的字符串是一个 **magic**，而 magic 是**该归档自己串池里的直接偏移**
//（decode.go：`v&1` 选池、`v>>1` 是偏移）。所以把一份脚本从 A 归档抄到 B 归档时：
//
//	单元里的 magic 仍然指向 A 的串池 ⇒ 在 B 里越界或指向无关文本。
//
// 实测两次踩到，症状很不相同，但根因是同一个：
//   - `list/stackable.lst` 的追加行 → 解析器报 `invalid source index at cell 848432`；
//   - 龙袍的 241 个脚本（`.stk` / `.equ`）→ 物品**搜得到但名称缺失、未标注类型**，
//     发放出来**附件是空的**（服务端读不到脚本内容，实体化失败）。
//
// 修法是通用的：扫描待移植单元的**每一个字符串单元**，用**源归档**的视图解析出文本，
// 交给写入器（`PVFEdit.PoolFixups`）追加进**目标归档**的串池并回填新 magic。
//
// # 哪些单元是字符串
//
// 类型字节 == 6（与服务端物品索引一致：`typeCells[0].Type == 6` 才当作文本值）。
// `[tag]` 这类标签是类型 3，标签名来自**固定标签表**（不是池偏移），所以不需要回填。

import (
	"encoding/binary"
	"fmt"
	"strings"
)

// pvfCellString / pvfCellTag 是**携带串池引用**的两种单元类型。
//
// 依据（GM/服务端两处解码器一致）：
//
//	decode.go  decodeScript:  case 3: resolveString(value)   ← 标签，如 `[stackable type]`
//	                          case 6: resolveString(value)   ← 值，如 `[booster selection]`
//	tokens.go  Tokens:        case 3, 6: a.resolveString(int(t.Value))
//
// 其余类型不是串池引用（0 整数、2 浮点、5/7 是占位符 `{N=``}`），**不能**回填 ——
// 把那几个当成字符串会把数值改坏。
//
// 实测教训：只回填 type 6 是不够的 —— 标签（type 3）读不出来时，
// 解析器连 `[stackable type]` 这个**节标题**都找不到，于是"类型未标注"。
const (
	pvfCellString = 6
	pvfCellTag    = 3
)

func pvfCellHasPoolRef(t byte) bool { return t == pvfCellString || t == pvfCellTag }

// PVFStringRecoder 持有**源归档**的视图，用来把一段单元里的字符串解析成文本。
//
// 视图要解 471 MB 串池，所以**开一次、反复用**（241 个片段共用一份）。
type PVFStringRecoder struct {
	view  *pvfView
	close func() error
}

// OpenPVFStringRecoder 打开源归档（只读）。
func OpenPVFStringRecoder(archive string) (*PVFStringRecoder, error) {
	v, closeSrc, err := openPVFView(archive)
	if err != nil {
		return nil, fmt.Errorf("打开源归档失败：%w", err)
	}
	return &PVFStringRecoder{view: v, close: closeSrc}, nil
}

// Close 释放源归档视图。
func (r *PVFStringRecoder) Close() {
	if r != nil && r.close != nil {
		_ = r.close()
	}
}

// Fixups 扫描一段单元，返回其中所有字符串单元对应的串池修正项。
//
// Offset 取"单元起点 + 1"（= 单元里 u32 字段的字节下标），与 PVFPoolFixup 的约定一致。
func (r *PVFStringRecoder) Fixups(cells []byte) []PVFPoolFixup {
	if r == nil || r.view == nil || len(cells)%5 != 0 {
		return nil
	}
	var out []PVFPoolFixup
	for i := 0; i+5 <= len(cells); i += 5 {
		if !pvfCellHasPoolRef(cells[i]) {
			continue
		}
		text := r.view.resolve(int(int32(binary.LittleEndian.Uint32(cells[i+1 : i+5]))))
		if text == "" {
			continue
		}
		out = append(out, PVFPoolFixup{Offset: i + 1, Text: text})
	}
	return out
}

// PackFixups 把修正项编码成 `*.fixups` 旁挂文件的文本（每行 `offset<TAB>文本`）。
//
// 文本里的反斜杠与换行必须转义：脚本里的 `[explain]` 之类**可以跨行**，
// 不转义就会把一行拆成两行，读回来时文本被截断（而且是静默的）。
func PackFixups(list []PVFPoolFixup) []byte {
	var b []byte
	for _, fx := range list {
		b = append(b, []byte(fmt.Sprintf("%d\t%s\n", fx.Offset, escapeFixupText(fx.Text)))...)
	}
	return b
}

func escapeFixupText(s string) string {
	var b []byte
	for i := 0; i < len(s); i++ {
		switch s[i] {
		case '\\':
			b = append(b, '\\', '\\')
		case '\n':
			b = append(b, '\\', 'n')
		case '\r':
			b = append(b, '\\', 'r')
		case '\t':
			b = append(b, '\\', 't')
		default:
			b = append(b, s[i])
		}
	}
	return string(b)
}

// UnescapeFixupText 是 escapeFixupText 的逆；供读端（pvfFixups）使用。
func UnescapeFixupText(s string) string {
	if !strings.ContainsRune(s, '\\') {
		return s
	}
	var b []byte
	for i := 0; i < len(s); i++ {
		if s[i] != '\\' || i+1 >= len(s) {
			b = append(b, s[i])
			continue
		}
		i++
		switch s[i] {
		case 'n':
			b = append(b, '\n')
		case 'r':
			b = append(b, '\r')
		case 't':
			b = append(b, '\t')
		case '\\':
			b = append(b, '\\')
		default:
			b = append(b, '\\', s[i])
		}
	}
	return string(b)
}
