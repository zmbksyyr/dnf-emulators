package main

import (
	"context"
	"crypto/sha256"
	"encoding/binary"
	"encoding/hex"
	"fmt"
	"math"
	"sort"
	"strings"

	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
)

const (
	commandEquipmentUpgrade = 2135

	equipUpgradeModeEquipment  = 1
	equipUpgradeModeSacrosanct = 2

	equipUpgradeErrorGeneric  uint16 = 19
	equipUpgradeErrorMaterial uint16 = 17
)

type equipUpgradeRequest struct {
	Space byte
	Slot  uint16
	Mode  uint32
}

func parseEquipUpgradeRequest(plain []byte) (equipUpgradeRequest, error) {
	var req equipUpgradeRequest
	if len(plain) != 8 {
		return req, fmt.Errorf("op2135 request length %d, want 8", len(plain))
	}
	req.Space = plain[1]
	if req.Space != 0 && req.Space != 3 {
		return req, fmt.Errorf("op2135 invalid space %d", req.Space)
	}
	req.Slot = binary.LittleEndian.Uint16(plain[2:4])
	if req.Slot > 0x7fff {
		return req, fmt.Errorf("op2135 negative slot %d", int16(req.Slot))
	}
	req.Mode = binary.LittleEndian.Uint32(plain[4:8])
	if req.Mode != equipUpgradeModeEquipment && req.Mode != equipUpgradeModeSacrosanct {
		return req, fmt.Errorf("op2135 invalid mode %d", req.Mode)
	}
	return req, nil
}

func equipUpgradeSuccessPayload(slot uint16, item uint32) []byte {
	out := make([]byte, 8)
	out[0] = 1
	binary.LittleEndian.PutUint16(out[1:3], slot)
	binary.LittleEndian.PutUint32(out[3:7], item)
	return out
}

func equipUpgradeFailurePayload(code uint16) []byte {
	out := make([]byte, 8)
	out[0] = 0
	binary.LittleEndian.PutUint16(out[1:3], code)
	return out
}

type equipUpgradeCatalogView interface {
	Group(mode uint32) (catalog.EquipmentUpgradeGroup, bool)
	OptionLevel(minLevel int32, experience uint64) int32
	Equipment(item uint32) (catalog.EquipmentUpgradeEquipment, bool)
	StackableKind(item uint32) (string, bool)
}

type equipUpgradeStore interface {
	Items(ctx context.Context, role int64) ([]characters.Item, error)
	Gold(ctx context.Context, role int64) (uint32, error)
	LookupItemUseReplay(ctx context.Context, roleID int64, operationKey string, requestHash []byte) ([]byte, bool, error)
	CommitEquipmentUpgradeOnce(ctx context.Context, c characters.EquipmentUpgradeCommit) (characters.EquipmentUpgradeResult, error)
}

type equipUpgradeEngine struct {
	catalog equipUpgradeCatalogView
	store   equipUpgradeStore
}

type equipUpgradeOutcome struct {
	Response []byte

	Status     string // ok, replay, material_shortage, rejected, failed
	Error      string
	ErrorCode  uint16
	Replayed   bool
	Committed  bool
	RoleID     int64
	FrameSeq   uint16
	RequestHex string
	Key        string
	HashHex    string

	Mode         uint32
	Space        byte
	Slot         uint16
	TargetItemID int64
	SourceItem   uint32
	ResultItem   uint32
	StateBefore  []byte
	StateAfter   []byte
	GoldBefore   uint32
	GoldCost     uint32
	GoldAfter    uint32
	Materials    []characters.StackableDelta
	Worn         bool
	// ClearedRandomOptions reports that the result removed the source
	// equipment's random-option state (领域之主防具 升级后移除1~4属性).
	ClearedRandomOptions bool
}

type equipUpgradeFault struct {
	status string
	code   uint16
	msg    string
}

func (f *equipUpgradeFault) Error() string { return f.msg }

func newEquipUpgradeFault(status string, code uint16, format string, args ...any) *equipUpgradeFault {
	return &equipUpgradeFault{status: status, code: code, msg: fmt.Sprintf(format, args...)}
}

