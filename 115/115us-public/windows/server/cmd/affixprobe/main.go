// Command affixprobe 把实机验收要看的样本一次性写进一个角色和一个账号：
//
//   - 4 件同一真 4 槽模板的上衣：3 件带不同 option/value，1 件 0 词条对照；
//   - 四色晶体 3033/3034/3035/3036 写进账号材料仓库 363..366，
//     数量 333/999/1000/1001，用来验客户端单格上限。
//
// 它是本地诊断工具：直接改账号材料仓与角色 state，不碰配置、PVF 和云服，
// 记录足够的原值，-rollback 一次全部还原。
//
//	affixprobe -storage "D:\DFO\115US\本地测试用服务端\runtime\storage\local.json" -character danai
//	affixprobe -storage ... -character danai -rollback
package main

import (
	"context"
	"encoding/hex"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"log"
	"os"
	"path/filepath"
	"strings"
	"time"

	"dfolan/internal/affix"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
)

const (
	// 100051121 是本地存档里已确认带 4 个 [create random option] 的
	// 上衣模板（equipment/character/common/jacket/cloth/100051121.equ）。
	// 四件样本共用同一模板，tooltip 差异只来自 option 区。
	sampleTemplate uint32 = 100051121
	// 模板 100051121 的源 [durability]；存档 danai(11) 的同模板行也是 60。
	sampleDurability uint16 = 60

	manifestVersion       = "affixprobe-v2"
	legacyManifestVersion = "affixprobe-v1"

	idOffset     = 127
	trailerEnd   = 143
	firstBagSlot = 9
	lastBagSlot  = 64

	// 全零词缀区不能走“模板 + 词缀签名”的回滚兜底：那会误删任何
	// 同模板的干净装备。0 词条对照件只按“原槽 + 完整 181B”精确匹配。
	zeroAffixHex = "00000000000000000000000000000000"
)

type sample struct {
	Name     string
	OptionID uint32
	Value    uint32
	Control  bool
}

// 三件判读件直接对应 P4 §12.5；S0 是同模板的 0 词条对照组。
var samples = []sample{
	{Name: "S0-zero-affix-control", Control: true},
	{Name: "S1-44012-value60", OptionID: 44012, Value: 60},
	{Name: "S2-44012-value2860", OptionID: 44012, Value: 2860},
	{Name: "S3-1301-value60", OptionID: 1301, Value: 60},
}

// 晶体固定槽位由 inventory.AccountMaterialSlot 决定，这里只写数量。
type crystalSpec struct {
	Name     string
	Template uint32
	Amount   uint32
}

var crystalSpecs = []crystalSpec{
	{Name: "C1-3033-333", Template: 3033, Amount: 333},
	{Name: "C2-3034-999", Template: 3034, Amount: 999},
	{Name: "C3-3035-1000", Template: 3035, Amount: 1000},
	{Name: "C4-3036-1001", Template: 3036, Amount: 1001},
}

type injectedRow struct {
	Name      string `json:"name"`
	Slot      uint16 `json:"slot"`
	Template  uint32 `json:"template"`
	OptionID  uint32 `json:"option_id"`
	Value     uint32 `json:"value"`
	BeforeHex string `json:"before_hex"` // 写词缀前的模板 181B
	AfterHex  string `json:"after_hex"`  // 写词缀后的 181B
	AffixHex  string `json:"affix_hex"`  // +127..142 的 16B
}

type injectedCrystal struct {
	Name        string  `json:"name"`
	Template    uint32  `json:"template"`
	Slot        uint16  `json:"slot"`
	Amount      uint32  `json:"amount"`       // 注入后的数量
	BeforeCount *uint32 `json:"before_count"` // 注入前数量；null = 该槽本来不存在
	AfterCount  uint32  `json:"after_count"`
}

type manifest struct {
	Version       string            `json:"version"`
	Storage       string            `json:"storage"`
	AccountID     int64             `json:"account_id"`
	CharacterID   int64             `json:"character_id"`
	CharacterName string            `json:"character_name"`
	CreatedAt     time.Time         `json:"created_at"`
	Items         []injectedRow     `json:"items"`
	Crystals      []injectedCrystal `json:"crystals,omitempty"`
}

