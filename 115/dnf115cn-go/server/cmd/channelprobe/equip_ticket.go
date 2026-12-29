package main

import (
	"context"
	"crypto/rand"
	"crypto/sha256"
	"encoding/binary"
	"encoding/hex"
	"errors"
	"fmt"
	"math/big"
	"strings"
	"time"

	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
)

const commandUpgradeTicket uint16 = 80

type upgradeTicketRequest struct {
	Mode           byte
	TargetSpace    byte
	TargetSlot     int16
	TargetItem     uint32
	SourceSpace    byte
	SourceSlot     int16
	ProtectionSlot int16
	NameExtent     int32
	Safe           bool
}

type upgradeTicketRoller func(max int) (int, error)

type selectedUpgradeProtection struct {
	Slot     uint16
	Template uint32
	Quantity uint32
	Rule     catalog.ProtectionRule
	Expiry   uint32
}

type upgradeTicketOutcome struct {
	Committed            bool
	Replayed             bool
	Rejected             bool
	Unsupported          bool
	Failed               bool
	Request              upgradeTicketRequest
	Response             []byte
	Key                  string
	RequestHash          string
	Mode                 byte
	SourceSlot           int16
	SourceItem           uint32
	SourceBefore         uint32
	Remaining            uint32
	ProtectionSlot       int16
	ProtectionItem       uint32
	ProtectionBefore     uint32
	ConsumedProtection   int16
	Method               byte
	PreviousLevel        byte
	NewLevel             byte
	FailureResult        byte
	OutputFailureResult  byte
	Won                  bool
	Chance               int
	Roll                 int
	TargetSpace          byte
	TargetSlot           int16
	TargetItem           uint32
	Gold                 uint32
	Growth               gamewire.GrowthState
	TargetState          []byte
	Destroyed            bool
	Err                  string
	SelectedProtection   uint32
	Paid                 bool
	Safe                 bool
	ChanceBase           int
	PotionItem           uint32
	PotionBonus          int
	GoldBefore           uint32
	GoldCost             uint32
	FailureCounterBefore byte
	FailureCounterAfter  byte
	MaterialCount        uint32
	Rewards              []gamewire.UpgradeTicketReward
}

func parseUpgradeTicketRequest(plain []byte) (upgradeTicketRequest, error) {
	var req upgradeTicketRequest
	if len(plain) < 24 || len(plain)%4 != 0 {
		return req, fmt.Errorf("op80 request length %d is not 24+ aligned", len(plain))
	}
	num := int(int32(binary.LittleEndian.Uint32(plain[13:17])))
	if num < 0 || num > 4096 {
		return req, fmt.Errorf("op80 name extent %d out of range", num)
	}
	if len(plain) != ((22 + num + 3) &^ 3) {
		return req, fmt.Errorf("op80 request length %d does not match name extent %d", len(plain), num)
	}
	if binary.LittleEndian.Uint32(plain[17+num:21+num]) != 0xffffffff {
		return req, fmt.Errorf("op80 target extension marker is not -1")
	}
	if plain[21+num] > 1 {
		return req, fmt.Errorf("op80 safe byte %d out of range", plain[21+num])
	}
	for i := 22 + num; i < len(plain); i++ {
		if plain[i] != 0 {
			return req, fmt.Errorf("op80 padding byte %d is %d (want 0)", i, plain[i])
		}
	}
	req.Mode = plain[0]
	req.TargetSpace = plain[1]
	req.TargetSlot = int16(binary.LittleEndian.Uint16(plain[2:4]))
	req.TargetItem = binary.LittleEndian.Uint32(plain[4:8])
	req.SourceSpace = plain[8]
	req.SourceSlot = int16(binary.LittleEndian.Uint16(plain[9:11]))
	req.ProtectionSlot = int16(binary.LittleEndian.Uint16(plain[11:13]))
	req.NameExtent = int32(num)
	req.Safe = plain[21+num] != 0
	return req, nil
}

func upgradeTicketOperationKey(roleID int64, frameSequence uint16, hash []byte) string {
	n := 8
	if len(hash) < n {
		n = len(hash)
	}
	return fmt.Sprintf("upgrade-ticket:%d:%d:%x", roleID, frameSequence, hash[:n])
}

