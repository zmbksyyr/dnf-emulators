package inventory

import (
	"dfolan/internal/catalog"
	"encoding/json"
	"fmt"
	"math"
)

const PrimerCollectionKey = "primer_collection"

// Missing state is an old save, never a reason to alter other character fields.
type PrimerCollection struct {
	Version  int               `json:"version"`
	Sequence uint64            `json:"sequence"`
	Counts   map[uint32]uint32 `json:"counts"`
}

func ReadPrimerCollection(state json.RawMessage) (PrimerCollection, error) {
	out := PrimerCollection{Version: 1, Counts: map[uint32]uint32{}}
	var fields map[string]json.RawMessage
	if err := json.Unmarshal(state, &fields); err != nil {
		return out, err
	}
	if fields == nil {
		return out, fmt.Errorf("primer collection: character state is not an object")
	}
	raw, ok := fields[PrimerCollectionKey]
	if !ok {
		return out, nil
	}
	var saved PrimerCollection
	if err := json.Unmarshal(raw, &saved); err != nil {
		return out, err
	}
	if saved.Version != 1 || saved.Counts == nil {
		return out, fmt.Errorf("primer collection: invalid or unsupported saved state")
	}
	for id := range saved.Counts {
		if id == 0 {
			return out, fmt.Errorf("primer collection: invalid piece ID")
		}
	}
	return saved, nil
}

func SavePrimerCollection(state json.RawMessage, collection PrimerCollection) (json.RawMessage, error) {
	if collection.Version != 1 || collection.Counts == nil {
		return nil, fmt.Errorf("primer collection: invalid state")
	}
	var fields map[string]json.RawMessage
	if err := json.Unmarshal(state, &fields); err != nil {
		return nil, err
	}
	if fields == nil {
		return nil, fmt.Errorf("primer collection: character state is not an object")
	}
	// Preserve extensions within the collection as well as unrelated top-level fields.
	extra := map[string]json.RawMessage{}
	if raw, exists := fields[PrimerCollectionKey]; exists {
		if _, err := ReadPrimerCollection(state); err != nil {
			return nil, err
		}
		if err := json.Unmarshal(raw, &extra); err != nil {
			return nil, err
		}
	}
	raw, err := json.Marshal(collection)
	if err != nil {
		return nil, err
	}
	var known map[string]json.RawMessage
	if err = json.Unmarshal(raw, &known); err != nil {
		return nil, err
	}
	for key, value := range known {
		extra[key] = value
	}
	fields[PrimerCollectionKey], err = json.Marshal(extra)
	if err != nil {
		return nil, err
	}
	return json.Marshal(fields)
}

func (c PrimerCollection) Validate(rules *catalog.PrimerCollectionRules) error {
	if rules == nil || rules.Maximum == 0 {
		return fmt.Errorf("primer collection rules unavailable")
	}
	for id, count := range c.Counts {
		if _, ok := rules.GroupForPiece(id); !ok || count > rules.Maximum {
			return fmt.Errorf("primer collection: saved piece %d count %d incompatible with source", id, count)
		}
	}
	return nil
}

// Add rejects overflow instead of silently destroying an item for partial rewards.
func (c PrimerCollection) Add(piece, count, maximum uint32) (PrimerCollection, error) {
	if piece == 0 || count == 0 || uint64(c.Counts[piece])+uint64(count) > uint64(maximum) {
		return c, fmt.Errorf("primer collection: piece %d exceeds limit", piece)
	}
	next := c
	next.Counts = make(map[uint32]uint32, len(c.Counts)+1)
	for id, n := range c.Counts {
		next.Counts[id] = n
	}
	next.Counts[piece] += count
	return next, nil
}

func (s *ItemService) addDisjointPrimerPieces(state json.RawMessage, templates map[uint16]uint32, slots []uint16) (json.RawMessage, bool, error) {
	if s.Equipment == nil {
		return state, false, nil
	}
	var collection PrimerCollection
	changed := false
	for _, slot := range slots {
		id := templates[slot]
		def, err := s.Equipment.Definition(id)
		if err != nil {
			if _, isPrimer := s.PrimerCollection.GroupForItem(id, false); isPrimer {
				return nil, false, err
			}
			// Ordinary legacy equipment retains Bag.Disjoint's existing fallback.
			continue
		}
		if equipmentTypeKind(def) != "[primer]" {
			continue
		}
		if !changed {
			if s.PrimerCollection == nil || s.PrimerCollection.Source.Checksum != s.Catalog.Source.Checksum {
				return nil, false, fmt.Errorf("primer collection rules missing or source mismatch")
			}
			collection, err = ReadPrimerCollection(state)
			if err != nil {
				return nil, false, err
			}
			if err = collection.Validate(s.PrimerCollection); err != nil {
				return nil, false, err
			}
		}
		group, ok := s.PrimerCollection.GroupForItem(id, false)
		if !ok {
			return nil, false, fmt.Errorf("primer %d has no collection group", id)
		}
		count := s.PrimerCollection.CommonDisjoint[id]
		if count == 0 {
			rarity, _ := catalog.TransformRarityName(int32(ExtractDisjointEquipmentInfo(def).Rarity))
			count = s.PrimerCollection.Disjoint[rarity]
		}
		if count == 0 {
			return nil, false, fmt.Errorf("primer %d has no disjoint reward", id)
		}
		collection, err = collection.Add(group.Piece, count, s.PrimerCollection.Maximum)
		if err != nil {
			return nil, false, err
		}
		changed = true
	}
	if !changed {
		return state, false, nil
	}
	if collection.Sequence == math.MaxUint64 {
		return nil, false, fmt.Errorf("primer collection sequence exhausted")
	}
	collection.Sequence++
	raw, err := SavePrimerCollection(state, collection)
	return raw, true, err
}