func main() {
	storageConfig := flag.String("storage", "runtime/storage/local.json", "本地存档配置（指向要注入的 SQLite）")
	characterName := flag.String("character", "", "角色名（必填，晶体写入该角色所属账号）")
	rollback := flag.Bool("rollback", false, "按 -manifest 记录还原装备行与晶体数量")
	manifestPath := flag.String("manifest", filepath.Join("runtime", "affixprobe", "samples.json"), "注入记录路径；-rollback 从这里读取")
	flag.Parse()

	if strings.TrimSpace(*characterName) == "" {
		log.Fatal("必须指定 -character <角色名>")
	}
	ctx, cancel := context.WithTimeout(context.Background(), 60*time.Second)
	defer cancel()

	cfg, err := database.LoadConfig(*storageConfig)
	if err != nil {
		log.Fatal(err)
	}
	store, err := database.Open(ctx, cfg)
	if err != nil {
		log.Fatal(err)
	}
	defer store.Close()

	account, role, err := resolveCharacter(ctx, store, *characterName)
	if err != nil {
		log.Fatal(err)
	}

	if *rollback {
		if err := rollbackSamples(ctx, store, account, role, *manifestPath, *storageConfig); err != nil {
			log.Fatal(err)
		}
		return
	}
	if err := injectSamples(ctx, store, account, role, *manifestPath, *storageConfig); err != nil {
		log.Fatal(err)
	}
}

func resolveCharacter(ctx context.Context, store *database.Store, name string) (int64, database.Character, error) {
	account, err := store.CharacterOwnerByName(ctx, name)
	if err != nil {
		return 0, database.Character{}, fmt.Errorf("找不到角色 %q 的账号: %w", name, err)
	}
	roles, err := store.Characters(ctx, account)
	if err != nil {
		return 0, database.Character{}, err
	}
	for _, role := range roles {
		if role.Name == name {
			return account, role, nil
		}
	}
	return 0, database.Character{}, fmt.Errorf("账号 %d 下没有角色 %q", account, name)
}

// buildSample returns the template record before the affix write and the
// record after it. Only +127..142 differs. A control sample keeps the whole
// affix region zero.
func buildSample(s sample, slot uint16) (before, after [protocol.CurrentItemRecordSize]byte, err error) {
	before = protocol.OrdinaryItem(slot, sampleTemplate, 0)
	after = before
	if s.Control {
		return before, after, nil
	}
	if err := affix.Apply(&after, []affix.Slot{{Key: s.OptionID, Value: s.Value}}); err != nil {
		return before, after, err
	}
	return before, after, nil
}

func affixRegion(record []byte) []byte {
	if len(record) < trailerEnd {
		return nil
	}
	return record[idOffset:trailerEnd]
}

func hexOf(b []byte) string { return hex.EncodeToString(b) }

func readManifest(path string) (manifest, error) {
	var m manifest
	raw, err := os.ReadFile(path)
	if err != nil {
		return m, err
	}
	if err = json.Unmarshal(raw, &m); err != nil {
		return m, fmt.Errorf("解析注入记录 %s: %w", path, err)
	}
	if m.Version != manifestVersion && m.Version != legacyManifestVersion {
		return m, fmt.Errorf("注入记录版本不匹配: %s", m.Version)
	}
	return m, nil
}

func writeManifest(path string, m manifest) error {
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return err
	}
	raw, err := json.MarshalIndent(m, "", "  ")
	if err != nil {
		return err
	}
	return os.WriteFile(path, append(raw, '\n'), 0o644)
}

func occupiedSlots(bag inventory.Bag) map[uint16]bool {
	used := make(map[uint16]bool, len(bag.Items)+len(bag.Equipment))
	for _, item := range bag.Items {
		used[item.Slot] = true
	}
	for _, item := range bag.Equipment {
		used[item.Slot] = true
	}
	return used
}

func freeSlots(bag inventory.Bag, n int) ([]uint16, error) {
	used := occupiedSlots(bag)
	out := make([]uint16, 0, n)
	for slot := uint16(firstBagSlot); slot <= lastBagSlot && len(out) < n; slot++ {
		if !used[slot] {
			out = append(out, slot)
		}
	}
	if len(out) < n {
		return nil, fmt.Errorf("背包 %d..%d 只剩 %d 个空槽，需要 %d 个", firstBagSlot, lastBagSlot, len(out), n)
	}
	return out, nil
}

