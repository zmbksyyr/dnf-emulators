package workflow

import (
	"bytes"
	"context"
	"dfolan/internal/affix"
	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"encoding/binary"
	"encoding/json"
	"errors"
	"strings"
	"testing"
	"time"
)

// CMD81 一期重铸入口的端到端用例：同一条 ApplyQualityBox 包处理。
//
// 重点是硬保护：普通装备（模板没有 [create random option]）在开关打开时也必须
// 完整走原生品级逻辑 —— +127..142 不动、晶体扣费 0 次、回执与改造前一致。

type rerollFixture struct {
	ctx     context.Context
	store   *database.Store
	account int64
	role    database.Character
	svc     *WearService
	gearID  uint32
}

func fourSlotAffixCells() []pvf.Token {
	var rows []pvf.Token
	for slot := 1; slot <= 4; slot++ {
		rows = append(rows,
			pvf.Token{Type: 0, Value: int32(slot)},
			pvf.Token{Type: 0, Value: -1},
			pvf.Token{Type: 0, Value: int32(40000 + slot)},
		)
	}
	return rows
}

func newRerollFixture(t *testing.T, enabled, fourSlot bool, seed uint32) *rerollFixture {
	t.Helper()
	ctx, cancel := context.WithTimeout(context.Background(), 60*time.Second)
	t.Cleanup(cancel)
	fixture, err := database.OpenTestFixture(ctx)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() {
		if closeErr := fixture.Close(); closeErr != nil {
			t.Error(closeErr)
		}
	})
	store := fixture.Storage()
	for _, fn := range []func(context.Context) error{store.Migrate, store.MigrateCharacterEvents} {
		if err = fn(ctx); err != nil {
			t.Fatal(err)
		}
	}
	account, err := store.DevelopmentAccount(ctx, "reroll-fixture")
	if err != nil {
		t.Fatal(err)
	}
	source := pvf.ArchiveSnapshot{Checksum: strings.Repeat("a", 64)}
	const gearID, toolID = 990000101, 990000111
	def := inventory.EquipmentDefinition{
		ID: gearID, Path: "equipment/character/coat/990000101.equ",
		SHA256: strings.Repeat("b", 64),
		Fields: map[string][]pvf.Token{
			"[equipment type]": {{Type: 6, Text: "coat"}},
			"[minimum level]":  {{Type: 0, Value: 100}},
			"[rarity]":         {{Type: 0, Value: 2}},
		},
	}
	if fourSlot {
		def.Fields["[create random option]"] = fourSlotAffixCells()
	}
	equipment, err := inventory.NewEquipmentCatalog(inventory.EquipmentCatalog{
		Source: source,
		Rows:   []inventory.EquipmentDefinition{def},
	}, source.Checksum)
	if err != nil {
		t.Fatal(err)
	}
	loot := catalog.LootCatalog{Source: source, Items: map[uint32]catalog.LootItem{
		toolID: {ID: toolID, Kind: "stackable", StackLimit: 1000, Script: catalog.ScriptRecord{
			Path: "stackable/990000111.stk",
			Cells: []pvf.Token{
				{Type: 3, Text: "[mod attr available level]"},
				{Type: 0, Value: 0},
				{Type: 0, Value: 110},
			},
		}},
	}}

	gear := inventory.BagEquipment{Slot: 25, Template: gearID, Durability: 60}
	row := inventory.EquipmentRow(gear)
	binary.LittleEndian.PutUint32(row[6:10], seed)
	gear.Record = append([]byte(nil), row[:]...)
	bag := inventory.Bag{
		Version:   "ordinary-bag-v1",
		Equipment: []inventory.BagEquipment{gear},
		Items:     []inventory.BagItem{{Slot: 68, Template: toolID, Amount: 2}},
	}
	state, err := inventory.SaveBag(json.RawMessage("{}"), bag)
	if err != nil {
		t.Fatal(err)
	}
	role, err := store.CreateCharacter(ctx, database.Character{
		AccountID: account, Name: "RerollFixture", Request: []byte{0},
		ConfigVersion: source.SaveIdentity(), State: state,
	}, 24)
	if err != nil {
		t.Fatal(err)
	}
	svc := &WearService{Store: store, WearService: inventory.WearService{Catalog: equipment, AvatarRecastLoot: &loot}}
	svc.RerollRules = QualityBoxRerollRules{Enabled: enabled, Slot: 0}
	return &rerollFixture{ctx: ctx, store: store, account: account, role: role, svc: svc, gearID: gearID}
}

func (f *rerollFixture) request() protocol.ResetItemAttrRequest {
	return protocol.ResetItemAttrRequest{Slot: 25, Template: f.gearID, ListType: 0, MaterialSlot: 68, Flag: 0}
}

