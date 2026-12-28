package storage

import (
	"context"
	"database/sql"
	"encoding/json"
	"strings"
	"testing"

	"dfolauncher/gm/internal/dbx"
)

// TestSQLiteCashPurchase 是商城下单这条写路径在 SQLite 档的验收门。
//
// 这条路径此前在 GM 里**一条 SQLite 语句都没有**（22 条 PGOnly 里占 20 条），
// 也就是整个功能在 SQLite 档下只会报「尚未实现」。这个用例把 20 条语句全部真跑一遍：
// 点券初始化/锁定/扣减、角色行锁定与存档写回、金库 1/金库 2/账号金库三条金库分支、
// 账号契约续期、商城订单的幂等闸门与回执、道具库存与领取标记。
//
// 为什么必须真跑：这些都是「扣钱 + 发货 + 存档」的 CAS 写，写错一条的代价是玩家存档。
// 夹具库用的是真实存档导出的 schema（testdata/sqlite-schema.sql），所以时间列是整数微秒、
// JSON 列是 BLOB —— 只靠编译通过看不出写错，只有执行到才能证明。
func TestSQLiteCashPurchase(t *testing.T) {
	store, path := sqliteStore(t)
	ctx := context.Background()

	raw, err := sql.Open("sqlite", dbx.SQLiteDSN(path, 5000))
	if err != nil {
		t.Fatalf("打开夹具库失败：%v", err)
	}
	defer raw.Close()

	// 角色的 config_version 就是订单的 source（total() 要求它是 32 字节十六进制串），
	// 所以先把夹具角色改成订单认得到的版本。
	source := strings.Repeat("ab", 32)
	if _, err = raw.Exec(`UPDATE characters SET config_version=? WHERE id=1`, source); err != nil {
		t.Fatalf("写角色配置版本失败：%v", err)
	}
	// 点券、金库 1（8 格）、账号金库（8 格）：按真实存档的形状先落下来。
	if _, err = raw.Exec(`INSERT INTO account_currency(account_id,cera) VALUES(1,1000)`); err != nil {
		t.Fatalf("写点券失败：%v", err)
	}
	if _, err = raw.Exec(`INSERT INTO character_vaults(character_id,slots,config_version) VALUES(1,8,?)`, source); err != nil {
		t.Fatalf("写金库 1 失败：%v", err)
	}
	if _, err = raw.Exec(`INSERT INTO account_vaults(account_id,slots) VALUES(1,8)`); err != nil {
		t.Fatalf("写账号金库失败：%v", err)
	}

	order := func(key string, price uint32) CashOrder {
		return CashOrder{Key: key, Account: 1, Character: 1, Source: source,
			Lines: []CashOrderLine{{Product: 1, Template: 3037, Quantity: 1, Units: 1, UnitPrice: price}}}
	}
	scalar := func(query string, args ...any) int64 {
		t.Helper()
		var n int64
		if err := raw.QueryRow(query, args...).Scan(&n); err != nil {
			t.Fatalf("读夹具失败（%s）：%v", query, err)
		}
		return n
	}

	// 1) 普通下单：初始化点券行 → 锁点券/角色 → 查订单摘要 → 写订单 → 扣点券
	//    → 写道具库存 → 写回执。8 条语句。
	first, applied, err := store.PurchaseCash(ctx, order("cash-order-0000001", 100))
	if err != nil {
		t.Fatalf("首次下单应成功：%v", err)
	}
	if !applied {
		t.Fatal("首次下单必须生效")
	}
	if first.Before != 1000 || first.After != 900 || first.Charged != 100 {
		t.Fatalf("点券凭据不对：%+v", first)
	}
	if cera, err := store.AccountCera(ctx, 1); err != nil || cera != 900 {
		t.Fatalf("扣款后余额应为 900：cera=%d err=%v", cera, err)
	}
	// 待领取道具走 JOIN（i.account_id 与 c.account_id 都是 ?1）。
	items, err := store.CashInventory(ctx, 1, 1)
	if err != nil {
		t.Fatalf("读取待领取商城道具失败：%v", err)
	}
	if len(items) != 1 || items[0].ID == 0 || items[0].Amount != 1 || items[0].Template != 3037 {
		t.Fatalf("刚下单的道具应在待领取里（且带 RETURNING 取回的 id）：%+v", items)
	}
	// 纯库存订单不自己领取：claimed_at 还是 NULL。
	if n := scalar(`SELECT count(*) FROM cash_inventory WHERE order_key='cash-order-0000001' AND claimed_at IS NOT NULL`); n != 0 {
		t.Fatalf("普通下单不该标记已领取，实际 %d 行", n)
	}
	// 回执列真的写成了可解析的 JSON（BLOB 列）。
	var saved []byte
	if err = raw.QueryRow(`SELECT receipt FROM cash_orders WHERE account_id=1 AND order_key='cash-order-0000001'`).Scan(&saved); err != nil {
		t.Fatalf("读回执失败：%v", err)
	}
	var stored CashReceipt
	if err = json.Unmarshal(saved, &stored); err != nil {
		t.Fatalf("回执不是有效 JSON：%v（原文 %s）", err, saved)
	}
	if stored.Order != "cash-order-0000001" || stored.After != 900 {
		t.Fatalf("回执内容不对：%+v", stored)
	}

	// 2) 重放同一订单号：不能再扣一次钱，原样退回凭据。
	replay, applied, err := store.PurchaseCash(ctx, order("cash-order-0000001", 100))
	if err != nil {
		t.Fatalf("重放应成功返回原凭据：%v", err)
	}
	if applied {
		t.Fatal("重放同一订单号不该再扣款")
	}
	if replay.Charged != 100 || replay.After != 900 || len(replay.Deliveries) != 1 {
		t.Fatalf("重放应原样退回凭据：%+v", replay)
	}
	if cera, _ := store.AccountCera(ctx, 1); cera != 900 {
		t.Fatalf("重放后余额应仍是 900，实际 %d", cera)
	}
	// 同一个订单号换了内容：CAS 必须拒绝。
	if _, _, err = store.PurchaseCash(ctx, order("cash-order-0000001", 200)); err == nil {
		t.Fatal("同一订单号换成不同请求必须被拒绝")
	}

	// 3) 走背包回调的订单：多出「保存角色存档」与「标记商城道具已领取」两条语句。
	bag, applied, err := store.PurchaseCashToBag(ctx, order("cash-order-0000002", 50), func(json.RawMessage) (json.RawMessage, error) {
		return json.RawMessage(`{"level":2}`), nil
	})
	if err != nil || !applied {
		t.Fatalf("走背包回调的下单应成功：applied=%v err=%v", applied, err)
	}
	if string(bag.CharacterState) != `{"level":2}` {
		t.Fatalf("凭据里的角色存档不对：%s", bag.CharacterState)
	}
	var state []byte
	if err = raw.QueryRow(`SELECT state FROM characters WHERE id=1`).Scan(&state); err != nil {
		t.Fatalf("读角色存档失败：%v", err)
	}
	if !strings.Contains(string(state), `"level":2`) {
		t.Fatalf("角色存档没有被写回：%s", state)
	}
	if n := scalar(`SELECT count(*) FROM cash_inventory WHERE order_key='cash-order-0000002' AND claimed_at IS NOT NULL`); n != 1 {
		t.Fatalf("自己投递的订单必须标记已领取，实际 %d 行", n)
	}
	// 上一单（未领取）仍在待领取里，本单已领取所以不在。
	items, err = store.CashInventory(ctx, 1, 1)
	if err != nil {
		t.Fatalf("再次读取待领取道具失败：%v", err)
	}
	if len(items) != 1 || items[0].ID == 0 {
		t.Fatalf("待领取列表应只剩第一单（第二单已自己领取）：%+v", items)
	}

	// 4) 账号契约：第一条走 ErrNoRows 分支，第二条走「已有到期时间」分支（续期）。
	premiumFirst, applied, err := store.PurchaseCashPremium(ctx, order("cash-order-0000003", 30), 7, 3600)
	if err != nil || !applied || len(premiumFirst.Premiums) != 1 {
		t.Fatalf("首次开通账号契约应成功：applied=%v premiums=%+v err=%v", applied, premiumFirst.Premiums, err)
	}
	if n := scalar(`SELECT end_time FROM account_premiums WHERE account_id=1 AND premium_type=7`); n != premiumFirst.Premiums[0].EndTime {
		t.Fatalf("契约到期时间没有写进表：表里 %d，凭据 %d", n, premiumFirst.Premiums[0].EndTime)
	}
	premiumSecond, applied, err := store.PurchaseCashPremium(ctx, order("cash-order-0000003b", 30), 7, 3600)
	if err != nil || !applied || len(premiumSecond.Premiums) != 1 {
		t.Fatalf("续期账号契约应成功：applied=%v premiums=%+v err=%v", applied, premiumSecond.Premiums, err)
	}
	if premiumSecond.Premiums[0].EndTime != premiumFirst.Premiums[0].EndTime+3600 {
		t.Fatalf("续期应在原到期时间上叠加：%d -> %d",
			premiumFirst.Premiums[0].EndTime, premiumSecond.Premiums[0].EndTime)
	}

	// 5) 金库 1 升级（VaultSpace=0）：锁金库 1、写回 slots。
	primary := order("cash-order-0000004", 200)
	receipt, applied, err := store.PurchaseCashVault(ctx, primary, func(v VaultState) (VaultState, error) {
		v.Slots += 8
		return v, nil
	})
	if err != nil || !applied {
		t.Fatalf("金库 1 升级应成功：applied=%v err=%v", applied, err)
	}
	if receipt.Vault == nil || receipt.Vault.Slots != 16 || receipt.VaultSpace != 0 {
		t.Fatalf("金库 1 升级凭据不对：%+v", receipt.Vault)
	}
	if n := scalar(`SELECT slots FROM character_vaults WHERE character_id=1`); n != 16 {
		t.Fatalf("金库 1 格数应写回 16，实际 %d", n)
	}

	// 6) 金库 2 升级（VaultSpace=45）：要求金库 1 ≥ 200 格，且读写落在
	//    character_secondary_vaults 上（不能写坏金库 1）。
	if _, err = raw.Exec(`UPDATE character_vaults SET slots=200 WHERE character_id=1`); err != nil {
		t.Fatalf("抬高金库 1 格数失败：%v", err)
	}
	if _, err = raw.Exec(`INSERT INTO character_secondary_vaults(character_id,slots,config_version) VALUES(1,8,?)`, source); err != nil {
		t.Fatalf("写金库 2 失败：%v", err)
	}
	secondary := order("cash-order-0000005", 200)
	secondary.VaultSpace = 45
	receipt, applied, err = store.PurchaseCashVault(ctx, secondary, func(v VaultState) (VaultState, error) {
		v.Slots += 8
		return v, nil
	})
	if err != nil || !applied {
		t.Fatalf("金库 2 升级应成功：applied=%v err=%v", applied, err)
	}
	if receipt.Vault == nil || receipt.Vault.Slots != 16 || receipt.VaultSpace != 45 {
		t.Fatalf("金库 2 升级凭据不对：%+v", receipt.Vault)
	}
	if n := scalar(`SELECT slots FROM character_secondary_vaults WHERE character_id=1`); n != 16 {
		t.Fatalf("金库 2 格数应写回 16，实际 %d", n)
	}
	if n := scalar(`SELECT slots FROM character_vaults WHERE character_id=1`); n != 200 {
		t.Fatalf("升级金库 2 不能动金库 1，实际 %d", n)
	}

	// 7) 账号金库升级（VaultSpace=12）：读写落在 account_vaults 上，gold 原样带回。
	accountVault := order("cash-order-0000006", 200)
	accountVault.VaultSpace = 12
	receipt, applied, err = store.PurchaseCashVault(ctx, accountVault, func(v VaultState) (VaultState, error) {
		v.Slots += 8
		return v, nil
	})
	if err != nil || !applied {
		t.Fatalf("账号金库升级应成功：applied=%v err=%v", applied, err)
	}
	if receipt.Vault == nil || receipt.Vault.Slots != 16 || receipt.VaultSpace != 12 || receipt.VaultGold != 0 {
		t.Fatalf("账号金库升级凭据不对：%+v", receipt.Vault)
	}
	if n := scalar(`SELECT slots FROM account_vaults WHERE account_id=1`); n != 16 {
		t.Fatalf("账号金库格数应写回 16，实际 %d", n)
	}

	// 8) 档位判定：重放看订单里的 vault_space，新请求看金库 1 的格数（200 → 金库 2）。
	if space, err := store.VaultPurchaseSpace(ctx, 1, 1, "cash-order-0000002"); err != nil || space != 0 {
		t.Fatalf("没写 vault_space 的旧订单应判为 0：space=%d err=%v", space, err)
	}
	if space, err := store.VaultPurchaseSpace(ctx, 1, 1, "cash-order-0000005"); err != nil || space != 45 {
		t.Fatalf("写了 vault_space=45 的订单应判为 45：space=%d err=%v", space, err)
	}
	if space, err := store.VaultPurchaseSpace(ctx, 1, 1, "cash-order-9999999"); err != nil || space != 45 {
		t.Fatalf("没下过单且金库 1 已 200 格应判为 45：space=%d err=%v", space, err)
	}
	if _, err = raw.Exec(`UPDATE character_vaults SET slots=8 WHERE character_id=1`); err != nil {
		t.Fatalf("回落金库 1 格数失败：%v", err)
	}
	if space, err := store.VaultPurchaseSpace(ctx, 1, 1, "cash-order-9999999"); err != nil || space != 0 {
		t.Fatalf("金库 1 不足 200 格应判为 0（不能借旧订单跳档）：space=%d err=%v", space, err)
	}

	// 整条路径只该扣掉下单的钱：100+50+30+30+200+200+200。
	if cera, err := store.AccountCera(ctx, 1); err != nil || cera != 1000-810 {
		t.Fatalf("总扣款不对：cera=%d err=%v", cera, err)
	}

	// 9) 点券行不存在的分支：这一单会先建行（0 点券），再因余额不足整体回滚。
	if _, err = raw.Exec(`DELETE FROM account_currency WHERE account_id=1`); err != nil {
		t.Fatalf("删点券行失败：%v", err)
	}
	if _, _, err = store.PurchaseCash(ctx, order("cash-order-0000007", 100)); err == nil || !strings.Contains(err.Error(), "insufficient CERA") {
		t.Fatalf("没有点券行时应先建行再因余额不足拒绝：%v", err)
	}
	if n := scalar(`SELECT count(*) FROM account_currency WHERE account_id=1`); n != 0 {
		t.Fatalf("失败的订单不该留下点券行，实际 %d 行", n)
	}
}