// Template != 0 selects crafting. Otherwise From/To identify an exchange.
type PrimerCollectionAction struct {
	Template          uint32
	From, To, Batches uint32
	Option            uint32
}

func (s *ItemService) PrimerCollectionSequence(role Role) (uint64, error) {
	if role.ConfigVersion != s.Catalog.Source.SaveIdentity() {
		return 0, fmt.Errorf("primer collection source mismatch")
	}
	if s.PrimerCollection == nil || s.PrimerCollection.Source.Checksum != s.Catalog.Source.Checksum {
		return 0, fmt.Errorf("primer collection rules missing or source mismatch")
	}
	c, err := ReadPrimerCollection(role.State)
	if err != nil {
		return 0, err
	}
	if err = c.Validate(s.PrimerCollection); err != nil {
		return 0, err
	}
	if c.Sequence == math.MaxUint64 {
		return 0, fmt.Errorf("primer collection sequence exhausted")
	}
	return c.Sequence, nil
}

// Prepare runs inside the account-vault transaction; all returned state is
// discarded on failure. Sequence fences stale plans while allowing repeat crafts.
func (s *ItemService) PreparePrimerCollection(role Role, accountRaw json.RawMessage, vault AccountVaultState, action PrimerCollectionAction, sequence uint64) (json.RawMessage, json.RawMessage, AccountVaultState, error) {
	fail := func(err error) (json.RawMessage, json.RawMessage, AccountVaultState, error) {
		return nil, nil, vault, err
	}
	current, err := s.PrimerCollectionSequence(role)
	if err != nil {
		return fail(err)
	}
	if current != sequence {
		return fail(fmt.Errorf("stale primer collection operation"))
	}
	c, err := ReadPrimerCollection(role.State)
	if err != nil {
		return fail(err)
	}
	bag, err := ReadBag(role.State)
	if err != nil {
		return fail(err)
	}
	account, err := ReadAccountMaterials(accountRaw)
	if err != nil {
		return fail(err)
	}
	rules := s.PrimerCollection
	options, multiplier := rules.ExchangeOptions, action.Batches
	if action.Template != 0 {
		if action.From != 0 || action.To != 0 || action.Batches != 0 || s.Equipment == nil {
			return fail(fmt.Errorf("invalid primer crafting action"))
		}
		group, ok := rules.GroupForItem(action.Template, true)
		if !ok {
			return fail(fmt.Errorf("primer %d is not craftable", action.Template))
		}
		def, err := s.Equipment.Definition(action.Template)
		if err != nil {
			return fail(err)
		}
		if equipmentTypeKind(def) != "[primer]" {
			return fail(fmt.Errorf("craft target is not a primer"))
		}
		rarity, _ := catalog.TransformRarityName(int32(ExtractDisjointEquipmentInfo(def).Rarity))
		cost, ok := rules.Craft[rarity]
		if !ok || cost.Pieces == 0 || c.Counts[group.Piece] < cost.Pieces {
			return fail(fmt.Errorf("insufficient primer pieces or missing craft rule"))
		}
		c.Counts[group.Piece] -= cost.Pieces
		bag, _, err = bag.AddEquipment(s.Equipment, s.BagRules.EquipmentSlots, action.Template, 1)
		if err != nil {
			return fail(err)
		}
		options, multiplier = cost.Options, 1
	} else {
		_, fromOK := rules.GroupForPiece(action.From)
		_, toOK := rules.GroupForPiece(action.To)
		if !fromOK || !toOK || action.From == action.To || multiplier == 0 {
			return fail(fmt.Errorf("invalid primer exchange"))
		}
		take, give := uint64(rules.ExchangeTake)*uint64(multiplier), uint64(rules.ExchangeGive)*uint64(multiplier)
		if take == 0 || give == 0 || take > uint64(c.Counts[action.From]) || give > math.MaxUint32 {
			return fail(fmt.Errorf("insufficient pieces or invalid exchange amount"))
		}
		c, err = c.Add(action.To, uint32(give), rules.Maximum)
		if err != nil {
			return fail(err)
		}
		c.Counts[action.From] -= uint32(take)
	}
	var payment *catalog.TransformPaymentOption
	for i := range options {
		if uint32(options[i].Number) == action.Option {
			payment = &options[i]
			break
		}
	}
	if payment == nil {
		return fail(fmt.Errorf("unknown primer payment option %d", action.Option))
	}
	gold := uint64(payment.Gold) * uint64(multiplier)
	if gold > math.MaxUint32 {
		return fail(fmt.Errorf("primer payment gold overflow"))
	}
	var materials []MaterialCost
	for _, row := range payment.Items {
		amount := uint64(row.Count) * uint64(multiplier)
		if amount > math.MaxUint32 {
			return fail(fmt.Errorf("primer payment material overflow"))
		}
		materials = append(materials, MaterialCost{Template: row.Template, Count: uint32(amount)})
	}
	bag, account, err = PayMaterialsWithStore(bag, account, materials, 1)
	if err != nil {
		return fail(err)
	}
	bag, vault.Gold, _, err = payTransformGold(bag, vault.Gold, uint32(gold))
	if err != nil {
		return fail(err)
	}
	c.Sequence++
	state, err := SaveBag(role.State, bag)
	if err != nil {
		return fail(err)
	}
	state, err = SavePrimerCollection(state, c)
	if err != nil {
		return fail(err)
	}
	accountRaw, err = account.Save()
	if err != nil {
		return fail(err)
	}
	return state, accountRaw, vault, nil
}