func defaultUpgradeTicketRoller(max int) (int, error) {
	if max <= 0 {
		return 0, fmt.Errorf("invalid roll bound %d", max)
	}
	n, err := rand.Int(rand.Reader, big.NewInt(int64(max)))
	if err != nil {
		return 0, err
	}
	return int(n.Int64()), nil
}

func upgradeTicketVirtualStackState(item characters.Item) []byte {
	state := make([]byte, 212)
	binary.LittleEndian.PutUint32(state[2:6], item.Template)
	binary.LittleEndian.PutUint32(state[6:10], item.Quantity)
	return state
}

func upgradeTicketStackExpiry(state []byte) uint32 {
	if len(state) != 212 {
		return 0
	}
	return binary.LittleEndian.Uint32(state[56:60])
}

func rejectUpgrade(out upgradeTicketOutcome, unsupported bool, format string, args ...any) upgradeTicketOutcome {
	out.Response = gamewire.EncodeUpgradeTicketFailure(gamewire.UpgradeTicketFailureCode)
	out.Err = fmt.Sprintf(format, args...)
	out.Committed = false
	out.Replayed = false
	if unsupported {
		out.Unsupported = true
		out.Rejected = false
	} else {
		out.Rejected = true
		out.Unsupported = false
	}
	return out
}

func failUpgrade(out upgradeTicketOutcome, format string, args ...any) upgradeTicketOutcome {
	out.Response = gamewire.EncodeUpgradeTicketFailure(gamewire.UpgradeTicketFailureCode)
	out.Err = fmt.Sprintf(format, args...)
	out.Failed = true
	out.Rejected = false
	out.Unsupported = false
	return out
}

func fillUpgradeOutcomeFromReceipt(out *upgradeTicketOutcome, receipt []byte) {
	if len(receipt) < 4 {
		return
	}
	if len(receipt) >= 44 && receipt[0] == 1 {
		out.Mode = receipt[1]
		out.SourceSlot = int16(binary.LittleEndian.Uint16(receipt[2:4]))
		out.Remaining = binary.LittleEndian.Uint32(receipt[4:8])
		out.ConsumedProtection = int16(binary.LittleEndian.Uint16(receipt[8:10]))
		out.Method = receipt[10]
		out.PreviousLevel = receipt[11]
		out.OutputFailureResult = receipt[12]
		out.FailureResult = receipt[12]
		out.Won = receipt[12] == 0
		out.NewLevel = receipt[13]
		out.TargetSpace = receipt[14]
		out.TargetSlot = int16(binary.LittleEndian.Uint16(receipt[15:17]))
		out.Destroyed = receipt[12] == 3
		if out.Destroyed && len(receipt) >= 20 {
			n := int(receipt[19])
			if 20+10*n <= len(receipt) {
				for i := 0; i < n; i++ {
					p := 20 + 10*i
					out.Rewards = append(out.Rewards, gamewire.UpgradeTicketReward{
						Slot:  int16(binary.LittleEndian.Uint16(receipt[p : p+2])),
						Item:  binary.LittleEndian.Uint32(receipt[p+2 : p+6]),
						Count: binary.LittleEndian.Uint32(receipt[p+6 : p+10]),
					})
				}
			}
		}
		if out.Method != 0 && len(receipt) >= 25 {
			out.Gold = binary.LittleEndian.Uint32(receipt[21:25])
		}
	}
}

func upgradeTicketFailureCounter(state []byte, level byte) byte {
	if len(state) != 212 || level < 4 || level > 13 {
		return 0
	}
	return state[175+int(level)-4]
}

