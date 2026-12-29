package main

import (
	"context"
	"crypto/sha256"
	"encoding/binary"
	"fmt"
	"math/rand"
	"strings"
	"time"

	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
)

const (
	commandEquipAmplify   uint16 = 205
	investRequestBytes           = 32
	investTrailerBytes           = 5
	amplifyReasonDefault  byte   = 7
	amplifyReasonTraining byte   = 8
	randomInvestAction    byte   = 2
)

var packetTrailer = [5]byte{}

// investRequest is the decoded 32-byte op205 request from the 56.5.15.0
// client capture (stage-1 spec section 2.1).
type investRequest struct {
	TargetSpace int32
	Action      byte
	TargetSlot  int16
	TargetItem  uint32
	SourceSlot  int16
	SourceItem  uint32
	Option      byte
}

type amplifyLevelRoller func([]catalog.AmplifyLevel) (byte, error)

func defaultAmplifyLevelRoller(levels []catalog.AmplifyLevel) (byte, error) {
	rng := rand.New(rand.NewSource(time.Now().UnixNano()))
	return catalog.RollAmplifyLevel(levels, rng)
}

type investOutcome struct {
	Committed   bool
	Replayed    bool
	Request     investRequest
	Response    []byte
	Reason      byte
	Err         string
	Remaining   uint32
	Growth      gamewire.GrowthState
	OptionName  string
	Rarity      string
	Book        catalog.AmplifyBook
	SourceAfter characters.Item
	TargetAfter characters.Item
	TargetState []byte
}

func parseInvestRequest(plain []byte) (investRequest, error) {
	var req investRequest
	if len(plain) != investRequestBytes {
		return req, fmt.Errorf("op205 request length %d (want %d)", len(plain), investRequestBytes)
	}
	for i := 18; i < len(plain); i++ {
		if plain[i] != 0 {
			return req, fmt.Errorf("op205 trailer byte %d is %d (want 0)", i, plain[i])
		}
	}
	req.TargetSpace = int32(binary.LittleEndian.Uint32(plain[0:4]))
	if req.TargetSpace != 0 && req.TargetSpace != 3 {
		return req, fmt.Errorf("op205 target space %d (want 0 or 3)", req.TargetSpace)
	}
	req.Action = plain[4]
	req.TargetSlot = int16(binary.LittleEndian.Uint16(plain[5:7]))
	if req.TargetSlot < 0 {
		return req, fmt.Errorf("op205 negative target slot %d", req.TargetSlot)
	}
	req.TargetItem = binary.LittleEndian.Uint32(plain[7:11])
	req.SourceSlot = int16(binary.LittleEndian.Uint16(plain[11:13]))
	if req.SourceSlot <= 0 {
		return req, fmt.Errorf("op205 source slot %d (want >0)", req.SourceSlot)
	}
	req.SourceItem = binary.LittleEndian.Uint32(plain[13:17])
	if req.TargetItem == 0 || req.TargetItem == 0xffffffff {
		return req, fmt.Errorf("op205 invalid target item %d", req.TargetItem)
	}
	if req.SourceItem == 0 || req.SourceItem == 0xffffffff {
		return req, fmt.Errorf("op205 invalid source item %d", req.SourceItem)
	}
	req.Option = plain[17]
	if req.Option < 1 || req.Option > 4 {
		return req, fmt.Errorf("op205 option %d (want 1..4)", req.Option)
	}
	if req.TargetSpace == 0 && req.TargetSlot == req.SourceSlot {
		return req, fmt.Errorf("op205 target and source are the same bag slot")
	}
	return req, nil
}

func investRefusal(reason byte) []byte {
	return []byte{0, reason, 0}
}

// investSuccess encodes the 32-byte success reply (stage-1 spec section 2.5).
func investSuccess(req investRequest, remaining uint32, state gamewire.GrowthState, trailer []byte) ([]byte, error) {
	if len(trailer) != investTrailerBytes {
		return nil, fmt.Errorf("op205 trailer length %d (want %d)", len(trailer), investTrailerBytes)
	}
	if state.Reinforcement > 31 {
		return nil, fmt.Errorf("op205 reinforcement %d exceeds 31", state.Reinforcement)
	}
	out := make([]byte, investRequestBytes)
	out[0] = 1
	out[1] = req.Action
	binary.LittleEndian.PutUint16(out[2:4], uint16(req.SourceSlot))
	binary.LittleEndian.PutUint32(out[4:8], remaining)
	binary.LittleEndian.PutUint32(out[8:12], uint32(req.TargetSpace))
	binary.LittleEndian.PutUint16(out[12:14], uint16(req.TargetSlot))
	out[14] = state.AmplifyType
	binary.LittleEndian.PutUint16(out[15:17], state.AmplifyValue)
	offset := 17
	if req.Action == randomInvestAction {
		out[17] = state.Reinforcement
		offset = 18
	}
	copy(out[offset:offset+investTrailerBytes], trailer)
	return out, nil
}

