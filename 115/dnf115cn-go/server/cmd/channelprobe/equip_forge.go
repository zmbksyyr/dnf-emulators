package main

import (
	"context"
	"crypto/sha256"
	"encoding/binary"
	"encoding/hex"
	"fmt"
	"strings"
	"time"

	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
)

const commandEquipForge uint16 = 430

type forge430Request struct {
	Space         byte
	Slot          int16
	Item          uint32
	MaterialSlot  int16
	NameExtent    int32
	Mode          byte
	MaterialSpace byte
}

type forge430Outcome struct {
	Committed      bool
	Replayed       bool
	Rejected       bool
	Failed         bool
	Request        forge430Request
	Response       []byte
	Key            string
	RequestHash    string
	Path           string
	PreviousLevel  byte
	NewLevel       byte
	Won            bool
	Roll           int
	Weight         int
	TargetSpace    byte
	TargetSlot     int16
	TargetItem     uint32
	TargetState    []byte
	MaterialSlot   int16
	MaterialItem   uint32
	MaterialBefore uint32
	Remaining      uint32
	Err            string
}

func parseForge430(plain []byte) (forge430Request, error) {
	var req forge430Request
	if len(plain) < 16 || len(plain)%4 != 0 {
		return req, fmt.Errorf("op430 request length %d is not 16+ aligned", len(plain))
	}
	num := int(int32(binary.LittleEndian.Uint32(plain[9:13])))
	if num < 0 || num > 4096 {
		return req, fmt.Errorf("op430 name extent %d out of range", num)
	}
	if len(plain) != ((15 + num + 3) &^ 3) {
		return req, fmt.Errorf("op430 request length %d does not match name extent %d", len(plain), num)
	}
	for i := 15 + num; i < len(plain); i++ {
		if plain[i] != 0 {
			return req, fmt.Errorf("op430 padding byte %d is %d (want 0)", i, plain[i])
		}
	}
	req.Space = plain[0]
	req.Slot = int16(binary.LittleEndian.Uint16(plain[1:3]))
	req.Item = binary.LittleEndian.Uint32(plain[3:7])
	req.MaterialSlot = int16(binary.LittleEndian.Uint16(plain[7:9]))
	req.NameExtent = int32(num)
	req.Mode = plain[13+num]
	req.MaterialSpace = plain[14+num]
	if req.Space != 0 && req.Space != 3 {
		return req, fmt.Errorf("Unsupported forging positions or mode: space %d", req.Space)
	}
	if req.Slot < 0 || req.MaterialSlot < 0 {
		return req, fmt.Errorf("Unsupported forging positions or mode: negative slot")
	}
	if req.Mode > 1 {
		return req, fmt.Errorf("Unsupported forging positions or mode: mode %d", req.Mode)
	}
	if req.MaterialSpace != 0 {
		return req, fmt.Errorf("Unsupported forging positions or mode: material space %d", req.MaterialSpace)
	}
	return req, nil
}

func forgeOperationKey(roleID int64, frameSequence uint16, hash []byte) string {
	n := 8
	if len(hash) < n {
		n = len(hash)
	}
	return fmt.Sprintf("forge:%d:%d:%x", roleID, frameSequence, hash[:n])
}

// forgeSuccessRefreshFrames builds the authoritative post-forge refresh frames
// for both worn (space 3) and bag (space 0) targets. The C# Cn115ForgingHandler
// blueprint calls RefreshAsync unconditionally after op430, so the basic565
// appearance frame (op2, 1200B for nine worn rows) must be emitted before the
// avatar detail/worn frames even when the forged weapon stays in the bag.
func forgeSuccessRefreshFrames(role characters.Role, items []characters.Item, actorDetail []byte, trees [2][]gamewire.Skill, xp uint64) ([]entryPacket, error) {
	basic, err := gamewire.UserInfoBasic565WithEquipment(uint16(role.ID), role.Name, role.Profession, role.Growth, role.Level, items)
	if err != nil {
		return nil, err
	}
	frames := []entryPacket{{
		Name: "actor_basic565_appearance_refreshed",
		Kind: 0,
		ID:   2,
		Body: basic,
	}}
	visual, err := avatarVisualRefreshPackets(role, items, actorDetail, trees, xp)
	if err != nil {
		return nil, err
	}
	return append(frames, visual...), nil
}

