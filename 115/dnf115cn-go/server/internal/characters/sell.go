package characters

import (
	"context"
	"database/sql"
	"encoding/binary"
	"fmt"
)

// SellEntry / SellRequest 是当前客户端 CMD22 (ENUM_CMDPACKET_SELL_ITEM) 的请求。
//
// 取证(全部来自本机隔离客户端 DNF.exe 55.9.19.0):
//   - 单件出售 ItemSellConfirmWindow::sendSellItemPacket 0x146ba3f80:
//     0x146ba4285 起依次写 u32(全局 0x14F07B3C0)、u32(窗口 0x1E9 的 NPC 号,
//     窗口不存在时写 0xFFFFFFFF)、u8 1(条目数)、u8 空间、u16 格号、u32 数量、
//     u32 校验;
//   - 多选出售 MultiSellItemWindow 的发送器 0x146ba43d0 写同样的头部,条目数是
//     向量长度,并且每个条目后面各写一次校验;
//   - 校验值在两处都是 (格号+数量+空间)*2 + (0x145611580()->[0x50]==1 ? 1 : 0),
//     那个字节是客户端自己的开关,服务端只能接受 0/1 两种取值;
//   - 2026-09-16 v75 实测明文 24 字节(20 有效 + 4 填充):
//     e8030000 e8030000 01 00 0a00 01000000 17000000
//     即 param=1000, npc=1000, n=1, 空间0 格号10 数量1, 校验 23 = (10+1+0)*2+1。
type SellEntry struct {
	Space byte
	Slot  uint16
	Count uint32
}

type SellRequest struct {
	Param   uint32
	NPC     uint32
	Entries []SellEntry
}

const sellHeaderSize = 9
const sellEntrySize = 11

// DecodeSellRequest 只接受本版本取证过的排布;尾部是当前密码分组的填充,必须为零。
func DecodeSellRequest(b []byte) (SellRequest, error) {
	var r SellRequest
	if len(b) < sellHeaderSize {
		return r, fmt.Errorf("short sell envelope")
	}
	r.Param = binary.LittleEndian.Uint32(b)
	r.NPC = binary.LittleEndian.Uint32(b[4:])
	n := int(b[8])
	if n == 0 || n > 64 {
		return r, fmt.Errorf("unsupported sell batch size %d", n)
	}
	size := sellHeaderSize + n*sellEntrySize
	if len(b) < size || len(b) > size+8 {
		return r, fmt.Errorf("unsupported sell envelope of %d bytes for %d rows", len(b), n)
	}
	for _, v := range b[size:] {
		if v != 0 {
			return r, fmt.Errorf("unknown sell envelope padding")
		}
	}
	seen := map[uint32]bool{}
	for i := 0; i < n; i++ {
		o := sellHeaderSize + i*sellEntrySize
		e := SellEntry{Space: b[o], Slot: binary.LittleEndian.Uint16(b[o+1:]), Count: binary.LittleEndian.Uint32(b[o+3:])}
		check := binary.LittleEndian.Uint32(b[o+7:])
		base := (uint32(e.Slot) + e.Count + uint32(e.Space)) * 2
		if check != base && check != base+1 {
			return r, fmt.Errorf("sell row %d failed the client checksum", i)
		}
		if e.Count == 0 {
			return r, fmt.Errorf("sell row %d has no quantity", i)
		}
		key := uint32(e.Space)<<16 | uint32(e.Slot)
		if seen[key] {
			return r, fmt.Errorf("sell row %d repeats a slot", i)
		}
		seen[key] = true
		r.Entries = append(r.Entries, e)
	}
	return r, nil
}

// SoldItem 是一条真正成交的记录,用于回包与取证事件。
type SoldItem struct {
	Space     byte
	Slot      uint16
	Quantity  uint32
	Template  uint32
	Unit      uint32
	Stackable bool
}