func investOperationKey(roleID int64, frameSequence uint16) string {
	// C# keys item-use replay on account + character + operation cell and a
	// per-header request identity. The local probe has one selected character;
	// frame.Raw[11:13] is the header value captured as 0x0043 (67) in stage 2.
	return fmt.Sprintf("enhance:%d:%d:%d", roleID, commandEquipAmplify, frameSequence)
}

func rejectInvest(out investOutcome, reason byte, format string, args ...any) investOutcome {
	out.Committed = false
	out.Reason = reason
	out.Err = fmt.Sprintf(format, args...)
	return out
}

func processInvest205(ctx context.Context, store *characters.Store, amp *catalog.Amplification, roleID int64, plain []byte, frameSequence uint16, roll amplifyLevelRoller) investOutcome {
	req, err := parseInvestRequest(plain)
	if err != nil {
		return rejectInvest(investOutcome{Reason: amplifyReasonDefault}, amplifyReasonDefault, "%v", err)
	}
	out := investOutcome{Request: req}
	if store == nil {
		return rejectInvest(out, amplifyReasonDefault, "character store unavailable")
	}
	hash := sha256.Sum256(plain)
	key := investOperationKey(roleID, frameSequence)
	stored, found, err := store.LookupItemUseReplay(ctx, roleID, key, hash[:])
	if err != nil {
		return rejectInvest(out, amplifyReasonDefault, "%v", err)
	}
	if found {
		return replayInvestOutcome(ctx, store, roleID, out, stored)
	}
	if amp == nil {
		return rejectInvest(out, amplifyReasonDefault, "amplification catalog unavailable (start server with -pvf-path)")
	}
	items, err := store.Items(ctx, roleID)
	if err != nil {
		return rejectInvest(out, amplifyReasonDefault, "load items: %v", err)
	}

	source, exists := findSlotItem(items, 0, uint16(req.SourceSlot))
	if !exists {
		return rejectInvest(out, amplifyReasonDefault, "Missing owned enhancement item")
	}
	if source.Template != req.SourceItem {
		return rejectInvest(out, amplifyReasonDefault, "Enhancement item identity changed")
	}
	target, exists := findSlotItem(items, byte(req.TargetSpace), uint16(req.TargetSlot))
	if !exists {
		return rejectInvest(out, amplifyReasonDefault, "Missing owned enhancement item")
	}
	if target.Template != req.TargetItem {
		return rejectInvest(out, amplifyReasonDefault, "Enhancement item identity changed")
	}

	targetBefore := make([]byte, 212)
	if len(target.State) != 0 {
		if len(target.State) != 212 {
			return rejectInvest(out, amplifyReasonDefault, "Invalid enhancement item state")
		}
		copy(targetBefore, target.State)
	} else {
		base := gamewire.StoredItemRecord(target)
		copy(targetBefore, base[:])
	}
	if binary.LittleEndian.Uint32(targetBefore[2:6]) != req.TargetItem {
		return rejectInvest(out, amplifyReasonDefault, "Invalid enhancement item state")
	}
	// Training restrictions depend on the separate boost-up-training table and
	// state[148] groups 207/208. No fixture in this stage has one; refusals
	// therefore default to reason 7 until that table is loaded in a later stage
	// (amplifyReasonTraining is reserved for the rule-table-backed check).

	bookScript, err := amp.BookScript(source.Template)
	if err != nil {
		return rejectInvest(out, amplifyReasonDefault, "Source is not a consumable: %v", err)
	}
	if source.Quantity == 0 {
		return rejectInvest(out, amplifyReasonDefault, "Enhancement consumable is empty or expired")
	}
	if err := validateBookConsumable(bookScript, time.Now()); err != nil {
		return rejectInvest(out, amplifyReasonDefault, "Enhancement consumable is empty or expired: %v", err)
	}

	book, known, err := amp.Find(source.Template)
	if err != nil {
		return rejectInvest(out, amplifyReasonDefault, "%v", err)
	}
	if !known {
		return rejectInvest(out, amplifyReasonDefault, "Item %d is not registered as an amplification book", source.Template)
	}
	if book.Kind == catalog.AmplifyKindMultiRandom {
		return rejectInvest(out, amplifyReasonDefault, "Batch random amplification has no decoded request layout yet")
	}

	rarity, _, err := amp.RequireAmplifiable(req.TargetItem, req.Option)
	if err != nil {
		return rejectInvest(out, amplifyReasonDefault, "%v", err)
	}
	optionName, err := amp.Option(req.Option)
	if err != nil {
		return rejectInvest(out, amplifyReasonDefault, "%v", err)
	}
	if book.Option != "[all]" && !strings.EqualFold(book.Option, optionName) {
		return rejectInvest(out, amplifyReasonDefault, "Book does not allow selected attribute %s (%s)", optionName, book.Option)
	}

	var targetRecord gamewire.ItemRecord
	copy(targetRecord[:], targetBefore)
	state, err := targetRecord.Growth()
	if err != nil {
		return rejectInvest(out, amplifyReasonDefault, "Invalid enhancement item state: %v", err)
	}

	flag := book.Kind == catalog.AmplifyKindRandom
	if !flag && state.Reinforcement != 0 {
		reinvestAllowed := book.Kind == catalog.AmplifyKindReinvest && state.AmplifyType >= 1 && state.AmplifyType <= 4
		if !reinvestAllowed {
			return rejectInvest(out, amplifyReasonDefault, "Equipment already has a reinforcement or amplification level")
		}
	}
	if book.Kind == catalog.AmplifyKindInvest && state.AmplifyType != 0 {
		return rejectInvest(out, amplifyReasonDefault, "Equipment is already amplified; use a reinvest book")
	}
	if book.Kind != catalog.AmplifyKindInvest && state.AmplifyType != 0 && state.AmplifyType == req.Option {
		return rejectInvest(out, amplifyReasonDefault, "This book cannot reassign the attribute the equipment already has")
	}

	reinforcement := state.Reinforcement
	if flag {
		if req.Action != randomInvestAction {
			return rejectInvest(out, amplifyReasonDefault, "Random amplification requires action 2")
		}
		levels, err := catalog.RandomLevels(bookScript)
		if err != nil {
			return rejectInvest(out, amplifyReasonDefault, "%v", err)
		}
		if roll == nil {
			roll = defaultAmplifyLevelRoller
		}
		reinforcement, err = roll(levels)
		if err != nil {
			return rejectInvest(out, amplifyReasonDefault, "roll amplification level: %v", err)
		}
	}

	initial, err := amp.InitialValue(req.Option, rarity)
	if err != nil {
		return rejectInvest(out, amplifyReasonDefault, "%v", err)
	}
	newState := state
	newState.Reinforcement = reinforcement
	newState.AmplifyType = req.Option
	newState.AmplifyValue = initial

	newRecord := targetRecord
	if err := newRecord.ApplyGrowth(newState); err != nil {
		return rejectInvest(out, amplifyReasonDefault, "%v", err)
	}
	targetAfter := append([]byte(nil), newRecord[:]...)

	if source.Quantity < book.Count {
		return rejectInvest(out, amplifyReasonDefault, "Insufficient books: have %d, need %d", source.Quantity, book.Count)
	}
	remaining := source.Quantity - book.Count
	response, err := investSuccess(req, remaining, newState, packetTrailer[:])
	if err != nil {
		return rejectInvest(out, amplifyReasonDefault, "%v", err)
	}

	commit := characters.EnhanceCommit{
		CharacterID:    roleID,
		OperationKey:   key,
		RequestHash:    hash[:],
		TargetItemID:   target.ID,
		TargetTemplate: target.Template,
		TargetSpace:    byte(req.TargetSpace),
		TargetSlot:     uint16(req.TargetSlot),
		TargetBefore:   targetBefore,
		TargetAfter:    targetAfter,
		SourceSlot:     uint16(req.SourceSlot),
		SourceTemplate: source.Template,
		SourceBefore:   source.Quantity,
		SourceAfter:    remaining,
		Response:       response,
	}
	result, err := store.CommitEnhanceOnce(ctx, commit)
	if err != nil {
		return rejectInvest(out, amplifyReasonDefault, "%v", err)
	}
	if result.Replayed {
		response = result.Response
		if len(response) != investRequestBytes {
			return rejectInvest(out, amplifyReasonDefault, "stored replay response has length %d", len(response))
		}
		remaining = binary.LittleEndian.Uint32(response[4:8])
		newState.AmplifyType = response[14]
		newState.AmplifyValue = binary.LittleEndian.Uint16(response[15:17])
		if req.Action == randomInvestAction {
			newState.Reinforcement = response[17]
		}
	}

	sourceAfter := source
	sourceAfter.Quantity = remaining
	targetAfterItem := target
	targetAfterItem.State = targetAfter
	out.Committed = true
	out.Replayed = result.Replayed
	out.Response = append([]byte(nil), response...)
	out.Remaining = remaining
	out.Growth = newState
	out.OptionName = optionName
	out.Rarity = rarity
	out.Book = book
	out.SourceAfter = sourceAfter
	out.TargetAfter = targetAfterItem
	out.TargetState = targetAfter
	return out
}