func rejectForge(out forge430Outcome, format string, args ...any) forge430Outcome {
	out.Response = gamewire.EncodeForgeFailure(gamewire.ForgeFailureCode)
	out.Err = fmt.Sprintf(format, args...)
	out.Rejected = true
	out.Failed = false
	out.Committed = false
	out.Replayed = false
	return out
}

func failForge(out forge430Outcome, format string, args ...any) forge430Outcome {
	out.Response = gamewire.EncodeForgeFailure(gamewire.ForgeFailureCode)
	out.Err = fmt.Sprintf(format, args...)
	out.Failed = true
	out.Rejected = false
	out.Committed = false
	return out
}

func fillForgeOutcomeFromReceipt(out *forge430Outcome, receipt []byte) {
	if len(receipt) >= 16 && receipt[0] == 1 {
		out.MaterialSlot = int16(binary.LittleEndian.Uint16(receipt[1:3]))
		out.Remaining = binary.LittleEndian.Uint32(receipt[3:7])
		out.PreviousLevel = receipt[7]
		out.Won = receipt[8] == 0
		out.NewLevel = receipt[9]
		out.TargetSpace = receipt[10]
		out.TargetSlot = int16(binary.LittleEndian.Uint16(receipt[11:13]))
	}
}

func checkForgeMaterialScript(script catalog.Script, roleLevel int, now time.Time) error {
	stackType := catalog.SectionTokens(script, "[stackable type]")
	if len(stackType) == 0 || stackType[0].Type != 6 || stackType[0].Text != "[material]" {
		return fmt.Errorf("Wrong forging material: not a [material] stackable")
	}
	if minCells := catalog.SectionTokens(script, "[minimum level]"); len(minCells) != 0 {
		if len(minCells) != 1 {
			return fmt.Errorf("Invalid forging material minimum level")
		}
		var minLevel int
		switch minCells[0].Type {
		case 0:
			minLevel = int(minCells[0].Value)
		case 2:
			minLevel = int(minCells[0].Number)
		default:
			return fmt.Errorf("Invalid forging material minimum level")
		}
		if minLevel < 0 || roleLevel < minLevel {
			return fmt.Errorf("Character level %d below forging material minimum %d", roleLevel, minLevel)
		}
	}
	if expCells := catalog.SectionTokens(script, "[expiration date]"); len(expCells) != 0 {
		if len(expCells) != 1 || expCells[0].Type != 6 {
			return fmt.Errorf("Invalid forging material expiration")
		}
		cst := time.FixedZone("CST", 8*3600)
		exp, err := time.ParseInLocation("2006-01-02 15:04:05", strings.TrimSpace(expCells[0].Text), cst)
		if err != nil {
			return fmt.Errorf("Invalid forging material expiration")
		}
		if now.After(exp) {
			return fmt.Errorf("Forging material expired")
		}
	}
	return nil
}