// removeRecorded drops rows that still match the manifest. It prefers the
// recorded slot, then falls back to template + affix signature so a row the
// owner moved within the bag can still be removed. A row that no longer
// matches is reported and left untouched. The all-zero signature is never
// used as a fallback (it would match any clean item of the same template).
func removeRecorded(bag inventory.Bag, m manifest) (inventory.Bag, []string, []string) {
	var removed, skipped []string
	keep := bag.Equipment[:0]
	for _, item := range bag.Equipment {
		matched := ""
		for _, recorded := range m.Items {
			if item.Template != recorded.Template {
				continue
			}
			if item.Slot == recorded.Slot && hexOf(item.Record) == recorded.AfterHex {
				matched = recorded.Name
				break
			}
			if recorded.AffixHex != "" && recorded.AffixHex != zeroAffixHex &&
				hexOf(affixRegion(item.Record)) == recorded.AffixHex {
				matched = recorded.Name
				break
			}
		}
		if matched == "" {
			keep = append(keep, item)
			continue
		}
		removed = append(removed, fmt.Sprintf("%s@slot%d", matched, item.Slot))
	}
	bag.Equipment = keep
	for _, recorded := range m.Items {
		found := false
		for _, name := range removed {
			if strings.HasPrefix(name, recorded.Name+"@") {
				found = true
				break
			}
		}
		if !found {
			skipped = append(skipped, fmt.Sprintf("%s@slot%d", recorded.Name, recorded.Slot))
		}
	}
	return bag, removed, skipped
}

func cloneMaterials(m inventory.AccountMaterials) inventory.AccountMaterials {
	out := inventory.AccountMaterials{
		Version:       m.Version,
		Counts:        make(map[uint16]uint32, len(m.Counts)),
		CommonItems:   m.CommonItems,
		SymbolReceipt: m.SymbolReceipt,
	}
	for slot, n := range m.Counts {
		out.Counts[slot] = n
	}
	return out
}

// planCrystals records the previous amount (null when the slot did not exist)
// and the amount this run writes.
func planCrystals(m inventory.AccountMaterials) ([]injectedCrystal, error) {
	rows := make([]injectedCrystal, 0, len(crystalSpecs))
	for _, spec := range crystalSpecs {
		slot, ok := inventory.AccountMaterialSlot(spec.Template)
		if !ok {
			return nil, fmt.Errorf("模板 %d 不在账号材料固定槽表内", spec.Template)
		}
		var before *uint32
		if n, present := m.Counts[slot]; present && n > 0 {
			v := n
			before = &v
		}
		rows = append(rows, injectedCrystal{
			Name: spec.Name, Template: spec.Template, Slot: slot,
			Amount: spec.Amount, BeforeCount: before, AfterCount: spec.Amount,
		})
	}
	return rows, nil
}

// setCrystalCounts writes the recorded amounts onto a copy of the document.
func setCrystalCounts(m inventory.AccountMaterials, rows []injectedCrystal) inventory.AccountMaterials {
	out := cloneMaterials(m)
	for _, row := range rows {
		out.Counts[row.Slot] = row.AfterCount
	}
	return out
}

// restoreCrystalCounts puts every recorded slot back to its pre-injection
// amount, deleting slots that did not exist before. It never touches other
// slots. A slot the owner changed since injection is reported.
func restoreCrystalCounts(m inventory.AccountMaterials, rows []injectedCrystal) (inventory.AccountMaterials, []string, []string) {
	out := cloneMaterials(m)
	var restored, changed []string
	for _, row := range rows {
		current := out.Counts[row.Slot]
		if current != row.AfterCount {
			changed = append(changed, fmt.Sprintf("%s(slot%d 现值 %d，注入值 %d)", row.Name, row.Slot, current, row.AfterCount))
		}
		if row.BeforeCount == nil || *row.BeforeCount == 0 {
			delete(out.Counts, row.Slot)
			restored = append(restored, fmt.Sprintf("%s(slot%d -> 清空)", row.Name, row.Slot))
		} else {
			out.Counts[row.Slot] = *row.BeforeCount
			restored = append(restored, fmt.Sprintf("%s(slot%d -> %d)", row.Name, row.Slot, *row.BeforeCount))
		}
	}
	return out, restored, changed
}