func (f *rerollFixture) storedGear(t *testing.T) [181]byte {
	t.Helper()
	roles, err := f.store.Characters(f.ctx, f.account)
	if err != nil {
		t.Fatal(err)
	}
	for _, role := range roles {
		if role.ID != f.role.ID {
			continue
		}
		bag, err := inventory.ReadBag(role.State)
		if err != nil {
			t.Fatal(err)
		}
		var out [181]byte
		copy(out[:], bag.Equipment[0].Record)
		return out
	}
	t.Fatal("角色不存在")
	return [181]byte{}
}

func (f *rerollFixture) storedToolAmount(t *testing.T) uint32 {
	t.Helper()
	roles, err := f.store.Characters(f.ctx, f.account)
	if err != nil {
		t.Fatal(err)
	}
	for _, role := range roles {
		if role.ID != f.role.ID {
			continue
		}
		bag, err := inventory.ReadBag(role.State)
		if err != nil {
			t.Fatal(err)
		}
		for _, item := range bag.Items {
			if item.Slot == 68 {
				return item.Amount
			}
		}
	}
	t.Fatal("工具材料不存在")
	return 0
}

func initWorkflowAffixPool(t *testing.T) {
	t.Helper()
	pool, err := catalog.LoadAffixPool("../../configs/affix_pool_by_position.json")
	if err != nil {
		t.Fatal(err)
	}
	if err = affix.Init(pool); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(affix.Reset)
}

// TestQualityBoxRerollGuardKeepsPlainEquipmentNative 是用户要求的硬保护测试：
// 普通装备走同一条包处理，断言 +127..142 不变、扣费 0 次、原生品级逻辑结果不变。
func TestQualityBoxRerollGuardKeepsPlainEquipmentNative(t *testing.T) {
	f := newRerollFixture(t, true, false, 0)
	spends := 0
	f.svc.SpendCrystal = func(context.Context, int64, uint32, uint32, string) error {
		spends++
		return nil
	}
	before := f.storedGear(t)

	saved, out, err := f.svc.ApplyQualityBox(f.ctx, f.role, "quality-box:reroll:plain", f.request())
	if err != nil {
		t.Fatal(err)
	}
	if spends != 0 {
		t.Fatalf("非 4 槽装备的晶体扣费次数必须为 0，实际 %d", spends)
	}
	if out.Reroll {
		t.Fatal("非 4 槽装备不能被标记为重铸")
	}
	after := f.storedGear(t)
	if !bytes.Equal(before[127:143], after[127:143]) {
		t.Fatalf("普通装备的 +127..142 被改动：before=%x after=%x", before[127:143], after[127:143])
	}
	assertNativeSeedWrite(t, before, after, out.Seed)
	if out.MaterialRemaining != 1 {
		t.Fatalf("原生逻辑应扣 1 份箱子，实际剩余 %d", out.MaterialRemaining)
	}
	t.Logf("非 4 槽装备：四槽判定=%v 扣费次数=%d 回执重铸=%v", false, spends, out.Reroll)
	t.Logf("品级种子 [6:10]：before=%d after=%d（原生逻辑重摇，属预期）",
		binary.LittleEndian.Uint32(before[6:10]), binary.LittleEndian.Uint32(after[6:10]))
	t.Logf("词缀区 +127..142：before=%x after=%x（逐字节相同=%v）",
		before[127:143], after[127:143], bytes.Equal(before[127:143], after[127:143]))
	t.Logf("箱子数量：2 → %d（原生逻辑扣 1 份，重铸分支未介入）", out.MaterialRemaining)
	if saved.ID != f.role.ID {
		t.Fatal("保存后的角色不一致")
	}

	// 同一帧重放：命中回执，不能再次扣箱或改品级。
	replay, replayOut, err := f.svc.ApplyQualityBox(f.ctx, saved, "quality-box:reroll:plain", f.request())
	if err != nil {
		t.Fatal(err)
	}
	if replayOut.Seed != out.Seed {
		t.Fatal("重放回包应返回原回执")
	}
	if replayGear := f.storedGear(t); !bytes.Equal(replayGear[:], after[:]) {
		t.Fatal("重放改动了存档")
	}
	_ = replay
}

