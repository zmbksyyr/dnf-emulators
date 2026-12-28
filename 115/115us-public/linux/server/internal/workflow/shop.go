package workflow

import (
	"context"
	"dfolan/internal/catalog"
	"dfolan/internal/crystal"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"encoding/json"
	"fmt"
	"strconv"
	"strings"
	"sync/atomic"
	"time"
)

// ShopService settles NPC purchases and sales using inventory rules.
type ShopService struct {
	inventory.ShopService
	Store *database.Store
	// Economy 提供 shop_grant_tracked 白名单；为 nil 时不登记商店来源额度。
	Economy *catalog.ActivityEconomy
}

// recordShopGrant 在购买事务内登记本次购入的装备容器件数。
//
// 商店在售的装备容器是可堆叠道具，装备要到开箱时才落地，购买事务里没有装备实例
// 可以打 source_shop；因此用 shop_grant_ledger 记「买了几个容器」，开箱时按
// remaining>0 消费并把内容物标记为商店来源。登记与限购、背包变更同事务：
// 任一步失败整体回滚，不会出现「扣了限购却没登记」或「登记了却没买到货」。
func (s *ShopService) recordShopGrant(ctx context.Context, tx *database.Tx, template, count uint32) error {
	if s.Economy == nil || !s.Economy.TrackedGrant(template) {
		return nil
	}
	return tx.AddShopGrant(ctx, template, count)
}

// shopEventSeq 是进程内的请求计数，只用于让事件键可读。
//
// 幂等键**必须**带时间戳：单靠这个自增计数，进程重启后它会归零并与重启前的
// 事件撞键。实机 2026-09-23（test-jh）就是这么复现的：23:57 买过一次
// 10417798（键 buy:10417798:1:1），00:09 重启服务端后 00:11 再买同一个盒子，
// 自增又给到 1 → 键完全相同 → CommitCharacterEvent 判定"已处理过"，于是不发货、
// 不改存档，却仍然回了成功 ack（用的是旧 receipt 里的 slot 66），客户端凭空画出
// 一个服务端并不存在的盒子，右键时被服务端如实拒绝（客户端显示「库存已满」）。
var shopEventSeq uint64
var shopBootStamp = time.Now().UnixNano()

func shopEventKey(op string, seq uint64, fields ...uint32) string {
	return shopEventKeyAt(shopBootStamp, op, seq, fields...)
}

func shopEventKeyAt(boot int64, op string, seq uint64, fields ...uint32) string {
	var sb strings.Builder
	sb.WriteString(op)
	for _, f := range fields {
		sb.WriteByte(':')
		sb.WriteString(strconv.FormatUint(uint64(f), 10))
	}
	sb.WriteByte(':')
	sb.WriteString(strconv.FormatInt(boot, 10))
	sb.WriteByte('-')
	sb.WriteString(strconv.FormatUint(seq, 10))
	return sb.String()
}

// checkShopLimit 在**事务内**校验限购并记录本次购买。
//
// 规则来源按优先级：activity-economy.json 的 limits（账号维度，P2 唯一推荐
// 入口）→ PVF 原生 .stk 的 purchase_limit（purchase_limit_mode 仍为 disabled，
// 仅在导出器将来填充 LimitCount 后生效）。
//
//   - scope：account ⇒ 按账号累计（跨角色共享）；其余按角色。
//   - period：weekly/monthly/permanent ⇒ 复用 account_shop_limits（账号维度，
//     周期键分别取 crystal.WeekKey / crystal.MonthKey / 固定 all）；daily、
//     accumulate、version、空 ⇒ 沿用 shop_purchases 的旧计数。
//   - 达上限 ⇒ **拒绝**本次购买（不回退到另一种支付方式，回退等于扣错东西）；
//   - 不限购（Limited=false）⇒ 直接放行，不写流水。
//
// 校验与记录都必须与背包变更在同一个事务里：否则会出现「货到手但次数没记」，
// 或重发请求重复计数（重发的同 key 请求走幂等回执，不会重跑 apply）。
// account_shop_limits 的扣减是条件 UPDATE：RowsAffected==1 才算命中，失败时
// 返回错误让整笔购买回滚，不会出现「钱扣了东西没给」或「东西给了额度没扣」。
func (s *ShopService) checkShopLimit(ctx context.Context, tx *database.Tx, shopID, template, count uint32) error {
	if count == 0 {
		count = 1
	}
	if s.Economy != nil {
		if period, limit, ok := s.Economy.Limit(shopID, template); ok {
			return s.claimAccountShopLimit(ctx, tx, shopID, template, count, period, limit, "config")
		}
	}
	scope, period, limit, limited := s.ItemShops.PurchaseLimit(shopID, template)
	if !limited {
		return nil
	}
	switch period {
	case catalog.ShopPeriodWeekly, catalog.ShopPeriodMonthly, catalog.ShopPeriodPermanent:
		return s.claimAccountShopLimit(ctx, tx, shopID, template, count, period, limit, scope)
	}
	// 旧口径（daily/accumulate/version/空）保持 shop_purchases 计数，避免改变
	// 未纳入本次限购改造的商品行为。
	kind := database.ShopPurchaseScope(scope)
	if kind != database.ShopScopeAccount {
		kind = database.ShopScopeCharacter
	}
	used, e := tx.CountShopPurchases(ctx, kind, shopID, template, database.PeriodStart(period, time.Now()))
	if e != nil {
		return e
	}
	if uint32(used) >= limit {
		return fmt.Errorf("shop %d template %d reached its purchase limit (%d/%d, %s %s)",
			shopID, template, used, limit, scope, period)
	}
	return tx.RecordShopPurchase(ctx, shopID, template)
}

