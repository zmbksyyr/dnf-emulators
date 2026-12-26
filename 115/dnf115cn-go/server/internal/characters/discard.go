package characters

import (
	"context"
	"database/sql"
	"fmt"
)

// DiscardRequest 是当前客户端 CMD18(ENUM_CMDPACKET_DELETE_ITEM,"丢弃")的请求。
//
// 取证(三份实测捕获,见 docs/BUG清单.md DNF-063):正文一律 32 字节,排布是
// `u32 长度` + 一段 protobuf 风格消息 + 零填充:
//
//	u32  长度            = 其后有效字节数(实测 0x0F = 6+9、0x11 = 6+11)
//	field 2 (varint)     = 空间/列表类型,0 = 主背包
//	field 3 (length 段)  = { field 1 = 1, field 2 = 格号, field 3 = 模板号, field 4 = 数量 }
//	field 4 (varint)     = 0
//
// 三份样本与实际背包对得上:`10 44 18 d2 08`(格 68、模板 1106)、
// `10 5c 18 c0 ed fb 04`(格 92、模板 10417856)。
type DiscardRequest struct {
	Space    byte
	Slot     uint16
	Template uint32
	Count    uint32
	// Body 是长度前缀之后的那一段正文(已校验:长度自洽、尾部全零、字段在实测排布内)。
	// 应答要按同一段形状回显,见 gamewire.DiscardAck 的取证注释。
	Body []byte
}

// readVarint 读一个 protobuf 变长整数,返回值与新下标。
func readVarint(b []byte, at int) (uint64, int, error) {
	var value uint64
	var shift uint
	for at < len(b) {
		c := b[at]
		at++
		value |= uint64(c&0x7f) << shift
		if c&0x80 == 0 {
			return value, at, nil
		}
		shift += 7
		if shift > 63 {
			return 0, at, fmt.Errorf("varint too long")
		}
	}
	return 0, at, fmt.Errorf("truncated varint")
}

// DecodeDiscardRequest 只认实测过的排布:长度前缀必须等于其后有效字节数、尾部必须是零填充、
// 三个字段必须齐,任何一条不符就如实拒绝——丢弃是破坏性操作,不许猜。
func DecodeDiscardRequest(b []byte) (DiscardRequest, error) {
	var out DiscardRequest
	if len(b) != 32 {
		return out, fmt.Errorf("discard request is %d bytes, want the captured 32", len(b))
	}
	length := int(uint32(b[0]) | uint32(b[1])<<8 | uint32(b[2])<<16 | uint32(b[3])<<24)
	if length < 6 || 4+length > len(b) {
		return out, fmt.Errorf("discard length prefix %d does not fit %d bytes", length, len(b))
	}
	for _, v := range b[4+length:] {
		if v != 0 {
			return out, fmt.Errorf("discard request has non-zero padding")
		}
	}
	body := b[4 : 4+length]
	out.Body = append([]byte(nil), body...)
	at := 0
	haveSlot := false
	for at < len(body) {
		tag, next, e := readVarint(body, at)
		if e != nil {
			return out, e
		}
		at = next
		switch tag >> 3 {
		case 2:
			if tag&7 != 0 {
				return out, fmt.Errorf("discard space field is not a varint")
			}
			v, next, e := readVarint(body, at)
			if e != nil {
				return out, e
			}
			at = next
			if v > 0xff {
				return out, fmt.Errorf("discard space %d out of range", v)
			}
			out.Space = byte(v)
		case 3:
			if tag&7 != 2 {
				return out, fmt.Errorf("discard entry field is not length-delimited")
			}
			size, next, e := readVarint(body, at)
			if e != nil {
				return out, e
			}
			at = next
			if at+int(size) > len(body) {
				return out, fmt.Errorf("discard entry runs past the body")
			}
			entry := body[at : at+int(size)]
			at += int(size)
			inner := 0
			for inner < len(entry) {
				etag, next, e := readVarint(entry, inner)
				if e != nil {
					return out, e
				}
				inner = next
				if etag&7 != 0 {
					return out, fmt.Errorf("discard entry field %d is not a varint", etag>>3)
				}
				v, next, e := readVarint(entry, inner)
				if e != nil {
					return out, e
				}
				inner = next
				switch etag >> 3 {
				case 2:
					if v > 0xffff {
						return out, fmt.Errorf("discard slot %d out of range", v)
					}
					out.Slot = uint16(v)
					haveSlot = true
				case 3:
					if v > 0xffffffff {
						return out, fmt.Errorf("discard template %d out of range", v)
					}
					out.Template = uint32(v)
				case 4:
					out.Count = uint32(v)
				}
			}
		case 4:
			if tag&7 != 0 {
				return out, fmt.Errorf("discard tail field is not a varint")
			}
			if _, next, e := readVarint(body, at); e != nil {
				return out, e
			} else {
				at = next
			}
		default:
			return out, fmt.Errorf("discard field %d is not part of the captured layout", tag>>3)
		}
	}
	if !haveSlot || out.Template == 0 || out.Count == 0 {
		return out, fmt.Errorf("discard request is incomplete: %+v", out)
	}
	return out, nil
}

// Discard 按请求丢掉格子里的物品:装备整格删、可堆叠按数量扣减,模板号与存档不符一律拒绝。
// 与其它扣减一样在一个事务里做,任何一步失败都整次回滚。
func (s *Store) Discard(ctx context.Context, role int64, r DiscardRequest) (Item, error) {
	out := Item{Slot: r.Slot, Template: r.Template}
	if r.Count == 0 {
		return out, fmt.Errorf("discard count is required")
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return out, e
	}
	defer tx.Rollback()
	var quantity uint32
	e = tx.QueryRowContext(ctx, "SELECT quantity FROM stackable_items WHERE character_id=? AND slot=? AND template=?", role, r.Slot, r.Template).Scan(&quantity)
	switch {
	case e == nil:
		if quantity < r.Count {
			return out, fmt.Errorf("discard wants %d but the slot holds %d", r.Count, quantity)
		}
		out.Quantity = quantity - r.Count
		if out.Quantity == 0 {
			_, e = tx.ExecContext(ctx, "DELETE FROM stackable_items WHERE character_id=? AND slot=? AND template=?", role, r.Slot, r.Template)
		} else {
			_, e = tx.ExecContext(ctx, "UPDATE stackable_items SET quantity=? WHERE character_id=? AND slot=? AND template=?", out.Quantity, role, r.Slot, r.Template)
		}
	case e == sql.ErrNoRows:
		// 装备只许整件丢,数量必须是 1(与出售同一口径)。
		if r.Count != 1 {
			return out, fmt.Errorf("discard of an equipment row must ask for exactly one")
		}
		var id int64
		if e = tx.QueryRowContext(ctx, "SELECT id FROM items WHERE character_id=? AND space=? AND slot=? AND template=?", role, r.Space, r.Slot, r.Template).Scan(&id); e != nil {
			return out, e
		}
		if _, e = tx.ExecContext(ctx, "DELETE FROM items WHERE id=? AND character_id=?", id, role); e != nil {
			return out, e
		}
		out.Quantity = 0
	default:
		return out, e
	}
	if e != nil {
		return out, e
	}
	return out, tx.Commit()
}