func selectUpgradeProtection(cat *catalog.UpgradeTicketCatalog, items []characters.Item, req upgradeTicketRequest, sourceSlot uint16, sourceTemplate uint32, mode catalog.UpgradeMode, level byte, automatic bool, roleLevel int, job string, now time.Time) (*selectedUpgradeProtection, bool, error) {
	explicit := req.ProtectionSlot != -1
	if !explicit && !automatic {
		return nil, false, nil
	}
	if explicit {
		slot := int(req.ProtectionSlot)
		if slot < 0 || slot > 0x7fff {
			return nil, false, fmt.Errorf("Selected protection ticket is not usable")
		}
		ps := uint16(slot)
		if ps == sourceSlot {
			return nil, false, fmt.Errorf("Selected protection ticket is not usable")
		}
		for _, item := range items {
			if item.Space != 0 || item.Slot != ps || item.ID != 0 || item.Template == 0 {
				continue
			}
			script, err := cat.StackableScript(item.Template)
			if err != nil {
				continue
			}
			rule, ok, err := cat.ReadProtection(script, mode, level)
			if err != nil {
				if errors.Is(err, catalog.ErrUpgradeUnsupported) {
					return nil, true, err
				}
				return nil, false, fmt.Errorf("Selected protection ticket is not usable")
			}
			if !ok {
				return nil, false, fmt.Errorf("Selected protection ticket is not usable")
			}
			if err := cat.CheckStackableEligibility(script, roleLevel, job, item.Quantity, upgradeTicketVirtualStackState(item), now); err != nil {
				return nil, false, fmt.Errorf("Selected protection ticket is not usable")
			}
			return &selectedUpgradeProtection{Slot: ps, Template: item.Template, Quantity: item.Quantity, Rule: rule, Expiry: upgradeTicketStackExpiry(upgradeTicketVirtualStackState(item))}, false, nil
		}
		return nil, false, fmt.Errorf("Missing selected protection ticket")
	}
	// Automatic selection: only portable tickets arrive here. Priority is
	// (!Super, expiry, slot), with 0/0xffffffff expiry treated as far future.
	var best *selectedUpgradeProtection
	bestSuper := false
	bestExpiry := int64(0xfffffffffffffff)
	bestSlot := 0x7fff
	for _, item := range items {
		if item.Space != 0 || item.ID != 0 || item.Template == 0 || item.Slot == sourceSlot || item.Template == sourceTemplate {
			continue
		}
		if !cat.HasStackable(item.Template) {
			continue
		}
		script, err := cat.StackableScript(item.Template)
		if err != nil {
			continue
		}
		rule, ok, err := cat.ReadProtection(script, mode, level)
		if err != nil {
			if errors.Is(err, catalog.ErrUpgradeUnsupported) {
				return nil, true, err
			}
			continue
		}
		if !ok {
			continue
		}
		if err := cat.CheckStackableEligibility(script, roleLevel, job, item.Quantity, upgradeTicketVirtualStackState(item), now); err != nil {
			continue
		}
		exp := upgradeTicketStackExpiry(upgradeTicketVirtualStackState(item))
		expKey := int64(exp)
		if exp == 0 || exp == 0xffffffff {
			expKey = 0xfffffffffffffff
		}
		if best == nil ||
			(!rule.Super && bestSuper) ||
			(rule.Super == bestSuper && expKey < bestExpiry) ||
			(rule.Super == bestSuper && expKey == bestExpiry && item.Slot < uint16(bestSlot)) {
			best = &selectedUpgradeProtection{Slot: item.Slot, Template: item.Template, Quantity: item.Quantity, Rule: rule, Expiry: exp}
			bestSuper = rule.Super
			bestExpiry = expKey
			bestSlot = int(item.Slot)
		}
	}
	return best, false, nil
}

