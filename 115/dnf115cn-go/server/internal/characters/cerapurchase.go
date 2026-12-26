package characters

import (
	"context"
	"database/sql"
	"encoding/binary"
	"fmt"
)

// CeraPurchaseItem 是商城购买请求里的一条:商品号与客户端给的属性值。
type CeraPurchaseItem struct {
	CommodityID    uint32
	AttributeValue byte
}

// CeraPurchase 是 CMD64(ENUM_CMDPACKET_BUY_CERASHOP_ITEM)的请求。
//
// 取证(2026-09-16 实测捕获 runtime/diagnostic-v78-20260916-200115/game-...-request-65-id-64.bin,
// 用户真实点击购买产生,明文 64 字节):头 4 字节 = `[2]` 条目数(0 当 1)、`[4]` 支付方式
// (0 = 点券,与 90CN 的 `currentCeraShopPaymentModeCera = 0` 一致);其后每条 15 字节,
// 条目内 `+1` 是属性值、`+3` 起是 u32 商品号。本次捕获:条目数 1、方式 0、
// 商品号 106976(= (r)cerashop.etc 的 [season package] 行 → 物品 490720175、Cera 价 2280)。
//
// 尾部多余字节是客户端固定缓冲的残留(条目数决定读几条),不参与解析;支付方式只受理
// 实测过的 0(点券),其它值如实拒绝,不猜。
type CeraPurchase struct {
	PaymentMode byte
	Items       []CeraPurchaseItem
}

func DecodeCeraPurchase(b []byte) (CeraPurchase, error) {
	var out CeraPurchase
	const header, stride = 4, 15
	if len(b) < header+stride {
		return out, fmt.Errorf("cera purchase request is %d bytes, want at least %d", len(b), header+stride)
	}
	count := int(b[2])
	if count == 0 {
		count = 1
	}
	if count < 1 || count > 64 || len(b) < header+count*stride {
		return out, fmt.Errorf("cera purchase declares %d rows which do not fit %d bytes", count, len(b))
	}
	out.PaymentMode = b[4]
	for index := 0; index < count; index++ {
		at := header + index*stride
		commodity := binary.LittleEndian.Uint32(b[at+3 : at+7])
		if commodity == 0 {
			return out, fmt.Errorf("cera purchase row %d has no commodity", index)
		}
		out.Items = append(out.Items, CeraPurchaseItem{CommodityID: commodity, AttributeValue: b[at+1]})
	}
	if out.PaymentMode != 0 {
		return out, fmt.Errorf("cera purchase payment mode %d is not sourced (only Cera is)", out.PaymentMode)
	}
	return out, nil
}

// openCeraWallet 只**只读探测**点券列在不在,不在就如实报错。
//
// 为什么不在请求路径里建列:2026-09-16 实测,请求路径里执行 `ALTER TABLE`(SQLite DDL)
// 会把整条会话卡死——客户端停在"正在购买,请稍候…",服务端日志在收到 CMD64 之后再无输出。
// 建列改由脚本完成(work/dnf-local-stage1/set_cera_v79.py,顺带把本地余额写进钱包表),
// 服务端只负责读与扣。
func (s *Store) openCeraWallet(ctx context.Context) error {
	var cera, seeded uint32
	// 用 QueryRow().Scan() 而不是 QueryContext():后者返回的 Rows 不关就会把连接占住,
	// 而本地库是单连接池——占住之后后续每个查询都永久阻塞(2026-09-16 实测:入口会话
	// 发完最后一个包就再无输出、购买卡在"正在购买,请稍候…",测试栈停在 database/sql
	// 等连接处)。QueryRow 会自己收尾。
	if e := s.db.QueryRowContext(ctx, "SELECT cera, cera_seeded FROM wallets LIMIT 1").Scan(&cera, &seeded); e != nil && e != sql.ErrNoRows {
		return fmt.Errorf("the wallet has no cera column: %w (本地建列与初值见 set_cera_v79.py)", e)
	}
	return nil
}

// EnsureCeraWallet 建好点券列,**只给初始化/测试用**:请求路径不许跑 DDL(见上面注释)。
func (s *Store) EnsureCeraWallet(ctx context.Context) error {
	for _, column := range []string{"cera", "cera_seeded"} {
		if _, e := s.db.ExecContext(ctx, "ALTER TABLE wallets ADD COLUMN "+column+" INTEGER NOT NULL DEFAULT 0"); e != nil {
			var probe uint32
			if e2 := s.db.QueryRowContext(ctx, "SELECT "+column+" FROM wallets LIMIT 1").Scan(&probe); e2 != nil && e2 != sql.ErrNoRows {
				return fmt.Errorf("cera wallet column %s: %w", column, e2)
			}
		}
	}
	return s.OpenAccountCera(ctx)
}