func replayInvestOutcome(ctx context.Context, store *characters.Store, roleID int64, out investOutcome, stored []byte) investOutcome {
	if len(stored) != investRequestBytes {
		return rejectInvest(out, amplifyReasonDefault, "stored replay response has length %d", len(stored))
	}
	out.Committed = true
	out.Replayed = true
	out.Response = append([]byte(nil), stored...)
	out.Remaining = binary.LittleEndian.Uint32(stored[4:8])
	out.Growth.AmplifyType = stored[14]
	out.Growth.AmplifyValue = binary.LittleEndian.Uint16(stored[15:17])
	if out.Request.Action == randomInvestAction {
		out.Growth.Reinforcement = stored[17]
	}
	items, err := store.Items(ctx, roleID)
	if err == nil {
		if src, ok := findSlotItem(items, 0, uint16(out.Request.SourceSlot)); ok {
			if out.Remaining > 0 {
				src.Quantity = out.Remaining
			}
			out.SourceAfter = src
		}
		if tgt, ok := findSlotItem(items, byte(out.Request.TargetSpace), uint16(out.Request.TargetSlot)); ok {
			out.TargetAfter = tgt
			if len(tgt.State) == 212 {
				out.TargetState = append([]byte(nil), tgt.State...)
				if g, gerr := gamewire.StoredItemRecord(tgt).Growth(); gerr == nil {
					out.Growth = g
					if out.Request.Action == randomInvestAction {
						out.Growth.Reinforcement = stored[17]
					}
				}
			}
		}
	}
	if out.SourceAfter.Template == 0 {
		out.SourceAfter = characters.Item{Space: 0, Slot: uint16(out.Request.SourceSlot), Template: out.Request.SourceItem, Quantity: out.Remaining}
	}
	if out.TargetAfter.Template == 0 {
		out.TargetAfter = characters.Item{Space: byte(out.Request.TargetSpace), Slot: uint16(out.Request.TargetSlot), Template: out.Request.TargetItem}
	}
	if len(out.TargetState) == 0 {
		base := gamewire.StoredItemRecord(out.TargetAfter)
		out.TargetState = append([]byte(nil), base[:]...)
		out.TargetAfter.State = out.TargetState
	}
	return out
}