// SellItems 按存档实际持有的物品成交:单价由调用方从当前 PVF 取,数量、模板号和
// 是否存在全部以存档为准,客户端给的编号只用来定位格子。整批在一个事务里完成,
// 任何一条不合法就整批拒绝(拒绝应答同样会解开客户端的 SELL_ITEM 包锁)。
func (s *Store) SellItems(ctx context.Context, role int64, r SellRequest, unit func(uint32) (uint32, error)) ([]SoldItem, uint32, error) {
	if len(r.Entries) == 0 {
		return nil, 0, fmt.Errorf("empty sell request")
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return nil, 0, e
	}
	defer tx.Rollback()
	var sold []SoldItem
	var credit uint64
	for _, entry := range r.Entries {
		// 本版本只受理主背包(空间 0)。已穿戴(空间 3)与其它空间还没有取证过
		// 出售语义,拒绝而不是猜。
		if entry.Space != 0 {
			return nil, 0, fmt.Errorf("unverified sell space %d", entry.Space)
		}
		var id int64
		var template uint32
		row := SoldItem{Space: entry.Space, Slot: entry.Slot, Quantity: entry.Count}
		e = tx.QueryRowContext(ctx, "SELECT id,template FROM items WHERE character_id=? AND space=0 AND slot=?", role, entry.Slot).Scan(&id, &template)
		switch {
		case e == nil:
			if entry.Count != 1 {
				return nil, 0, fmt.Errorf("equipment slot %d cannot sell %d units", entry.Slot, entry.Count)
			}
		case e == sql.ErrNoRows:
			var stored uint32
			if e = tx.QueryRowContext(ctx, "SELECT template,quantity FROM stackable_items WHERE character_id=? AND slot=?", role, entry.Slot).Scan(&template, &stored); e == sql.ErrNoRows {
				return nil, 0, fmt.Errorf("sell slot %d holds no stored item", entry.Slot)
			} else if e != nil {
				return nil, 0, e
			}
			if stored < entry.Count {
				return nil, 0, fmt.Errorf("sell slot %d holds %d of %d units", entry.Slot, stored, entry.Count)
			}
			row.Stackable = true
		default:
			return nil, 0, e
		}
		if template == 0 {
			return nil, 0, fmt.Errorf("sell slot %d has no source template", entry.Slot)
		}
		price, e := unit(template)
		if e != nil {
			return nil, 0, e
		}
		row.Template, row.Unit = template, price
		credit += uint64(price) * uint64(entry.Count)
		if row.Stackable {
			if _, e = tx.ExecContext(ctx, "UPDATE stackable_items SET quantity=quantity-? WHERE character_id=? AND slot=? AND quantity>=?", entry.Count, role, entry.Slot, entry.Count); e != nil {
				return nil, 0, e
			}
			if _, e = tx.ExecContext(ctx, "DELETE FROM stackable_items WHERE character_id=? AND slot=? AND quantity<=0", role, entry.Slot); e != nil {
				return nil, 0, e
			}
		} else {
			if _, e = tx.ExecContext(ctx, "DELETE FROM item_random_options WHERE item_id=?", id); e != nil {
				return nil, 0, e
			}
			res, e := tx.ExecContext(ctx, "DELETE FROM items WHERE id=? AND character_id=?", id, role)
			if e != nil {
				return nil, 0, e
			}
			n, e := res.RowsAffected()
			if e != nil {
				return nil, 0, e
			}
			if n != 1 {
				return nil, 0, fmt.Errorf("sell slot %d did not remove exactly one row", entry.Slot)
			}
		}
		sold = append(sold, row)
	}
	var balance uint64
	if _, e = tx.ExecContext(ctx, "INSERT OR IGNORE INTO wallets(character_id,gold) VALUES(?,0)", role); e != nil {
		return nil, 0, e
	}
	if e = tx.QueryRowContext(ctx, "SELECT gold FROM wallets WHERE character_id=?", role).Scan(&balance); e != nil {
		return nil, 0, e
	}
	// 客户端 MultiSellItemWindow::onClickSellBtn 0x146ba16eb 自己按 400000000
	// 拦总价,超过这个数它根本不会发包;服务端同样不接受越界的余额。
	if credit > 400000000 || balance+credit > uint64(^uint32(0)) {
		return nil, 0, fmt.Errorf("sell credit overflows the wallet")
	}
	if _, e = tx.ExecContext(ctx, "UPDATE wallets SET gold=gold+? WHERE character_id=?", credit, role); e != nil {
		return nil, 0, e
	}
	if e = tx.QueryRowContext(ctx, "SELECT gold FROM wallets WHERE character_id=?", role).Scan(&balance); e != nil {
		return nil, 0, e
	}
	return sold, uint32(balance), tx.Commit()
}
