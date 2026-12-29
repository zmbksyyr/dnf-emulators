package characters

import (
	"context"
	"encoding/binary"
	"fmt"
)

// AdventureRegistration 是当前客户端"冒险图鉴 → 添加装备"发出的 CMD2139
// (ENUM_CMDPACKET_ADVENTURE_COLLECTION) 请求。
//
// 取证链(全部来自本机隔离客户端 55.9.19.0):
//   - 装备图鉴窗口事件处理器 141b55330 在 event==0xD 且命中登记按钮时调用发送器
//     1440d0710(mgr, edx=0, r8d=this[0x118], r9b=this[0x110], arg5=this[0x114]);
//   - 发送器 1440d0710 只写 26 字节 blob 的四个位置:
//     [0x0D]=edx(u32)、[0x11]=r8d(u32)、[0x15]=r9b(u8)、[0x16]=arg5(u32),
//     0x00..0x0C 是该帧的栈残留,不是字段,解析时必须忽略;
//   - 2026-09-16 v70 实测明文 26+6 字节,arg5=25,而角色 10 背包第 25 格正是任务
//     21650 奖励的装备 100261068,也就是任务 21651 `[int data]` 要求登记的那件;
//     2026-09-15 v67 同一路径 arg5=9,对应当时背包第 9 格。因此 arg5 是背包格号。
type AdventureRegistration struct {
	Mode  uint32
	Space uint32
	Kind  byte
	Slot  uint32
}

const currentAdventureRegisterSize = 0x1A

// DecodeAdventureRegistration 只解析发送器真正写入的字段;尾部是当前密码分组的
// 填充,必须为零,否则说明这不是本版本的登记请求。
func DecodeAdventureRegistration(b []byte) (AdventureRegistration, error) {
	var r AdventureRegistration
	if len(b) < currentAdventureRegisterSize || len(b) > currentAdventureRegisterSize+8 {
		return r, fmt.Errorf("unsupported adventure collection registration envelope")
	}
	for _, v := range b[currentAdventureRegisterSize:] {
		if v != 0 {
			return r, fmt.Errorf("unknown adventure collection registration padding")
		}
	}
	r.Mode = binary.LittleEndian.Uint32(b[0x0D:])
	r.Space = binary.LittleEndian.Uint32(b[0x11:])
	r.Kind = b[0x15]
	r.Slot = binary.LittleEndian.Uint32(b[0x16:])
	if r.Mode != 0 {
		return r, fmt.Errorf("unsupported adventure collection registration mode")
	}
	return r, nil
}

func (s *Store) OpenAdventureCollection(ctx context.Context) error {
	_, e := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS adventure_collection(
character_id INTEGER NOT NULL,
source TEXT NOT NULL,
space INTEGER NOT NULL,
kind INTEGER NOT NULL,
template INTEGER NOT NULL,
PRIMARY KEY(character_id,source,space,kind,template)
)`)
	return e
}

// RegisterAdventureCollectionItem 在一个事务里完成一次真实的登记:把该格装备从
// 主背包删除(确认框原文"录入的物品将从物品栏转移到图鉴,转移后该物品将消失"),
// 并把模板号写进登记表。登记的模板号只来自存档里该格位上确实存在的那件装备,
// 绝不按客户端给的编号臆造。
//
// 消耗语义的来龙去脉:
//   - v75/v76 按确认框原文删除装备,但当时服务端还发不出 NOTI1331,图鉴格位不亮、
//     成就仍是 (0/1),对玩家就是纯损失(2026-09-16 用户实测);
//   - v77 因此改回只记登记、不删装备,并用 restore_lost_belts_v77.py 归还了被误删的
//     两件(角色 9 格 21、角色 10 格 40);
//   - 2026-09-16 v78:NOTI1331(mode 1)+ NOTI2425(登记模板表)都已实现并经真机实测
//     点亮(用户确认格位点亮),所以这里恢复消耗语义。
//
// 幂等靠"装备本身在不在"来保证:第一次登记把该格装备删掉,第二次点同一格时
// 该格已经没有装备,请求会以"该格没有可登记的装备"被拒,不会重复扣。删除与写
// 登记在同一个事务里,要么都成,要么都不成;模板号与单件装备一一对应,不涉及
// 堆叠数量(装备固定数量 1)。
func (s *Store) RegisterAdventureCollectionItem(ctx context.Context, role int64, source string, r AdventureRegistration) (uint32, error) {
	if e := s.OpenAdventureCollection(ctx); e != nil {
		return 0, e
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return 0, e
	}
	defer tx.Rollback()
	var template uint32
	if e := tx.QueryRowContext(ctx, "SELECT template FROM items WHERE character_id=? AND space=0 AND slot=?", role, r.Slot).Scan(&template); e != nil {
		return 0, fmt.Errorf("adventure collection slot %d holds no stored item: %w", r.Slot, e)
	}
	if template == 0 {
		return 0, fmt.Errorf("adventure collection source template missing")
	}
	if _, e := tx.ExecContext(ctx, "DELETE FROM items WHERE character_id=? AND space=0 AND slot=?", role, r.Slot); e != nil {
		return 0, e
	}
	if _, e := tx.ExecContext(ctx, "INSERT OR IGNORE INTO adventure_collection(character_id,source,space,kind,template) VALUES(?,?,?,?,?)",
		role, source, r.Space, r.Kind, template); e != nil {
		return 0, e
	}
	return template, tx.Commit()
}

func (s *Store) AdventureRegistered(ctx context.Context, role int64, source string) (map[uint32]bool, error) {
	out := map[uint32]bool{}
	if e := s.OpenAdventureCollection(ctx); e != nil {
		return out, e
	}
	rows, e := s.db.QueryContext(ctx, "SELECT template FROM adventure_collection WHERE character_id=? AND source=?", role, source)
	if e != nil {
		return out, e
	}
	defer rows.Close()
	for rows.Next() {
		var template uint32
		if e = rows.Scan(&template); e != nil {
			return out, e
		}
		out[template] = true
	}
	return out, rows.Err()
}

// AdventureRegisteredTemplates 按登记顺序列出该角色当前 PVF 身份下的已登记模板号,
// 用于 NOTI1331 的 0x400 组 (模板号, 状态) 列表。登记表有主键去重,不会重复。
func (s *Store) AdventureRegisteredTemplates(ctx context.Context, role int64, source string) ([]uint32, error) {
	if e := s.OpenAdventureCollection(ctx); e != nil {
		return nil, e
	}
	rows, e := s.db.QueryContext(ctx, "SELECT template FROM adventure_collection WHERE character_id=? AND source=? ORDER BY rowid", role, source)
	if e != nil {
		return nil, e
	}
	defer rows.Close()
	var out []uint32
	for rows.Next() {
		var template uint32
		if e = rows.Scan(&template); e != nil {
			return nil, e
		}
		out = append(out, template)
	}
	return out, rows.Err()
}