func injectSamples(ctx context.Context, store *database.Store, account int64, role database.Character, manifestPath, storage string) error {
	bag, err := inventory.ReadBag(role.State)
	if err != nil {
		return err
	}
	materials, err := store.LoadAccountMaterials(ctx, account)
	if err != nil {
		return err
	}

	// 可重复执行：先清掉上一次本工具注入、且仍然匹配的装备行，并把晶体恢复到
	// 注入前数量，再按当前状态重新生成 manifest（本次 before 就是恢复后的值）。
	if old, err := readManifest(manifestPath); err == nil {
		if old.AccountID != account || old.CharacterID != role.ID {
			return fmt.Errorf("注入记录属于账号 %d 角色 %d（%s），不是当前角色；请换 -manifest 或先回滚", old.AccountID, old.CharacterID, old.CharacterName)
		}
		var removed, skipped []string
		bag, removed, skipped = removeRecorded(bag, old)
		if len(skipped) > 0 {
			return fmt.Errorf("上一次注入的装备行已不在原样状态，拒绝自动覆盖：%s；请先手动检查或 -rollback", strings.Join(skipped, ", "))
		}
		var restored, changed []string
		materials, restored, changed = restoreCrystalCounts(materials, old.Crystals)
		if len(removed) > 0 {
			fmt.Printf("重新执行：先移除上一次注入 %d 件装备（%s）\n", len(removed), strings.Join(removed, ", "))
		}
		if len(restored) > 0 {
			fmt.Printf("重新执行：先把晶体恢复到注入前（%s）\n", strings.Join(restored, ", "))
		}
		if len(changed) > 0 {
			fmt.Printf("警告：以下晶体格在注入后被改动过，已按“恢复注入前”处理：%s\n", strings.Join(changed, ", "))
		}
	}

	slots, err := freeSlots(bag, len(samples))
	if err != nil {
		return err
	}
	items := make([]injectedRow, 0, len(samples))
	for i, s := range samples {
		before, after, err := buildSample(s, slots[i])
		if err != nil {
			return err
		}
		bag.Equipment = append(bag.Equipment, inventory.BagEquipment{
			Slot:       slots[i],
			Template:   sampleTemplate,
			Durability: sampleDurability,
			Record:     append([]byte(nil), after[:]...),
		})
		items = append(items, injectedRow{
			Name: s.Name, Slot: slots[i], Template: sampleTemplate,
			OptionID: s.OptionID, Value: s.Value,
			BeforeHex: hexOf(before[:]), AfterHex: hexOf(after[:]), AffixHex: hexOf(affixRegion(after[:])),
		})
	}

	crystals, err := planCrystals(materials)
	if err != nil {
		return err
	}

	state, err := inventory.SaveBag(role.State, bag)
	if err != nil {
		return err
	}

	// 先落注入记录，再做两次写入：任一步失败都能用同一条 -rollback 清理，
	// 不会留下没有原值的半成品。
	m := manifest{
		Version: manifestVersion, Storage: storage, AccountID: account,
		CharacterID: role.ID, CharacterName: role.Name, CreatedAt: time.Now(),
		Items: items, Crystals: crystals,
	}
	if err := writeManifest(manifestPath, m); err != nil {
		return fmt.Errorf("注入记录写入失败，未改动任何存档: %w", err)
	}
	if _, err = store.SaveCharacterState(ctx, account, role.ID, role.ConfigVersion,
		func(database.Character) (json.RawMessage, error) { return state, nil }); err != nil {
		return fmt.Errorf("装备行写入失败；注入记录已保存，可执行 -rollback 清理: %w", err)
	}
	if _, err = store.MutateAccountMaterials(ctx, account, func(current inventory.AccountMaterials) (inventory.AccountMaterials, error) {
		return setCrystalCounts(current, crystals), nil
	}); err != nil {
		return fmt.Errorf("晶体仓库写入失败；装备行已写入，可执行 -rollback 清理: %w", err)
	}

	fmt.Printf("角色 %s (id=%d, account=%d) 装备模板 %d，注入记录 %s\n\n",
		role.Name, role.ID, account, sampleTemplate, manifestPath)
	fmt.Printf("装备样本 %d 件：\n", len(items))
	for _, item := range items {
		fmt.Printf("  %s  slot=%d  id=%d  value=%d\n", item.Name, item.Slot, item.OptionID, item.Value)
		fmt.Printf("    before[181]: %s\n", item.BeforeHex)
		fmt.Printf("    after [181]: %s\n", item.AfterHex)
		fmt.Printf("    affix[+127..142]: %s\n", item.AffixHex)
	}
	fmt.Printf("\n账号晶体（space 35 / 固定槽）：\n")
	for _, c := range crystals {
		before := "不存在"
		if c.BeforeCount != nil {
			before = fmt.Sprintf("%d", *c.BeforeCount)
		}
		fmt.Printf("  %s  template=%d slot=%d  注入前=%s  注入后=%d\n", c.Name, c.Template, c.Slot, before, c.AfterCount)
	}
	fmt.Print(operatorNotes)
	return nil
}