func (s *ShopService) claimAccountShopLimit(ctx context.Context, tx *database.Tx, shopID, template, count uint32, period string, limit uint32, source string) error {
	periodType, periodKey, ok := shopLimitPeriod(period, time.Now())
	if !ok {
		return fmt.Errorf("shop %d template %d has unsupported limit period %q", shopID, template, period)
	}
	bought, hit, err := tx.ClaimAccountShopLimit(ctx, shopID, template, periodType, periodKey, count, limit)
	if err != nil {
		return err
	}
	if !hit {
		return fmt.Errorf("shop %d template %d reached its %s purchase limit (%d/%d, %s)",
			shopID, template, period, bought+count, limit, source)
	}
	return nil
}

// shopLimitPeriod 把配置里的周期名翻译成 account_shop_limits 的 period_type 与
// 周期键。周/月键复用 crystal 包的 UTC+8 口径；永久使用固定键。
func shopLimitPeriod(period string, now time.Time) (int, string, bool) {
	switch period {
	case catalog.ShopPeriodWeekly:
		return database.ShopLimitPeriodWeekly, crystal.WeekKey(now), true
	case catalog.ShopPeriodMonthly:
		return database.ShopLimitPeriodMonthly, crystal.MonthKey(now), true
	case catalog.ShopPeriodPermanent:
		return database.ShopLimitPeriodPermanent, database.ShopLimitPermanentKey, true
	}
	return 0, "", false
}