func processUpgradeTicket80(ctx context.Context, store *characters.Store, cat *catalog.UpgradeTicketCatalog, roleID int64, roleLevel int, job string, plain []byte, frameSequence uint16, now time.Time, rollFn upgradeTicketRoller) upgradeTicketOutcome {
	out := upgradeTicketOutcome{ConsumedProtection: -1, TargetSpace: 0, TargetSlot: -1, ProtectionSlot: -1}
	req, err := parseUpgradeTicketRequest(plain)
	if err != nil {
		return rejectUpgrade(out, false, "%v", err)
	}
	out.Request = req
	out.Mode = req.Mode
	out.TargetSpace = req.TargetSpace
	out.TargetSlot = req.TargetSlot
	out.TargetItem = req.TargetItem
	out.SourceSlot = req.SourceSlot
	out.ProtectionSlot = req.ProtectionSlot
	hash := sha256.Sum256(plain)
	out.RequestHash = hex.EncodeToString(hash[:])
	key := upgradeTicketOperationKey(roleID, frameSequence, hash[:])
	out.Key = key
	if store == nil {
		return failUpgrade(out, "store unavailable")
	}
	if cached, hit, err := store.LookupItemUseReplay(ctx, roleID, key, hash[:]); err != nil {
		return failUpgrade(out, "replay lookup: %v", err)
	} else if hit {
		out.Committed = true
		out.Replayed = true
		out.Response = cached
		fillUpgradeOutcomeFromReceipt(&out, cached)
		out.TargetSpace = req.TargetSpace
		out.TargetSlot = req.TargetSlot
		out.TargetItem = req.TargetItem
		return out
	}
	if req.Mode > 1 {
		return rejectUpgrade(out, false, "op80 mode %d out of range", req.Mode)
	}
	if req.TargetSpace != 0 && req.TargetSpace != 3 {
		return rejectUpgrade(out, false, "op80 target space %d (want 0 or 3)", req.TargetSpace)
	}
	if req.TargetSlot < 0 || req.SourceSlot < 0 || req.SourceSpace != 0 || req.ProtectionSlot < -1 {
		return rejectUpgrade(out, false, "op80 invalid slot/space fields")
	}
	if cat == nil {
		return rejectUpgrade(out, false, "upgrade ticket catalog unavailable (start with -pvf-path)")
	}
	items, err := store.Items(ctx, roleID)
	if err != nil {
		return failUpgrade(out, "load items: %v", err)
	}
	source, ok := findSlotItem(items, 0, uint16(req.SourceSlot))
	if !ok || source.ID != 0 || source.Template == 0 {
		if int(req.SourceSlot) >= 363 {
			return rejectUpgrade(out, true, "shared-material paid upgrade source slot %d not implemented", req.SourceSlot)
		}
		if req.Safe {
			return rejectUpgrade(out, false, "Safe upgrade requires an owned safe upgrade material")
		}
		return rejectUpgrade(out, false, "Missing owned upgrade ticket at slot %d", req.SourceSlot)
	}
	out.SourceItem = source.Template
	out.SourceBefore = source.Quantity
	out.Safe = req.Safe
	if source.Quantity == 0 {
		return rejectUpgrade(out, false, "Missing owned upgrade ticket quantity is zero")
	}
	paid := cat.IsPaidMaterial(catalog.UpgradeMode(req.Mode), source.Template, req.Safe)
	out.Paid = paid
	if req.Safe && !paid {
		return rejectUpgrade(out, false, "Safe upgrade requires safe upgrade material (got %d)", source.Template)
	}
	if req.Mode <= 1 && !paid {
		if otherMode := catalog.UpgradeMode(1 - req.Mode); cat.IsPaidMaterial(otherMode, source.Template, req.Safe) {
			return rejectUpgrade(out, false, "Paid upgrade material %d does not match mode %d", source.Template, req.Mode)
		}
	}
	target, ok := findSlotItem(items, req.TargetSpace, uint16(req.TargetSlot))
	if !ok || target.ID <= 0 {
		return rejectUpgrade(out, false, "Missing owned upgrade target")
	}
	if target.Template != req.TargetItem {
		return rejectUpgrade(out, false, "Upgrade target template %d does not match request %d", target.Template, req.TargetItem)
	}
	if len(target.State) != 0 && len(target.State) != 212 {
		return rejectUpgrade(out, false, "Upgrade target state length %d", len(target.State))
	}
	targetBefore := make([]byte, 212)
	if len(target.State) == 212 {
		copy(targetBefore, target.State)
	} else {
		base := gamewire.EquipmentRecord(target.Slot, target.Template, target.Durability)
		copy(targetBefore, base[:])
	}
	// The 212-byte stored state is keyed by items.id and may carry a stale
	// slot/durability after the item moved. Overlay only those live identity
	// columns exactly like CommitUpgradeTicketOnce does; never overlay
	// item_random_options here (those are read-side projections only).
	binary.LittleEndian.PutUint16(targetBefore[0:2], target.Slot)
	binary.LittleEndian.PutUint32(targetBefore[2:6], target.Template)
	binary.LittleEndian.PutUint16(targetBefore[11:13], target.Durability)
	binary.LittleEndian.PutUint32(targetBefore[6:10], 0)
	var targetRec gamewire.ItemRecord
	copy(targetRec[:], targetBefore)
	growth, err := targetRec.Growth()
	if err != nil {
		return rejectUpgrade(out, false, "target growth state: %v", err)
	}
	out.PreviousLevel = growth.Reinforcement
	out.Growth = growth

	var ticketScript catalog.Script
	actionTag := ""
	isPortable := false
	if !paid {
		s, err := cat.StackableScript(source.Template)
		if err != nil {
			return rejectUpgrade(out, false, "ticket script %d unavailable: %v", source.Template, err)
		}
		ticketScript = s
		actionTag, isPortable = catalog.PortableAction(ticketScript)
	}
	equipRule, err := cat.EquipmentRule(target.Template)
	if err != nil {
		return rejectUpgrade(out, false, "%v", err)
	}
	if paid && req.Safe && req.ProtectionSlot != -1 {
		return rejectUpgrade(out, false, "Safe upgrade cannot use a protection ticket")
	}
	automaticProtection := isPortable
	if paid {
		automaticProtection = !req.Safe
	}
	protection, protUnsupported, err := selectUpgradeProtection(cat, items, req, uint16(req.SourceSlot), source.Template, catalog.UpgradeMode(req.Mode), growth.Reinforcement, automaticProtection, roleLevel, job, now)
	if err != nil {
		if protUnsupported || errors.Is(err, catalog.ErrUpgradeUnsupported) {
			return rejectUpgrade(out, true, "%v", err)
		}
		return rejectUpgrade(out, false, "%v", err)
	}
	if protection != nil && !isPortable && !paid {
		return rejectUpgrade(out, false, "Fixed tickets do not use protection")
	}
	if protection != nil {
		out.SelectedProtection = protection.Template
		out.ProtectionItem = protection.Template
		out.ProtectionBefore = protection.Quantity
	}

	var rule catalog.UpgradeTicketRule
	var step *catalog.UpgradeStep
	var quote *catalog.PaidUpgradeQuote
	method := byte(1)
	if paid {
		method = 0
		q, qerr := cat.RequirePaid(catalog.UpgradeMode(req.Mode), growth.Reinforcement, equipRule, true, req.Safe, upgradeTicketFailureCounter(targetBefore, growth.Reinforcement))
		if qerr != nil {
			return rejectUpgrade(out, false, "%v", qerr)
		}
		quote = &q
		st := catalog.UpgradeStep{FailureWeight: q.Outcome.FailureWeight, Penalty: q.Outcome.Penalty, Decrease: q.Outcome.Decrease}
		step = &st
		rule.Mode = catalog.UpgradeMode(req.Mode)
		rule.Level = growth.Reinforcement + 1
		out.FailureCounterBefore = upgradeTicketFailureCounter(targetBefore, growth.Reinforcement)
	} else if isPortable {
		method = 0
		var st catalog.UpgradeStep
		if strings.Contains(actionTag, "amplify") {
			st, rule, err = cat.RequirePortableAmplify(ticketScript, growth.Reinforcement, protection != nil)
		} else {
			st, rule, err = cat.RequirePortableReinforce(ticketScript, growth.Reinforcement, equipRule.Type == "[weapon]", protection != nil)
		}
		if err != nil {
			if errors.Is(err, catalog.ErrUpgradeUnsupported) {
				return rejectUpgrade(out, true, "%v", err)
			}
			return rejectUpgrade(out, false, "%v", err)
		}
		step = &st
	} else {
		rule, err = cat.ParseFixedRule(ticketScript)
		if err != nil {
			return rejectUpgrade(out, false, "%v", err)
		}
	}
	if rule.Mode != catalog.UpgradeMode(req.Mode) {
		return rejectUpgrade(out, false, "Ticket mode %d does not match request mode %d", rule.Mode, req.Mode)
	}
	if !paid {
		if ms := catalog.CooldownMilliseconds(ticketScript); ms > 0 {
			return rejectUpgrade(out, true, "ticket cooldown %dms not implemented", ms)
		}
		if err := cat.CheckStackableEligibility(ticketScript, roleLevel, job, source.Quantity, upgradeTicketVirtualStackState(source), now); err != nil {
			return rejectUpgrade(out, false, "%v", err)
		}
		if err := cat.RequireTicketTarget(ticketScript, rule, equipRule); err != nil {
			return rejectUpgrade(out, false, "%v", err)
		}
		if isPortable {
			if err := catalog.RequirePortableTargetExtra(ticketScript, equipRule, strings.Contains(actionTag, "amplify")); err != nil {
				return rejectUpgrade(out, false, "%v", err)
			}
		}
	} else if source.Quantity < quote.Count {
		return rejectUpgrade(out, false, "Paid upgrade material quantity %d is below required %d", source.Quantity, quote.Count)
	}
	if req.Mode == 0 {
		if growth.AmplifyType != 0 || growth.AmplifyValue != 0 {
			return rejectUpgrade(out, false, "Ticket does not match the target amplification state")
		}
	} else if growth.AmplifyType < 1 || growth.AmplifyType > 4 || growth.AmplifyValue == 0 {
		return rejectUpgrade(out, false, "Ticket does not match the target amplification state")
	}
	if growth.Reinforcement >= rule.Level {
		return rejectUpgrade(out, false, "Ticket would not increase the target level")
	}

	denominator := 100
	chance := rule.Percent
	if paid || isPortable {
		denominator = 100000
		base := 100000 - step.FailureWeight
		out.ChanceBase = base
		chance = base
		// 2C: portable and paid (non-safe) use the active potion bonus; fixed
		// tickets and paid Safe never read/consume the potion bonus.
		if !req.Safe {
			eff, found, potionErr := store.ActiveUpgradePotion(ctx, roleID, req.Mode, now.UnixMilli())
			if potionErr != nil {
				return failUpgrade(out, "read active upgrade potion: %v", potionErr)
			}
			if found {
				out.PotionItem = eff.Item
				out.PotionBonus = eff.Bonus
				chance += eff.Bonus
				if chance > 100000 {
					chance = 100000
				}
			}
		}
	}
	if paid {
		goldBefore, goldErr := store.Gold(ctx, roleID)
		if goldErr != nil {
			return failUpgrade(out, "read gold: %v", goldErr)
		}
		if goldBefore < quote.Gold {
			return rejectUpgrade(out, false, "Not enough gold: have %d need %d", goldBefore, quote.Gold)
		}
		out.GoldBefore = goldBefore
		out.GoldCost = quote.Gold
	}
	if rollFn == nil {
		rollFn = defaultUpgradeTicketRoller
	}
	roll, err := rollFn(denominator)
	if err != nil {
		return failUpgrade(out, "roll: %v", err)
	}
	if roll < 0 || roll >= denominator {
		return failUpgrade(out, "roll %d out of range 0..%d", roll, denominator)
	}
	out.Roll = roll
	out.Chance = chance
	won := roll < chance
	out.Won = won

	previous := growth.Reinforcement
	final := previous
	if step != nil && !won && step.Penalty == 2 {
		if int(final) > int(step.Decrease) {
			final = byte(int(final) - int(step.Decrease))
		} else {
			final = 0
		}
	}
	protectTriggered := false
	if !won && protection != nil {
		// 依据（不改规则）：阶段4 A 复核 ref 的 Cn115UpgradeTickets.cs:157-169，
		// flag6 = !won && protection != null && (step.Penalty == 3 || (protection.Super && b < protection.Floor))。
		// 原版 10007370 是旧式 [amplify protect equipment]（Super=false, Floor=0），
		// 只有 amplify 第11行（+11→+12）penalty=3 才触发；第10行（+10→+11）penalty=2/decrease=10
		// 属于正常回退不消耗保护券。该结论与 PVF amplify 表、蓝本一致，阶段4 DSH 判定不改规则。
		penalty3 := step != nil && step.Penalty == 3
		if penalty3 || (protection.Rule.Super && final < protection.Rule.Floor) {
			protectTriggered = true
			final = protection.Rule.Floor
		}
	}
	newLevel := final
	if won {
		if paid {
			newLevel = previous + 1
		} else {
			newLevel = rule.Level
		}
	}
	failureArg := byte(1)
	if step != nil {
		failureArg = step.Penalty
	}
	if protectTriggered {
		failureArg = 2
	}
	destroyed := !won && step != nil && step.Penalty == 3 && !protectTriggered
	if destroyed {
		if !paid {
			return rejectUpgrade(out, true, "portable destructive upgrade compensation not implemented")
		}
		if req.Safe {
			return rejectUpgrade(out, true, "paid safe destructive outcome unsupported")
		}
	}
	growth.Reinforcement = newLevel
	newRec := targetRec
	if err := newRec.ApplyGrowth(growth); err != nil {
		return rejectUpgrade(out, false, "apply growth: %v", err)
	}
	targetAfter := append([]byte(nil), newRec[:]...)
	if destroyed {
		copy(targetAfter, targetBefore)
	}
	if paid && req.Safe && previous >= 4 && previous <= 13 {
		idx := 175 + int(previous) - 4
		if won {
			targetAfter[idx] = 0
		} else {
			next := int(targetAfter[idx]) + int(quote.FailureIncrement)
			if next > 255 {
				next = 255
			}
			targetAfter[idx] = byte(next)
		}
		out.FailureCounterAfter = targetAfter[idx]
	}
	out.NewLevel = newLevel
	out.Growth = growth
	out.TargetState = targetAfter
	out.Method = method
	out.FailureResult = failureArg
	if won {
		out.OutputFailureResult = 0
	} else {
		out.OutputFailureResult = failureArg
	}

	consume := uint32(1)
	if paid {
		consume = quote.Count
		if source.Quantity < consume {
			return rejectUpgrade(out, false, "Paid upgrade material quantity %d is below required %d", source.Quantity, consume)
		}
	}
	out.MaterialCount = consume
	remaining := source.Quantity - consume
	consumedProtection := int16(-1)
	stackables := []characters.StackableDelta{{Slot: uint16(req.SourceSlot), Template: source.Template, Before: source.Quantity, After: remaining}}
	if protectTriggered && protection != nil {
		consumedProtection = int16(protection.Slot)
		protBefore := protection.Quantity
		if protBefore == 0 {
			return rejectUpgrade(out, false, "Selected protection ticket has zero quantity")
		}
		stackables = append(stackables, characters.StackableDelta{Slot: protection.Slot, Template: protection.Template, Before: protBefore, After: protBefore - 1})
	}
	var rewards []gamewire.UpgradeTicketReward
	var grants []characters.StackableGrant
	if destroyed {
		colorless, colorlessErr := cat.DestructionColorless(target.Template)
		if colorlessErr != nil {
			return rejectUpgrade(out, false, "destruction colorless: %v", colorlessErr)
		}
		bonusItem, bonusCount, bonusErr := cat.DestructionBonus(catalog.UpgradeMode(req.Mode), previous, equipRule)
		if bonusErr != nil {
			return rejectUpgrade(out, false, "destruction bonus: %v", bonusErr)
		}
		type destructionReward struct {
			item  uint32
			count uint32
		}
		planned := []destructionReward{{item: colorless.Template, count: colorless.Count}}
		if bonusCount > 0 {
			planned = append(planned, destructionReward{item: bonusItem, count: bonusCount})
		}
		// Post-deduction bag state: payment/protection stack deltas are applied
		// before rewards, so the colorless reward can merge into the remaining
		// 3037 paid-material stack (or reuse a slot emptied by the deduction).
		type stackState struct {
			template uint32
			quantity uint32
		}
		stacks := make(map[uint16]stackState)
		occupied := make(map[uint16]bool)
		for _, it := range items {
			if it.Space != 0 {
				continue
			}
			occupied[it.Slot] = true
			if it.ID == 0 && it.Template != 0 {
				stacks[it.Slot] = stackState{template: it.Template, quantity: it.Quantity}
			}
		}
		for _, d := range stackables {
			delete(stacks, d.Slot)
			if d.After > 0 {
				stacks[d.Slot] = stackState{template: d.Template, quantity: d.After}
				occupied[d.Slot] = true
			} else {
				delete(occupied, d.Slot)
			}
		}
		for _, plan := range planned {
			if plan.item == 0 || plan.count == 0 {
				return rejectUpgrade(out, false, "destruction reward is empty")
			}
			def, ok := cat.StackableDef(plan.item)
			if !ok || !def.Stackable || def.Kind == "" {
				return rejectUpgrade(out, true, "destruction reward item %d is not a stackable item", plan.item)
			}
			lo, hi, rangeOK := catalog.StackableSlotRange(def.Kind)
			if !rangeOK {
				return rejectUpgrade(out, true, "destruction reward item %d kind %q has no bag page", plan.item, def.Kind)
			}
			limit := catalog.EffectiveStackLimit(def.StackLimit)
			if plan.count > limit {
				return rejectUpgrade(out, false, "destruction reward count %d exceeds stack limit %d", plan.count, limit)
			}
			mergeSlot := -1
			var mergeBefore uint32
			for slot, st := range stacks {
				if slot < lo || slot > hi || st.template != plan.item {
					continue
				}
				if uint64(st.quantity)+uint64(plan.count) > uint64(limit) {
					continue
				}
				if mergeSlot < 0 || int(slot) < mergeSlot {
					mergeSlot = int(slot)
					mergeBefore = st.quantity
				}
			}
			if mergeSlot >= 0 {
				st := stacks[uint16(mergeSlot)]
				st.quantity += plan.count
				stacks[uint16(mergeSlot)] = st
				grants = append(grants, characters.StackableGrant{
					Slot: uint16(mergeSlot), Template: plan.item, Before: mergeBefore,
					Quantity: plan.count, Merge: true,
				})
				rewards = append(rewards, gamewire.UpgradeTicketReward{Slot: int16(mergeSlot), Item: plan.item, Count: plan.count})
				continue
			}
			free := -1
			for slot := int(lo); slot <= int(hi); slot++ {
				if !occupied[uint16(slot)] {
					free = slot
					break
				}
			}
			if free < 0 {
				return rejectUpgrade(out, false, "No room for destruction reward item %d in bag page %q slots %d..%d", plan.item, def.Kind, lo, hi)
			}
			slot := uint16(free)
			occupied[slot] = true
			stacks[slot] = stackState{template: plan.item, quantity: plan.count}
			grants = append(grants, characters.StackableGrant{
				Slot: slot, Template: plan.item, Quantity: plan.count, Merge: false,
			})
			rewards = append(rewards, gamewire.UpgradeTicketReward{Slot: int16(slot), Item: plan.item, Count: plan.count})
		}
	}
	var ext [12]byte
	if isPortable {
		ext, err = gamewire.UpgradeTicketResultExtension(targetBefore)
		if err != nil {
			return rejectUpgrade(out, false, "state extension: %v", err)
		}
	} else if paid {
		ext, err = gamewire.UpgradeTicketResultExtension(targetAfter)
		if err != nil {
			return rejectUpgrade(out, false, "state extension: %v", err)
		}
	}
	var gold uint32
	if method != 0 {
		gold, err = store.Gold(ctx, roleID)
		if err != nil {
			return failUpgrade(out, "read gold: %v", err)
		}
	}
	out.Gold = gold
	var trailer [5]byte
	response, err := gamewire.EncodeUpgradeTicketSuccess(gamewire.UpgradeTicketResultInput{
		Mode:                   req.Mode,
		SourceSlot:             req.SourceSlot,
		Remaining:              remaining,
		ConsumedProtectionSlot: consumedProtection,
		Method:                 method,
		PreviousLevel:          previous,
		Won:                    won,
		FailureResult:          failureArg,
		NewLevel:               newLevel,
		TargetSpace:            req.TargetSpace,
		TargetSlot:             req.TargetSlot,
		Gold:                   gold,
		StateExtension:         ext,
		Trailer:                trailer,
		Rewards:                rewards,
	})
	if err != nil {
		return failUpgrade(out, "encode response: %v", err)
	}
	out.Remaining = remaining
	out.ConsumedProtection = consumedProtection
	commit := characters.UpgradeTicketCommit{
		CharacterID:     roleID,
		OperationKey:    key,
		RequestHash:     hash[:],
		Response:        response,
		TargetItemID:    target.ID,
		TargetTemplate:  target.Template,
		TargetSpace:     req.TargetSpace,
		TargetSlot:      uint16(req.TargetSlot),
		TargetBefore:    targetBefore,
		TargetAfter:     targetAfter,
		Stackables:      stackables,
		DestroyTarget:   destroyed,
		StackableGrants: grants,
	}
	if paid && quote.Gold > 0 {
		commit.GoldCost = quote.Gold
		commit.GoldBefore = out.GoldBefore
	}
	res, err := store.CommitUpgradeTicketOnce(ctx, commit)
	if err != nil {
		return failUpgrade(out, "commit: %v", err)
	}
	out.Response = res.Response
	if res.Replayed {
		out.Committed = true
		out.Replayed = true
		fillUpgradeOutcomeFromReceipt(&out, res.Response)
		return out
	}
	out.Committed = true
	out.Destroyed = destroyed
	out.Rewards = rewards
	return out
}