// process validates one decoded op2135 request, quotes and commits the upgrade
// atomically, and returns the 8-byte wire response plus structured event data.
func (e *equipUpgradeEngine) process(ctx context.Context, role characters.Role, frameSequence uint16, plain []byte) equipUpgradeOutcome {
	out := equipUpgradeOutcome{
		RoleID:     role.ID,
		FrameSeq:   frameSequence,
		RequestHex: hex.EncodeToString(plain),
		Worn:       len(plain) == 8 && plain[1] == 3,
	}
	fail := func(status string, code uint16, err error) equipUpgradeOutcome {
		out.Status = status
		out.ErrorCode = code
		if err != nil {
			out.Error = err.Error()
		}
		out.Response = equipUpgradeFailurePayload(code)
		return out
	}
	if e == nil || e.catalog == nil || e.store == nil {
		return fail("failed", equipUpgradeErrorGeneric, fmt.Errorf("op2135 service unavailable"))
	}
	req, err := parseEquipUpgradeRequest(plain)
	if err != nil {
		return fail("rejected", equipUpgradeErrorGeneric, err)
	}
	out.Mode, out.Space, out.Slot = req.Mode, req.Space, req.Slot
	out.Worn = req.Space == 3
	hash := sha256.Sum256(plain)
	out.HashHex = hex.EncodeToString(hash[:])
	out.Key = fmt.Sprintf("equipment-upgrade:%d:%d:%x", role.ID, frameSequence, hash[:8])

	items, err := e.store.Items(ctx, role.ID)
	if err != nil {
		return fail("failed", equipUpgradeErrorGeneric, fmt.Errorf("load inventory: %w", err))
	}
	gold, err := e.store.Gold(ctx, role.ID)
	if err != nil {
		return fail("failed", equipUpgradeErrorGeneric, fmt.Errorf("load gold: %w", err))
	}
	out.GoldBefore = gold
	out.GoldAfter = gold

	var target *characters.Item
	for i := range items {
		it := &items[i]
		if it.ID == 0 || it.Space != req.Space || it.Slot != req.Slot {
			continue
		}
		target = it
		break
	}
	if target == nil {
		return fail("rejected", equipUpgradeErrorGeneric, fmt.Errorf("op2135 upgrade target is not owned"))
	}
	out.TargetItemID = target.ID
	out.SourceItem = target.Template

	cached, found, lookupErr := e.store.LookupItemUseReplay(ctx, role.ID, out.Key, hash[:])
	if lookupErr != nil {
		return fail("rejected", equipUpgradeErrorGeneric, fmt.Errorf("op2135 replay conflict: %w", lookupErr))
	}
	if found {
		if len(cached) != 8 {
			return fail("failed", equipUpgradeErrorGeneric, fmt.Errorf("op2135 cached response length %d", len(cached)))
		}
		out.Status = "replay"
		out.Replayed = true
		out.Response = append([]byte(nil), cached...)
		if len(cached) >= 7 {
			out.ResultItem = binary.LittleEndian.Uint32(cached[3:7])
		}
		return out
	}

	group, ok := e.catalog.Group(req.Mode)
	if !ok {
		return fail("rejected", equipUpgradeErrorGeneric, fmt.Errorf("op2135 upgrade group %d missing", req.Mode))
	}
	resultItem, ok := group.Upgrades[target.Template]
	if !ok {
		return fail("rejected", equipUpgradeErrorGeneric, fmt.Errorf("op2135 template %d not in group %d", target.Template, req.Mode))
	}
	out.ResultItem = resultItem
	sourceEquip, ok := e.catalog.Equipment(target.Template)
	if !ok {
		return fail("rejected", equipUpgradeErrorGeneric, fmt.Errorf("op2135 source equipment rule missing for %d", target.Template))
	}
	destEquip, ok := e.catalog.Equipment(resultItem)
	if !ok {
		return fail("rejected", equipUpgradeErrorGeneric, fmt.Errorf("op2135 result equipment rule missing for %d", resultItem))
	}

	hasGrowth := len(target.State) == 212
	if len(target.State) != 0 && !hasGrowth {
		return fail("failed", equipUpgradeErrorGeneric, fmt.Errorf("op2135 target growth state length %d", len(target.State)))
	}
	var stateBefore []byte
	if hasGrowth {
		if binary.LittleEndian.Uint32(target.State[2:6]) != target.Template {
			return fail("rejected", equipUpgradeErrorGeneric, fmt.Errorf("op2135 target state template %d != %d", binary.LittleEndian.Uint32(target.State[2:6]), target.Template))
		}
		stateBefore = append([]byte(nil), target.State...)
	} else {
		stateBefore = defaultEquipUpgradeState(req.Slot, target.Template, target.Durability, 0)
	}
	// Canonicalize fields already normalized by characters.CommitEquipmentUpgradeOnce
	// (live slot/template/durability and the unused [6:10] bytes).
	binary.LittleEndian.PutUint16(stateBefore[0:2], req.Slot)
	binary.LittleEndian.PutUint32(stateBefore[2:6], target.Template)
	binary.LittleEndian.PutUint16(stateBefore[11:13], target.Durability)
	binary.LittleEndian.PutUint32(stateBefore[6:10], 0)
	if req.Space == 0 && req.Slot < 9 {
		return fail("rejected", equipUpgradeErrorGeneric, fmt.Errorf("op2135 bag slot %d below 9", req.Slot))
	}
	experience := binary.LittleEndian.Uint64(stateBefore[167:175])
	if experience < group.RequiredExperience {
		return fail("rejected", equipUpgradeErrorGeneric, fmt.Errorf("op2135 option experience %d below required %d", experience, group.RequiredExperience))
	}
	// Stage7b: [required option level] 80 applies only to the 11 领域之主
	// armor pieces in mode 2 (official: "已解除封装的80级领域之主装备").
	// The 456 mode-2 weapon pairs are already final 太初/跨越之忆 templates;
	// they must not depend on the growth-experience curve or on the
	// [is not NewRandomOption] exception, otherwise entries such as
	// 401040140 are wrongly rejected while 117040127 only passes with a
	// forged 900M experience value.
	isWeapon := strings.EqualFold(strings.TrimSpace(sourceEquip.Rule.Type), "[weapon]")
	clearRandomOptions := false
	if group.RequiredOptionLevel > 0 && !isWeapon {
		// 212-byte equipment state: option ids u16[4] at [154:162],
		// per-option levels u8[4] at [162:166], transfer mask [166],
		// growth experience u64 at [167:175]. 领域之主 must have all four
		// option levels at 80; the result removes attributes 1~4.
		for i := 0; i < 4; i++ {
			if lvl := int32(stateBefore[162+i]); lvl < group.RequiredOptionLevel {
				return fail("rejected", equipUpgradeErrorGeneric, fmt.Errorf("op2135 domain lord option %d level %d below required %d", i+1, lvl, group.RequiredOptionLevel))
			}
		}
		clearRandomOptions = true
	}
	stateAfter := append([]byte(nil), stateBefore...)
	binary.LittleEndian.PutUint32(stateAfter[2:6], resultItem)
	if clearRandomOptions {
		for i := 154; i < 175; i++ {
			stateAfter[i] = 0
		}
	}
	out.ClearedRandomOptions = clearRandomOptions
	out.StateBefore = stateBefore
	out.StateAfter = stateAfter

	if req.Space == 3 {
		if sourceEquip.Rule.Type != destEquip.Rule.Type {
			return fail("rejected", equipUpgradeErrorGeneric, fmt.Errorf("op2135 worn equipment type changed %s -> %s", sourceEquip.Rule.Type, destEquip.Rule.Type))
		}
		if want, known := equipUpgradeWornSlotType(req.Slot); known && want != sourceEquip.Rule.Type {
			return fail("rejected", equipUpgradeErrorGeneric, fmt.Errorf("op2135 worn slot %d expects %s, got %s", req.Slot, want, sourceEquip.Rule.Type))
		}
		if !equipUpgradeJobAllowed(role.Profession, destEquip.Jobs) {
			return fail("rejected", equipUpgradeErrorGeneric, fmt.Errorf("op2135 profession %d cannot use result jobs %v", role.Profession, destEquip.Jobs))
		}
		if int(role.Level) < destEquip.Rule.MinimumLevel {
			return fail("rejected", equipUpgradeErrorGeneric, fmt.Errorf("op2135 character level %d below result minimum %d", role.Level, destEquip.Rule.MinimumLevel))
		}
	}

	merged := make(map[uint32]uint64, len(group.Costs))
	for _, c := range group.Costs {
		merged[c.Item] += uint64(c.Count)
		if merged[c.Item] > math.MaxUint32 {
			return fail("rejected", equipUpgradeErrorGeneric, fmt.Errorf("op2135 merged cost overflow for item %d", c.Item))
		}
	}
	var goldCost uint32
	if v := merged[0]; v > 0 {
		if v > uint64(gold) {
			return fail("material_shortage", equipUpgradeErrorMaterial, fmt.Errorf("op2135 insufficient gold: have %d need %d", gold, v))
		}
		goldCost = uint32(v)
	}
	materialCosts := make([]uint32, 0, len(merged))
	for item := range merged {
		if item != 0 {
			materialCosts = append(materialCosts, item)
		}
	}
	sort.Slice(materialCosts, func(i, j int) bool { return materialCosts[i] < materialCosts[j] })

	var deltas []characters.StackableDelta
	for _, item := range materialCosts {
		need := merged[item]
		if need == 0 {
			continue
		}
		kind, ok := e.catalog.StackableKind(item)
		if !ok || !strings.EqualFold(strings.TrimSpace(kind), "[material]") {
			return fail("material_shortage", equipUpgradeErrorMaterial, fmt.Errorf("op2135 material %d definition missing or not material", item))
		}
		var rows []characters.Item
		for _, it := range items {
			if it.ID != 0 || it.Space != 0 || it.Template != item || it.Quantity == 0 {
				continue
			}
			rows = append(rows, it)
		}
		sort.Slice(rows, func(i, j int) bool { return rows[i].Slot < rows[j].Slot })
		var total uint64
		for _, row := range rows {
			total += uint64(row.Quantity)
		}
		if total < need {
			return fail("material_shortage", equipUpgradeErrorMaterial, fmt.Errorf("op2135 insufficient material %d: have %d need %d", item, total, need))
		}
		remaining := need
		for _, row := range rows {
			if remaining == 0 {
				break
			}
			take := uint64(row.Quantity)
			if take > remaining {
				take = remaining
			}
			deltas = append(deltas, characters.StackableDelta{
				Slot:     row.Slot,
				Template: item,
				Before:   row.Quantity,
				After:    row.Quantity - uint32(take),
			})
			remaining -= take
		}
	}
	out.Materials = deltas
	out.GoldCost = goldCost
	out.GoldAfter = gold - goldCost
	response := equipUpgradeSuccessPayload(req.Slot, resultItem)
	result, err := e.store.CommitEquipmentUpgradeOnce(ctx, characters.EquipmentUpgradeCommit{
		CharacterID:        role.ID,
		OperationKey:       out.Key,
		RequestHash:        hash[:],
		Response:           response,
		TargetItemID:       target.ID,
		TargetTemplate:     target.Template,
		ResultTemplate:     resultItem,
		TargetSpace:        req.Space,
		TargetSlot:         req.Slot,
		TargetBefore:       stateBefore,
		TargetAfter:        stateAfter,
		ClearRandomOptions: clearRandomOptions,
		Stackables:         deltas,
		GoldBefore:         gold,
		GoldCost:           goldCost,
	})
	if err != nil {
		out.Materials = nil
		return fail("failed", equipUpgradeErrorGeneric, fmt.Errorf("op2135 commit failed: %w", err))
	}
	if result.Replayed {
		out.Status = "replay"
		out.Replayed = true
		out.Response = append([]byte(nil), result.Response...)
		return out
	}
	out.Status = "ok"
	out.Committed = true
	out.Response = response
	return out
}