func (s *ShopService) Buy(ctx context.Context, role database.Character, r protocol.BuyItemRequest) (database.Character, inventory.BuyReceipt, bool, error) {
	var out inventory.BuyReceipt
	fail := func(e error) (database.Character, inventory.BuyReceipt, bool, error) {
		return role, out, false, e
	}
	if err := s.ValidateBuy(InventoryRole(role), r); err != nil {
		return fail(err)
	}
	seq := atomic.AddUint64(&shopEventSeq, 1)
	key := shopEventKey("buy", seq, r.Template, r.Count)
	// 商店的支付方式有两个「材料」来源：
	//   1. .shp 里店主写死的 [need material]（如奥德赛商店要银币）；
	//   2. ★ 物品脚本自带的 [need material] —— 商店表 .shp **没有价格字段**，
	//      所以用材料交换的商品，材料成本只写在物品脚本里（3242=1000×3037 等）。
	// 两者都没有才走金币价；金币价缺 [price] 时按物品基础价值 [value] 兜底
	// （价格表里 Sell=[value]/5，故用 Sell*5），再没有就是 0。
	// CMD21 的 p[8]/p[12] 都是 npc-like id，**哪个是商店取决于客户端从哪个 NPC 打开界面**
	// （2026-09-29 作者侧 42/42 样本实证，见 catalog.ItemShops.ResolveShop）：
	//   p8=100000694（场景物·圣诞树） p12=100001774（装备之力魔法书） -> 商店是 p12
	//   p8=100001019（奥德赛商店）      p12=100003035             -> 商店是 p8
	// 两个候选都不在商店表里时退回 NpcID，保持历史行为。
	plan, err := s.QuoteBuy(r)
	if err != nil {
		return fail(err)
	}
	shopID, mats := plan.ShopID, plan.Materials
	var saved database.Character
	var applied bool
	if len(mats) > 0 {
		// ★ 材料支付：把「扣账号材料」与「改角色存档」放进**同一事务**
		// （CommitAccountMaterialEvent）。账号材料仓库（space 35）里存着 3033..3037 等
		// 共享晶块，它们平时不在角色背包里；旧路径只查背包 → 「背包里有晶块，商店却说 have 0」。
		var e error
		saved, _, applied, e = s.Store.CommitAccountMaterialEventTx(ctx, role.AccountID, role.ID,
			s.Catalog.Source.SaveIdentity(), key, s.EventModel,
			func(tx *database.Tx, current database.Character, rawCounts json.RawMessage) (json.RawMessage, json.RawMessage, error) {
				if e := s.checkShopLimit(ctx, tx, shopID, r.Template, r.Count); e != nil {
					return nil, nil, e
				}
				var next, counts json.RawMessage
				e := tx.WithShopVaults(ctx, func(vaults inventory.ShopVaults) (inventory.ShopVaults, error) {
					var updated inventory.ShopVaults
					var err error
					next, counts, updated, out, err = s.ApplyBuyMaterialsWithVaults(InventoryRole(current), rawCounts, vaults, r, plan, seq)
					return updated, err
				})
				if e != nil {
					return nil, nil, e
				}
				if e = s.recordShopGrant(ctx, tx, r.Template, r.Count); e != nil {
					return nil, nil, e
				}
				return next, counts, nil
			})
		if e != nil {
			return fail(e)
		}
		if applied && (out.Source != s.Catalog.Source.SaveIdentity() || out.Template != r.Template || out.Count != r.Count) {
			return fail(fmt.Errorf("buy receipt conflict"))
		}
	} else {
		var e error
		saved, applied, e = s.Store.CommitCharacterEventTx(ctx, role.AccountID, role.ID,
			s.Catalog.Source.SaveIdentity(), key, s.EventModel,
			func(tx *database.Tx, current database.Character) (json.RawMessage, json.RawMessage, error) {
				if e := s.checkShopLimit(ctx, tx, shopID, r.Template, r.Count); e != nil {
					return nil, nil, e
				}
				next, receipt, e := s.ApplyBuyGold(InventoryRole(current), r, plan, seq)
				if e != nil {
					return nil, nil, e
				}
				if e = s.recordShopGrant(ctx, tx, r.Template, r.Count); e != nil {
					return nil, nil, e
				}
				out = receipt
				encoded, e := json.Marshal(receipt)
				return next, encoded, e
			})
		if e != nil {
			return fail(e)
		}
		receipt, e := s.Store.CharacterEventReceipt(ctx, role.AccountID, role.ID, key)
		if e != nil {
			return fail(e)
		}
		if e = json.Unmarshal(receipt, &out); e != nil {
			return fail(e)
		}
		if out.Source != s.Catalog.Source.SaveIdentity() || out.Template != r.Template || out.Count != r.Count {
			return fail(fmt.Errorf("buy receipt conflict"))
		}
	}
	saved.WireID = role.WireID
	return saved, out, applied, nil
}

func (s *ShopService) Sell(ctx context.Context, role database.Character, r protocol.SellItemRequest) (database.Character, inventory.SellReceipt, bool, error) {
	var out inventory.SellReceipt
	fail := func(e error) (database.Character, inventory.SellReceipt, bool, error) {
		return role, out, false, e
	}
	if err := s.ValidateSell(InventoryRole(role), r); err != nil {
		return fail(err)
	}
	seq := atomic.AddUint64(&shopEventSeq, 1)
	key := shopEventKey("sell", seq, uint32(len(r.Rows)), uint32(r.Rows[0].Slot), uint32(r.Rows[len(r.Rows)-1].Slot))

	saved, applied, e := s.Store.CommitCharacterEvent(ctx, role.AccountID, role.ID,
		s.Catalog.Source.SaveIdentity(), key, s.EventModel,
		func(current database.Character) (json.RawMessage, json.RawMessage, error) {
			next, receipt, e := s.ApplySell(InventoryRole(current), r, seq)
			if e != nil {
				return nil, nil, e
			}
			out = receipt
			encoded, e := json.Marshal(receipt)
			return next, encoded, e
		})
	if e != nil {
		return fail(e)
	}
	receipt, e := s.Store.CharacterEventReceipt(ctx, role.AccountID, role.ID, key)
	if e != nil {
		return fail(e)
	}
	if e = json.Unmarshal(receipt, &out); e != nil {
		return fail(e)
	}
	if out.Source != s.Catalog.Source.SaveIdentity() || len(out.Rows) != len(r.Rows) {
		return fail(fmt.Errorf("sell receipt conflict"))
	}
	saved.WireID = role.WireID
	return saved, out, applied, nil
}