func rollbackSamples(ctx context.Context, store *database.Store, account int64, role database.Character, manifestPath, storage string) error {
	m, err := readManifest(manifestPath)
	if err != nil {
		if errors.Is(err, os.ErrNotExist) {
			return fmt.Errorf("没有找到注入记录 %s，无需回滚", manifestPath)
		}
		return err
	}
	if m.AccountID != account || m.CharacterID != role.ID {
		return fmt.Errorf("注入记录属于账号 %d 角色 %d（%s），不是当前角色", m.AccountID, m.CharacterID, m.CharacterName)
	}
	bag, err := inventory.ReadBag(role.State)
	if err != nil {
		return err
	}
	bag, removed, skipped := removeRecorded(bag, m)
	state, err := inventory.SaveBag(role.State, bag)
	if err != nil {
		return err
	}
	if _, err = store.SaveCharacterState(ctx, account, role.ID, role.ConfigVersion,
		func(database.Character) (json.RawMessage, error) { return state, nil }); err != nil {
		return err
	}

	restored, changed := []string(nil), []string(nil)
	if len(m.Crystals) > 0 {
		if _, err = store.MutateAccountMaterials(ctx, account, func(current inventory.AccountMaterials) (inventory.AccountMaterials, error) {
			var next inventory.AccountMaterials
			next, restored, changed = restoreCrystalCounts(current, m.Crystals)
			return next, nil
		}); err != nil {
			return fmt.Errorf("装备行已还原，晶体仓库还原失败: %w", err)
		}
	}

	archived := fmt.Sprintf("%s.rolled-back-%d", manifestPath, time.Now().Unix())
	if err := os.Rename(manifestPath, archived); err != nil {
		return fmt.Errorf("回滚已写入，但注入记录归档失败: %w", err)
	}
	fmt.Printf("已回滚角色 %s (id=%d)：移除 %d 件装备\n", role.Name, role.ID, len(removed))
	for _, name := range removed {
		fmt.Printf("  removed %s\n", name)
	}
	if len(skipped) > 0 {
		fmt.Printf("  未能匹配、保持原样：%s\n", strings.Join(skipped, ", "))
	}
	if len(restored) > 0 {
		fmt.Printf("晶体仓库已还原 %d 格：\n", len(restored))
		for _, line := range restored {
			fmt.Printf("  %s\n", line)
		}
	}
	if len(changed) > 0 {
		fmt.Printf("警告：以下晶体格在注入后被改动过，仍按“注入前数量”还原：%s\n", strings.Join(changed, ", "))
	}
	fmt.Printf("注入记录已归档到 %s\n", archived)
	return nil
}

const operatorNotes = `
业主验收顺序（详见 开发资料\交付\验收记录\2026-11-09\P5_实机验收清单.md）：
A. 材料页 / 晶体仓库：3033/3034/3035/3036 应显示 333 / 999 / 1000 / 1001；
   1000 与 1001 两格重点看是否被截断成 1000、是否提示上限、下一次消耗/邮寄是否异常。
B. 四件上衣（同一模板 100051121）：
   S0 全零词缀 = 对照组，tooltip 不应出现任何随机词条；
   S1/S2/S3 应各出现 1 条随机词条，可与 S0 直接对比。
C. Value 判读（P4 §12.5）：
   S1（44012, value=60）显示 2860 或 L=60 对应值 -> value 写“等级”；
   S2（44012, value=2860）显示正常数值 -> value 写“数值”，显示天文数字/0 -> 越界；
   S3（1301, value=60）该 option 的多条属性是否按同一个 L=60 联动。
D. 最后抓 CMD429（正式重铸入口），与 A/B/C 无关，可单独进行。
`