func processForge430(ctx context.Context, store *characters.Store, forge *catalog.ForgeCatalog, roleID int64, roleLevel int, job string, growth int, plain []byte, frameSequence uint16, now time.Time, rollFn upgradeTicketRoller) forge430Outcome {
	out := forge430Outcome{TargetSlot: -1, MaterialSlot: -1}
	req, err := parseForge430(plain)
	if err != nil {
		return rejectForge(out, "%v", err)
	}
	out.Request = req
	out.TargetSpace = req.Space
	out.TargetSlot = req.Slot
	out.TargetItem = req.Item
	out.MaterialSlot = req.MaterialSlot
	hash := sha256.Sum256(plain)
	out.RequestHash = hex.EncodeToString(hash[:])
	key := forgeOperationKey(roleID, frameSequence, hash[:])
	out.Key = key
	if store == nil {
		return failForge(out, "store unavailable")
	}
	if cached, hit, err := store.LookupItemUseReplay(ctx, roleID, key, hash[:]); err != nil {
		return failForge(out, "replay lookup: %v", err)
	} else if hit {
		out.Committed = true
		out.Replayed = true
		out.Response = cached
		fillForgeOutcomeFromReceipt(&out, cached)
		return out
	}
	if forge == nil {
		return rejectForge(out, "forge catalog unavailable (start with -pvf-path)")
	}
	items, err := store.Items(ctx, roleID)
	if err != nil {
		return failForge(out, "load items: %v", err)
	}
	target, ok := findSlotItem(items, req.Space, uint16(req.Slot))
	if !ok || target.ID <= 0 {
		return rejectForge(out, "Missing owned forging target")
	}
	if target.Template != req.Item {
		return rejectForge(out, "Forging instance mismatch: target template %d does not match request %d", target.Template, req.Item)
	}
	if len(target.State) != 0 && len(target.State) != 212 {
		return rejectForge(out, "Forging instance mismatch: target state length %d", len(target.State))
	}
	material, ok := findSlotItem(items, 0, uint16(req.MaterialSlot))
	if !ok || material.ID != 0 || material.Template == 0 {
		return rejectForge(out, "Missing owned forging material")
	}
	if material.Quantity == 0 {
		return rejectForge(out, "Invalid forging material instance: quantity zero")
	}
	targetBefore := make([]byte, 212)
	if len(target.State) == 212 {
		copy(targetBefore, target.State)
	} else {
		base := gamewire.EquipmentRecord(target.Slot, target.Template, target.Durability)
		copy(targetBefore, base[:])
	}
	binary.LittleEndian.PutUint16(targetBefore[0:2], target.Slot)
	binary.LittleEndian.PutUint32(targetBefore[2:6], target.Template)
	binary.LittleEndian.PutUint16(targetBefore[11:13], target.Durability)
	binary.LittleEndian.PutUint32(targetBefore[6:10], 0)
	before := targetBefore[87]
	out.PreviousLevel = before
	out.NewLevel = before

	equipRule, err := forge.EquipmentForgeRule(target.Template)
	if err != nil {
		return rejectForge(out, "Missing weapon PVF: %v", err)
	}
	if !equipRule.AllowsWeapon || int(before) > forge.Maximum {
		return rejectForge(out, "Forging requires a weapon and a level within the current PVF maximum")
	}
	materialScript, err := forge.StackableScript(material.Template)
	if err != nil {
		return rejectForge(out, "Missing forging material PVF: %v", err)
	}
	materialState := upgradeTicketVirtualStackState(material)
	out.MaterialItem = material.Template
	out.MaterialBefore = material.Quantity

	fixed := catalog.ForgeHasFixedTicket(materialScript)
	portable := !fixed && catalog.ForgeIsPortable(materialScript)
	var targetLevel byte
	var weight int
	var consume uint32
	switch {
	case fixed:
		fixedRule, rerr := forge.ParseFixedForgingTicket(materialScript)
		if rerr != nil {
			return rejectForge(out, "%v", rerr)
		}
		if int(fixedRule.Level) <= int(before) {
			return rejectForge(out, "Unsupported forging ticket or target level")
		}
		if err := forge.CheckConsumableEligibility(materialScript, true, roleLevel, job, growth, material.Quantity, materialState, now); err != nil {
			return rejectForge(out, "%v", err)
		}
		if err := catalog.CheckFixedTicketTarget(materialScript, fixedRule, equipRule); err != nil {
			return rejectForge(out, "%v", err)
		}
		if ms := catalog.CooldownMilliseconds(materialScript); ms > 0 {
			return rejectForge(out, "Forging cooldown %dms not implemented in this stage", ms)
		}
		targetLevel = fixedRule.Level
		weight = fixedRule.Weight
		consume = 1
		out.Path = "fixed"
	default:
		quote, qerr := forge.Quote(equipRule, int(before))
		if qerr != nil {
			return rejectForge(out, "%v", qerr)
		}
		if portable {
			portRule, perr := forge.ParsePortableForging(materialScript, int(before))
			if perr != nil {
				return rejectForge(out, "%v", perr)
			}
			if err := forge.CheckConsumableEligibility(materialScript, false, roleLevel, job, growth, material.Quantity, materialState, now); err != nil {
				return rejectForge(out, "%v", err)
			}
			if err := catalog.CheckPortableTarget(materialScript, portRule, equipRule, job, growth); err != nil {
				return rejectForge(out, "%v", err)
			}
			if ms := catalog.CooldownMilliseconds(materialScript); ms > 0 {
				return rejectForge(out, "Forging cooldown %dms not implemented in this stage", ms)
			}
			targetLevel = portRule.Level
			weight = portRule.Weight
			consume = 1
			out.Path = "portable"
		} else {
			if req.Mode != 0 || material.Template != quote.Item {
				return rejectForge(out, "Wrong forging material")
			}
			if err := checkForgeMaterialScript(materialScript, roleLevel, now); err != nil {
				return rejectForge(out, "%v", err)
			}
			targetLevel = before + 1
			weight = quote.SuccessWeight
			consume = quote.Count
			out.Path = "normal"
		}
	}
	if weight < 0 || weight > 10000 {
		return rejectForge(out, "invalid forging weight %d", weight)
	}
	if material.Quantity < consume {
		return rejectForge(out, "Insufficient forging material: have %d need %d", material.Quantity, consume)
	}
	if targetLevel <= before || int(targetLevel) > forge.Maximum || targetLevel > 127 {
		return rejectForge(out, "Forging target level %d out of range 1..%d", targetLevel, forge.Maximum)
	}
	if rollFn == nil {
		rollFn = defaultUpgradeTicketRoller
	}
	roll, err := rollFn(10000)
	if err != nil {
		return failForge(out, "roll: %v", err)
	}
	if roll < 0 || roll >= 10000 {
		return failForge(out, "Invalid forging roll")
	}
	won := roll < weight
	after := before
	if won {
		after = targetLevel
	}
	targetAfter := append([]byte(nil), targetBefore...)
	targetAfter[87] = after
	remaining := material.Quantity - consume
	response, err := gamewire.EncodeForgeSuccess(gamewire.ForgeResultInput{
		MaterialSlot: req.MaterialSlot,
		Remaining:    remaining,
		Before:       before,
		After:        after,
		Won:          won,
		Space:        req.Space,
		Slot:         req.Slot,
	})
	if err != nil {
		return failForge(out, "encode response: %v", err)
	}
	out.Weight = weight
	out.Roll = roll
	out.Won = won
	out.NewLevel = after
	out.Remaining = remaining
	out.TargetState = targetAfter
	res, err := store.CommitUpgradeTicketOnce(ctx, characters.UpgradeTicketCommit{
		CharacterID:    roleID,
		OperationKey:   key,
		RequestHash:    hash[:],
		Response:       response,
		TargetItemID:   target.ID,
		TargetTemplate: target.Template,
		TargetSpace:    req.Space,
		TargetSlot:     uint16(req.Slot),
		TargetBefore:   targetBefore,
		TargetAfter:    targetAfter,
		Stackables: []characters.StackableDelta{{
			Slot:     uint16(req.MaterialSlot),
			Template: material.Template,
			Before:   material.Quantity,
			After:    remaining,
		}},
	})
	if err != nil {
		// Optimistic target/material validation or replay conflicts roll back
		// the whole transaction; return the 4-byte exception receipt.
		return failForge(out, "commit: %v", err)
	}
	out.Response = res.Response
	if res.Replayed {
		out.Committed = true
		out.Replayed = true
		fillForgeOutcomeFromReceipt(&out, res.Response)
		return out
	}
	out.Committed = true
	return out
}