// Cera 读账号共用点券。initial只用于全新账号，旧角色余额必须显式迁移。
// 之后以数据库为准:买过东西的余额不会被下次启动的配置覆盖回去。
func (s *Store) Cera(ctx context.Context, role int64, initial uint32) (uint32, error) {
	if s.legacyCera {
		return s.legacyRoleCera(ctx, role, initial)
	}
	return s.accountCera(ctx, role, initial)
}

// PurchaseWithCera 在一个事务里完成"扣点券 + 把商品物品落进背包":余额不足、物品落不了页
// 都整笔回滚,不出现"扣了钱没拿到东西"。物品该进哪一页由调用方按当前 PVF 解析出来的
// catalog.Item 决定(可堆叠走 SlotMin/SlotMax,装备走 9-64)。
func (s *Store) PurchaseWithCera(ctx context.Context, role int64, price uint32, origin string, def ItemPlacement, count uint32) (uint32, Item, error) {
	var granted Item
	if e := s.openCeraWallet(ctx); e != nil {
		return 0, granted, e
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return 0, granted, e
	}
	defer tx.Rollback()
	var cera uint32
	account, e := s.ceraOwner(ctx, tx, role)
	if e != nil {
		return 0, granted, e
	}
	if e = tx.QueryRowContext(ctx, s.ceraReadSQL(), account).Scan(&cera); e != nil {
		return 0, granted, e
	}
	if cera < price {
		return 0, granted, fmt.Errorf("cera insufficient: have %d want %d", cera, price)
	}
	used, e := usedBagSlots(ctx, tx, role)
	if e != nil {
		return 0, granted, e
	}
	if def.Stackable {
		granted, e = placeStackable(ctx, tx, role, def.Template, count, def.StackLimit, def.SlotMin, def.SlotMax, used)
	} else if def.Avatar {
		granted, e = placeAvatar(ctx, tx, role, def.Template, origin)
	} else {
		granted, e = placeEquipment(ctx, tx, role, def.Template, def.Durability, origin, used)
	}
	if e != nil {
		return 0, granted, e
	}
	if _, e = tx.ExecContext(ctx, s.ceraWriteSQL(), cera-price, account); e != nil {
		return 0, granted, e
	}
	return cera - price, granted, tx.Commit()
}

// ItemPlacement 是"落位"需要的最小信息,由调用方按当前 PVF 解析后传入。
type ItemPlacement struct {
	Template   uint32
	Stackable  bool
	StackLimit uint32
	SlotMin    uint16
	SlotMax    uint16
	Durability uint16
	// Avatar 为真时落**装扮背包(空间 1)**:时装不在主背包里,不能按主背包的页码放。
	Avatar bool
}

// placeAvatar 把时装放进空间 1 的第一个空格。装扮背包的容量按当前客户端 300 格计
// (与主线背包同一份 item-space 表示),超了如实报错。占用情况自己查 space=1,不能用
// 主背包那份(space 0)的占用表——两边的格号空间是独立的。
func placeAvatar(ctx context.Context, tx *sql.Tx, role int64, template uint32, origin string) (Item, error) {
	const avatarSlots = 300
	out := Item{Template: template, Space: 1}
	used := map[uint32]bool{}
	rows, e := tx.QueryContext(ctx, "SELECT slot FROM items WHERE character_id=? AND space=1", role)
	if e != nil {
		return out, e
	}
	for rows.Next() {
		var slot uint32
		if e = rows.Scan(&slot); e != nil {
			rows.Close()
			return out, e
		}
		used[slot] = true
	}
	e = rows.Err()
	rows.Close()
	if e != nil {
		return out, e
	}
	for slot := uint32(0); slot < avatarSlots; slot++ {
		if used[slot] {
			continue
		}
		res, e := tx.ExecContext(ctx, "INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(?,1,?,?,0,?)", role, slot, template, origin)
		if e != nil {
			return out, e
		}
		id, e := res.LastInsertId()
		if e != nil {
			return out, e
		}
		out.ID = id
		out.Slot = uint16(slot)
		return out, nil
	}
	return out, fmt.Errorf("avatar inventory is full")
}

// SpendCera 在一个事务里扣点券并返回扣后余额;余额不足时不动任何东西。
func (s *Store) SpendCera(ctx context.Context, role int64, amount uint32) (uint32, error) {
	if e := s.openCeraWallet(ctx); e != nil {
		return 0, e
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return 0, e
	}
	defer tx.Rollback()
	var cera uint32
	account, e := s.ceraOwner(ctx, tx, role)
	if e != nil {
		return 0, e
	}
	if e = tx.QueryRowContext(ctx, s.ceraReadSQL(), account).Scan(&cera); e != nil {
		return 0, e
	}
	if cera < amount {
		return 0, fmt.Errorf("cera insufficient: have %d want %d", cera, amount)
	}
	after := cera - amount
	if _, e = tx.ExecContext(ctx, s.ceraWriteSQL(), after, account); e != nil {
		return 0, e
	}
	return after, tx.Commit()
}
