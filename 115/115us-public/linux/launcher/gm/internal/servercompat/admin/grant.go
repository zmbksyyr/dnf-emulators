// Package admin implements operator hand-outs: cera top-ups, gold and items.
//
// These are server-side actions with no client command behind them, so they
// need no recovered protocol. What they do need is every guarantee the ordinary
// reward paths already have: one transaction, an idempotency key, an audit row,
// and strict account ownership. A hand-out also never invents an item — every
// template must exist in the imported source and be acceptable to the very
// same bag code the game itself uses.
package admin

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"dfolauncher/gm/internal/servercompat/inventory"
	"dfolauncher/gm/internal/servercompat/storage"
	"encoding/json"
	"fmt"
)

type Service struct {
	Store    *storage.Store
	Awarder  *inventory.Awarder
	Operator string
}

type Receipt struct {
	Grant     string                           `json:"grant"`
	Cera      uint64                           `json:"cera_balance,omitempty"`
	Gold      uint32                           `json:"gold_added,omitempty"`
	GoldAfter uint32                           `json:"gold_after,omitempty"`
	Items     []inventory.AwardReceipt         `json:"items,omitempty"`
	Materials []inventory.AccountMaterialDelta `json:"materials,omitempty"`
	MailIDs   []int64                          `json:"mail_ids,omitempty"`
}

// Apply hands out one grant. Gold uses the bag's own currency path and items
// the shared awarder, so a full bag refuses the whole grant instead of
// silently dropping part of it.
func (s *Service) Apply(ctx context.Context, g storage.Grant) (Receipt, bool, error) {
	var out Receipt
	if s == nil || s.Store == nil {
		return out, false, fmt.Errorf("grant service is not configured")
	}
	if g.Operator == "" {
		g.Operator = s.Operator
	}
	if (g.Gold != 0 || len(g.Items) > 0) && s.Awarder == nil {
		return out, false, fmt.Errorf("gold and item grants need the source item catalog")
	}
	for _, it := range g.Items {
		if it.Template == 0 || it.Amount == 0 {
			return out, false, fmt.Errorf("an item grant needs a real template and amount")
		}
	}
	if g.Delivery == "mail" {
		return s.applyMail(ctx, g)
	}
	if g.Delivery != "" {
		return out, false, fmt.Errorf("不支持的 GM 发放方式")
	}
	result, e := s.Store.ApplyManagedGrant(ctx, g, func(tx dbx.Tx, current storage.Character) (json.RawMessage, json.RawMessage, error) {
		state := current.State
		r := Receipt{Grant: g.ID}
		var materials *inventory.AccountMaterials
		if g.Gold != 0 {
			b, err := inventory.ReadBag(state)
			if err != nil {
				return nil, nil, err
			}
			// Identity zero is the wallet, the same path a gold drop uses.
			b, _, err = b.Add(s.Awarder.Catalog, s.Awarder.Rules, 0, g.Gold)
			if err != nil {
				return nil, nil, err
			}
			if state, err = inventory.SaveBag(state, b); err != nil {
				return nil, nil, err
			}
			r.Gold, r.GoldAfter = g.Gold, b.Gold
		}
		for _, it := range g.Items {
			if _, shared := inventory.AccountMaterialSlot(it.Template); shared {
				if s.Awarder.Catalog.Source.Checksum != s.Awarder.Rules.Source || s.Awarder.Catalog.Items[it.Template].Kind != "stackable" {
					return nil, nil, fmt.Errorf("账号材料 %d 缺少有效物品定义", it.Template)
				}
				// 与角色、点券及审计共用事务；锁住账号仓库后再追加，避免并发覆盖。
				if materials == nil {
					// counts 是 JSON 列（SQLite 侧 BLOB），初始化语句两个引擎逐字可用
					// （服务端 inventory.sql 的 InitializeAccountMaterials）。
					if _, err := tx.Exec(ctx, dbx.Portable(`INSERT INTO account_material_storage(account_id) VALUES($1) ON CONFLICT DO NOTHING`).
						Op("初始化账号晶体仓库"), g.AccountID); err != nil {
						return nil, nil, err
					}
					var raw json.RawMessage
					// 锁查询：SQLite 没有行锁，写事务由 DSN 的 _txlock=immediate 串行化
					// （BEGIN IMMEDIATE），所以 SQLite 分支删掉 FOR UPDATE，谓词与投影不变
					// （服务端 inventory.sql 的 LockAccountMaterials）。
					if err := tx.QueryRow(ctx, dbx.PGOnly("锁定账号晶体仓库").Lite(`SELECT counts FROM account_material_storage WHERE account_id=?1`), g.AccountID).Scan(&raw); err != nil {
						return nil, nil, err
					}
					m, err := inventory.ReadAccountMaterials(raw)
					if err != nil {
						return nil, nil, err
					}
					materials = &m
				}
				updated, slot, err := materials.Add(it.Template, it.Amount)
				if err != nil {
					return nil, nil, fmt.Errorf("账号材料 %d：%w", it.Template, err)
				}
				*materials = updated
				r.Materials = append(r.Materials, inventory.AccountMaterialDelta{Slot: slot, Template: it.Template, Amount: it.Amount})
				continue
			}
			updated, award, err := s.Awarder.Grant(state, it.Template, it.Amount)
			if err != nil {
				return nil, nil, fmt.Errorf("item %d: %w", it.Template, err)
			}
			state = updated
			r.Items = append(r.Items, award)
		}
		if materials != nil {
			raw, err := materials.Save()
			if err != nil {
				return nil, nil, err
			}
			// updated_at 是 TIMESTAMP 列：SQLite 侧存整数微秒，而 now() 在 SQLite 上不存在
			// （会报 no such function）。表达式照抄服务端 inventory.sql 的 SaveAccountMaterials。
			if _, err = tx.Exec(ctx, dbx.PGOnly("保存账号晶体仓库").Lite(`UPDATE account_material_storage SET counts=?2,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) WHERE account_id=?1`), g.AccountID, raw); err != nil {
				return nil, nil, err
			}
		}
		receipt, err := json.Marshal(r)
		return state, receipt, err
	})
	if e != nil {
		return out, false, e
	}
	if len(result.Receipt) > 0 {
		if e = json.Unmarshal(result.Receipt, &out); e != nil {
			return out, result.Applied, e
		}
	}
	out.Grant, out.Cera = g.ID, result.Cera
	return out, result.Applied, nil
}