func findSlotItem(items []characters.Item, space byte, slot uint16) (characters.Item, bool) {
	for _, item := range items {
		if item.Space == space && item.Slot == slot {
			return item, true
		}
	}
	return characters.Item{}, false
}

func validateBookConsumable(script catalog.Script, now time.Time) error {
	typeCells := catalog.SectionTokens(script, "[stackable type]")
	if len(typeCells) == 0 || typeCells[0].Type != 6 {
		return fmt.Errorf("book has no text [stackable type]")
	}
	expiration := catalog.SectionTokens(script, "[expiration date]")
	if len(expiration) == 0 {
		return nil
	}
	cst := time.FixedZone("CST", 8*3600)
	var expiry time.Time
	switch expiration[0].Type {
	case 6:
		text := strings.TrimSpace(expiration[0].Text)
		for _, layout := range []string{"2006-01-02 15:04:05", "2006-01-02 15:04", "2006-01-02"} {
			if t, err := time.ParseInLocation(layout, text, cst); err == nil {
				expiry = t
				break
			}
		}
		if expiry.IsZero() {
			return fmt.Errorf("unsupported [expiration date] %q", text)
		}
	case 0:
		if expiration[0].Value == 0 {
			return nil
		}
		expiry = time.Unix(int64(expiration[0].Value), 0).In(cst)
	default:
		return fmt.Errorf("unsupported [expiration date] token type %d", expiration[0].Type)
	}
	if now.After(expiry) {
		return fmt.Errorf("book expired at %s", expiry.Format(time.RFC3339))
	}
	return nil
}