// TestQualityBoxRerollSwitchOffIgnoresCrystals 验证开关关闭时连晶体回调都不会被调用，
// 且普通装备的品级逻辑与开关打开时的非 4 槽分支保持同一形状。
func TestQualityBoxRerollSwitchOffIgnoresCrystals(t *testing.T) {
	on := newRerollFixture(t, true, false, 0)
	onSpends := 0
	on.svc.SpendCrystal = func(context.Context, int64, uint32, uint32, string) error {
		onSpends++
		return nil
	}
	_, onOut, err := on.svc.ApplyQualityBox(on.ctx, on.role, "quality-box:off:on", on.request())
	if err != nil {
		t.Fatal(err)
	}

	off := newRerollFixture(t, false, false, 0)
	off.svc.SpendCrystal = func(context.Context, int64, uint32, uint32, string) error {
		t.Fatal("开关关闭时不应触碰晶体回调")
		return nil
	}
	_, offOut, err := off.svc.ApplyQualityBox(off.ctx, off.role, "quality-box:off:off", off.request())
	if err != nil {
		t.Fatal(err)
	}
	if onSpends != 0 {
		t.Fatalf("开关打开也不应为普通装备扣费，实际 %d", onSpends)
	}
	if offOut.Reroll || onOut.Reroll {
		t.Fatal("普通装备不应进入重铸分支")
	}
	if onOut.MaterialRemaining != offOut.MaterialRemaining ||
		onOut.Space != offOut.Space || onOut.Slot != offOut.Slot || onOut.Template != offOut.Template {
		t.Fatalf("开关开/关的普通装备回执不一致：on=%+v off=%+v", onOut, offOut)
	}
	onGear, offGear := on.storedGear(t), off.storedGear(t)
	if !bytes.Equal(onGear[127:143], offGear[127:143]) {
		t.Fatal("开关开/关对普通装备的 +127..142 处理不一致")
	}
}

func TestQualityBoxRerollFourSlotChargesT3AndKeepsGrade(t *testing.T) {
	initWorkflowAffixPool(t)
	f := newRerollFixture(t, true, true, 12345)
	var spends []uint32
	var sources []string
	f.svc.SpendCrystal = func(_ context.Context, _ int64, template, amount uint32, source string) error {
		spends = append(spends, template, amount)
		sources = append(sources, source)
		return nil
	}
	before := f.storedGear(t)

	_, out, err := f.svc.ApplyQualityBox(f.ctx, f.role, "quality-box:reroll:four", f.request())
	if err != nil {
		t.Fatal(err)
	}
	if len(spends) != 2 || spends[0] != affix.RerollTier3 || spends[1] != affix.RerollCost {
		t.Fatalf("应扣 1 次 T3 x%d，实际 %v", affix.RerollCost, spends)
	}
	if len(sources) != 1 || sources[0] != "reroll" {
		t.Fatalf("扣费来源应为 reroll，实际 %v", sources)
	}
	if !out.Reroll || out.RerollSlot != 0 {
		t.Fatalf("回执应标注槽位 0 重铸：%+v", out)
	}
	if out.Seed != 12345 {
		t.Fatalf("回执种子必须保持原品级种子 12345，实际 %d", out.Seed)
	}
	after := f.storedGear(t)
	if binary.LittleEndian.Uint32(after[6:10]) != 12345 {
		t.Fatal("重铸改动了品级种子 [6:10]")
	}
	if bytes.Equal(before[127:143], after[127:143]) {
		t.Fatal("重铸后 +127..142 应发生变化")
	}
	for i := 0; i < len(before); i++ {
		if i >= 127 && i < 143 {
			continue
		}
		if before[i] != after[i] {
			t.Fatalf("重铸改动了词缀区之外的字节 +%d", i)
		}
	}
	if out.MaterialRemaining != 1 || f.storedToolAmount(t) != 1 {
		t.Fatalf("箱子应扣到 1 份，回执=%d 实际=%d", out.MaterialRemaining, f.storedToolAmount(t))
	}
}

func TestQualityBoxRerollChargeFailureWritesNothing(t *testing.T) {
	initWorkflowAffixPool(t)
	f := newRerollFixture(t, true, true, 12345)
	f.svc.SpendCrystal = func(context.Context, int64, uint32, uint32, string) error {
		return errors.New("T3 晶体不足")
	}
	before := f.storedGear(t)
	if _, _, err := f.svc.ApplyQualityBox(f.ctx, f.role, "quality-box:reroll:broke", f.request()); err == nil {
		t.Fatal("扣费失败必须返回错误")
	}
	if after := f.storedGear(t); !bytes.Equal(before[:], after[:]) {
		t.Fatal("扣费失败时 181 字节记录不能有任何变化")
	}
	if got := f.storedToolAmount(t); got != 2 {
		t.Fatalf("扣费失败时箱子数量不能变化，实际 %d", got)
	}
}

// assertNativeSeedWrite 断言原生品级逻辑只改 [6:10]，并把回执种子写进该区间。
func assertNativeSeedWrite(t *testing.T, before, after [181]byte, seed uint32) {
	t.Helper()
	for i := 0; i < len(before); i++ {
		if i >= 6 && i < 10 {
			continue
		}
		if before[i] != after[i] {
			t.Fatalf("原生品级逻辑改动了 +%d 字节", i)
		}
	}
	if got := binary.LittleEndian.Uint32(after[6:10]); got != seed {
		t.Fatalf("回执种子 %d 与落盘种子 %d 不一致", seed, got)
	}
	if seed < protocol.ResetItemAttrSeedFloor || seed > protocol.ResetItemAttrSeedCeiling {
		t.Fatalf("种子 %d 不在取证区间 %d..%d", seed, protocol.ResetItemAttrSeedFloor, protocol.ResetItemAttrSeedCeiling)
	}
}