// applyMail 使用发奖目录生成真实实例，再交给现有邮箱领取路径入包。
// 邮件和审计在同一事务内落账；角色背包内容保持原样。
func (s *Service) applyMail(ctx context.Context, g storage.Grant) (Receipt, bool, error) {
	if g.Cera != 0 {
		return Receipt{}, false, fmt.Errorf("普通邮件发放不能调整点券")
	}
	return s.applyMailTransaction(ctx, g, nil)
}

// ApplyMailPurchase is the narrowly scoped storefront transaction: one debit,
// all attachments and the idempotent receipt commit together, without touching
// the online character's in-memory inventory.
func (s *Service) ApplyMailPurchase(ctx context.Context, g storage.Grant, checks ...func(dbx.Tx, storage.Character) error) (Receipt, bool, error) {
	if s == nil || s.Store == nil || s.Awarder == nil || g.Cera > 0 || g.Cera < -1000000000 || g.Delivery != "mail" {
		return Receipt{}, false, fmt.Errorf("时装购买参数无效")
	}
	return s.applyMailTransaction(ctx, g, checks)
}

func (s *Service) applyMailTransaction(ctx context.Context, g storage.Grant, checks []func(dbx.Tx, storage.Character) error) (Receipt, bool, error) {
	var out Receipt
	if g.Character <= 0 || g.Gold != 0 || len(g.Items) == 0 {
		return out, false, fmt.Errorf("邮件发放只能包含指定角色的物品")
	}
	groups := [][]storage.MailAsset{}
	pending := []storage.MailAsset{}
	state := json.RawMessage(`{}`)
	flush := func() {
		if len(pending) == 0 {
			return
		}
		groups = append(groups, pending)
		pending = []storage.MailAsset{}
		state = json.RawMessage(`{}`)
	}
	addItem := func(item inventory.MailItem) error {
		if _, err := item.Row(); err != nil {
			return err
		}
		if _, err := (inventory.Bag{Version: "ordinary-bag-v1"}).AddMailItem(s.Awarder.Catalog, s.Awarder.Rules, s.Awarder.Equipment, item); err != nil {
			return err
		}
		encoded, err := json.Marshal(item)
		if err != nil {
			return err
		}
		pending = append(pending, storage.MailAsset{Item: encoded})
		return nil
	}
	seen := map[uint32]bool{}
	assetCount := uint64(0)
	for _, grant := range g.Items {
		if grant.Template < 2 || seen[grant.Template] {
			return out, false, fmt.Errorf("邮件物品 ID 无效或重复：%d", grant.Template)
		}
		seen[grant.Template] = true
		stackable := s.Awarder.Catalog.Items[grant.Template].Kind == "stackable"
		need := uint64(grant.Amount)
		if stackable {
			need = 1
		}
		assetCount += need
		if assetCount > 255 {
			return out, false, fmt.Errorf("单次邮件发放最多 255 件附件")
		}
		if stackable {
			if len(pending) == 10 {
				flush()
			}
			updated, _, err := s.Awarder.Grant(state, grant.Template, grant.Amount)
			if err != nil {
				return out, false, fmt.Errorf("物品 %d：%w", grant.Template, err)
			}
			bag, err := inventory.ReadBag(updated)
			if err != nil {
				return out, false, err
			}
			found := false
			for _, row := range bag.Items {
				if row.Template == grant.Template {
					item := inventory.MailItem{Stack: &row}
					if err = addItem(item); err != nil {
						return out, false, fmt.Errorf("物品 %d：%w", grant.Template, err)
					}
					found = true
					break
				}
			}
			if !found {
				return out, false, fmt.Errorf("物品 %d 无法作为普通邮件附件", grant.Template)
			}
			state = updated
			continue
		}
		remaining := grant.Amount
		for remaining > 0 {
			if len(pending) == 10 {
				flush()
			}
			count := min(remaining, uint32(10-len(pending)))
			before, err := inventory.ReadBag(state)
			if err != nil {
				return out, false, err
			}
			updated, _, err := s.Awarder.Grant(state, grant.Template, count)
			if err != nil {
				return out, false, fmt.Errorf("装备 %d：%w", grant.Template, err)
			}
			after, err := inventory.ReadBag(updated)
			if err != nil {
				return out, false, err
			}
			rows := after.Equipment[len(before.Equipment):]
			space := byte(0)
			if len(rows) == 0 && len(after.Special[1])-len(before.Special[1]) == int(count) {
				space = 1
				rows = after.Special[1][len(before.Special[1]):]
			}
			if len(rows) != int(count) {
				return out, false, fmt.Errorf("物品 %d 的邮件附件类型尚未支持", grant.Template)
			}
			for _, row := range rows {
				item := inventory.MailItem{Equipment: &row, Space: space}
				if err = addItem(item); err != nil {
					return out, false, fmt.Errorf("装备 %d：%w", grant.Template, err)
				}
			}
			state = updated
			remaining -= count
		}
	}
	flush()
	result, err := s.Store.ApplyManagedGrant(ctx, g, func(tx dbx.Tx, role storage.Character) (json.RawMessage, json.RawMessage, error) {
		for _, check := range checks {
			if err := check(tx, role); err != nil {
				return nil, nil, err
			}
		}
		sender, body := "GM", "GM 发放物品，请领取附件。"
		if g.Operator == "player-wardrobe" {
			sender, body = "时装工坊", "你选购的时装搭配已送达，请领取附件。"
		}
		ids, err := s.Store.InsertGMMails(ctx, tx, role.ID, sender, body, groups)
		if err != nil {
			return nil, nil, err
		}
		receipt, err := json.Marshal(Receipt{Grant: g.ID, MailIDs: ids})
		return nil, receipt, err
	})
	if err != nil {
		return out, false, err
	}
	if len(result.Receipt) != 0 {
		if err = json.Unmarshal(result.Receipt, &out); err != nil {
			return out, result.Applied, err
		}
	}
	out.Grant, out.Cera = g.ID, result.Cera
	return out, result.Applied, nil
}