func defaultEquipUpgradeState(slot uint16, template uint32, durability uint16, experience uint64) []byte {
	state := make([]byte, 212)
	binary.LittleEndian.PutUint16(state[0:2], slot)
	binary.LittleEndian.PutUint32(state[2:6], template)
	binary.LittleEndian.PutUint16(state[11:13], durability)
	binary.LittleEndian.PutUint64(state[167:175], experience)
	return state
}

var equipUpgradeWornSlotTypes = map[uint16]string{
	12: "[weapon]",
	14: "[coat]",
	15: "[shoulder]",
	16: "[pants]",
	17: "[shoes]",
	18: "[waist]",
	19: "[amulet]",
	20: "[wrist]",
	21: "[ring]",
	22: "[support]",
	23: "[magic stone]",
	25: "[earring]",
}

func equipUpgradeWornSlotType(slot uint16) (string, bool) {
	t, ok := equipUpgradeWornSlotTypes[slot]
	return t, ok
}

var equipUpgradeProfessionJobs = map[byte]string{
	0: "[swordman]",
	1: "[fighter]",
	2: "[gunner]",
	3: "[mage]",
	4: "[priest]",
}

func equipUpgradeJobAllowed(profession byte, jobs []string) bool {
	if len(jobs) == 0 {
		return false
	}
	want, ok := equipUpgradeProfessionJobs[profession]
	for _, job := range jobs {
		if strings.EqualFold(job, "[all]") || (ok && strings.EqualFold(job, want)) {
			return true
		}
	}
	return false
}
