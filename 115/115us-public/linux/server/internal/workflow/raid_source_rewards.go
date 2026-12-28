package workflow

import (
	"context"
	"crypto/rand"
	"crypto/sha256"
	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	"dfolan/internal/database"
	"dfolan/internal/inventory"
	"dfolan/internal/loot"
	"dfolan/internal/raid"
	"encoding/json"
	"errors"
	"fmt"
	"math/big"
	"sort"
	"time"
)

const sourceRaidRewardModel = "source-raid-personal-reward-v1"

var ErrSourceRaidWeeklyLimit = errors.New("raid weekly clear or reward limit reached")

// SourceRaidRewardPlan freezes the personal lottery and expanded native items.
// Shared rows are obligations for a raid-wide owner, never personal products.
type SourceRaidRewardPlan struct {
	Account, Role                                  int64
	Scope, Run, Mode, Source, Content, Rules, Week string
	PCRoom, PersonalClaimed                        bool
	Draw                                           raid.RaidRewardDraw
	Products                                       []loot.Award
}

type sourceRaidProgress struct {
	Week            string
	Clears, Rewards uint32
	Pending         map[string]SourceRaidRewardPlan
}

type SourceRaidRewardService struct {
	Store   equipmentEventStore
	Awarder *inventory.Awarder
	Boxes   loot.RewardBoxSource
}

func readSourceRaidProgress(raw json.RawMessage) (map[string]json.RawMessage, map[string]sourceRaidProgress, error) {
	var state map[string]json.RawMessage
	if err := json.Unmarshal(raw, &state); err != nil || state == nil {
		return nil, nil, fmt.Errorf("invalid character state for source raid rewards")
	}
	all := map[string]sourceRaidProgress{}
	if b, exists := state["source_raid_rewards"]; exists {
		if err := json.Unmarshal(b, &all); err != nil || all == nil {
			return nil, nil, fmt.Errorf("invalid source raid reward ledger")
		}
	}
	return state, all, nil
}

func saveSourceRaidProgress(state map[string]json.RawMessage, all map[string]sourceRaidProgress) (json.RawMessage, error) {
	b, err := json.Marshal(all)
	if err != nil {
		return nil, err
	}
	state["source_raid_rewards"] = b
	return json.Marshal(state)
}

func sourceRaidRewardKey(action, scope, run string) string {
	// Length-delimited JSON prevents scope/run separator collisions.
	b, _ := json.Marshal([2]string{scope, run})
	return fmt.Sprintf("source-raid-%s:%x", action, sha256.Sum256(b))
}

func sourceRaidRewardProgram(r *catalog.RaidSourceRules, mode string) (catalog.DelezieModeRewards, string, error) {
	var empty catalog.DelezieModeRewards
	if r == nil || r.Header.Path == "" || r.Header.SHA256 == "" || r.Rewards == nil || r.Rewards.Source.SHA256 == "" || r.WeeklyClears == 0 || r.WeeklyRewards == 0 || len(r.Modes[mode]) == 0 {
		return empty, "", fmt.Errorf("source raid mode, identity or positive weekly limits missing")
	}
	program, err := r.Rewards.Program(mode)
	if err != nil {
		return empty, "", err
	}
	// Pin both source identities and the selected rule values. No runtime
	// content is read from this digest or from the persisted ledger.
	b, err := json.Marshal(struct {
		Header, Rewards string
		Mode            string
		Clears, Count   uint32
		Program         catalog.DelezieModeRewards
	}{r.Header.SHA256, r.Rewards.Source.SHA256, mode, r.WeeklyClears, r.WeeklyRewards, program})
	if err != nil {
		return empty, "", err
	}
	return program, fmt.Sprintf("%x", sha256.Sum256(b)), nil
}

// SourceRaidAdmission shares one quota across modes of the same native header.
// It is a preliminary check; FreezePersonal repeats it inside the transaction.
func SourceRaidAdmission(role database.Character, r *catalog.RaidSourceRules, mode string, now time.Time) error {
	if _, _, err := sourceRaidRewardProgram(r, mode); err != nil {
		return err
	}
	if now.IsZero() {
		return fmt.Errorf("source raid clock missing")
	}
	_, all, err := readSourceRaidProgress(role.State)
	if err != nil {
		return err
	}
	p := all[r.Header.Path]
	if p.Week == database.IspinsWeekStart(now).Format(time.RFC3339) && (p.Clears >= r.WeeklyClears || p.Rewards >= r.WeeklyRewards) {
		return ErrSourceRaidWeeklyLimit
	}
	return nil
}

func (s *SourceRaidRewardService) validOwner(role database.Character) bool {
	return s != nil && s.Store != nil && s.Awarder != nil && role.ID > 0 && role.AccountID > 0 && s.Awarder.Catalog.Source.Checksum != "" && role.ConfigVersion == s.Awarder.Catalog.Source.SaveIdentity()
}

// FreezePersonal is only for a server-owned, verified eligible clear. Neither
// a client report nor loading a reward table proves that condition. The battle
// adapter must authenticate completion and contribution before calling here.
// Lottery, wrapper expansion and quota consumption commit together; replay
// restores the receipt without consuming RNG or opening wrappers a second time.
func (s *SourceRaidRewardService) FreezePersonal(ctx context.Context, role database.Character, source pvf.ArchiveSnapshot, rules *catalog.RaidSourceRules, mode, run string, pcroom bool, now time.Time) (database.Character, SourceRaidRewardPlan, error) {
	return s.freezePersonal(ctx, role, source, rules, mode, run, pcroom, now, func(total uint64) (uint64, error) {
		n, err := rand.Int(rand.Reader, new(big.Int).SetUint64(total))
		if err != nil {
			return 0, err
		}
		return n.Uint64(), nil
	})
}

func (s *SourceRaidRewardService) freezePersonal(ctx context.Context, role database.Character, source pvf.ArchiveSnapshot, rules *catalog.RaidSourceRules, mode, run string, pcroom bool, now time.Time, draw func(uint64) (uint64, error)) (database.Character, SourceRaidRewardPlan, error) {
	var empty SourceRaidRewardPlan
	if !s.validOwner(role) || run == "" || now.IsZero() || source.Checksum != s.Awarder.Catalog.Source.Checksum || source.SaveIdentity() != role.ConfigVersion {
		return role, empty, fmt.Errorf("source raid reward source/owner/clock missing")
	}
	program, identity, err := sourceRaidRewardProgram(rules, mode)
	if err != nil {
		return role, empty, err
	}
	scope := rules.Header.Path
	saved, plan, err := commitEquipmentEvent(ctx, s.Store, role, sourceRaidRewardKey("clear", scope, run), sourceRaidRewardModel, func(current database.Character) (json.RawMessage, SourceRaidRewardPlan, error) {
		if !s.validOwner(current) {
			return nil, empty, fmt.Errorf("source raid current owner mismatch")
		}
		state, all, err := readSourceRaidProgress(current.State)
		if err != nil {
			return nil, empty, err
		}
		p := all[scope]
		week := database.IspinsWeekStart(now).Format(time.RFC3339)
		if p.Week != week {
			p.Week, p.Clears, p.Rewards = week, 0, 0
		}
		if p.Clears >= rules.WeeklyClears || p.Rewards >= rules.WeeklyRewards {
			return nil, empty, ErrSourceRaidWeeklyLimit
		}
		if _, exists := p.Pending[run]; exists {
			return nil, empty, fmt.Errorf("source raid parcel exists without clear receipt")
		}
		result, err := raid.DrawRaidPersonalRewards(program, pcroom, draw)
		if err != nil {
			return nil, empty, err
		}
		plan := SourceRaidRewardPlan{Account: current.AccountID, Role: current.ID, Scope: scope, Run: run, Mode: mode, Source: current.ConfigVersion, Content: source.Checksum, Rules: identity, Week: week, PCRoom: pcroom, Draw: result, Products: make([]loot.Award, 0)}
		// Use the same native wrapper resolver as the CTP raid. Grade and
		// Extra in reward rows are not reinterpreted as item quantities.
		resolver := DelezieRewardService{Awarder: s.Awarder, Boxes: s.Boxes}
		for _, row := range result.Personal {
			products, err := resolver.resolveWrapper(row.Template)
			if err != nil {
				return nil, empty, err
			}
			plan.Products = append(plan.Products, products...)
		}
		p.Clears++
		p.Rewards++
		if p.Pending == nil {
			p.Pending = map[string]SourceRaidRewardPlan{}
		}
		p.Pending[run] = plan
		all[scope] = p
		next, err := saveSourceRaidProgress(state, all)
		return next, plan, err
	})
	if err == nil && (plan.Account != role.AccountID || plan.Role != role.ID || plan.Scope != scope || plan.Run != run || plan.Mode != mode || plan.Rules != identity || plan.Content != source.Checksum || plan.Source != role.ConfigVersion || plan.PCRoom != pcroom) {
		return saved, empty, fmt.Errorf("conflicting source raid clear replay")
	}
	return saved, plan, err
}

func (s *SourceRaidRewardService) ClaimPersonal(ctx context.Context, role database.Character, scope, run string) (database.Character, []inventory.AwardReceipt, error) {
	if !s.validOwner(role) || scope == "" || run == "" {
		return role, nil, fmt.Errorf("source raid claim owner missing")
	}
	return commitEquipmentEvent(ctx, s.Store, role, sourceRaidRewardKey("grant", scope, run), sourceRaidRewardModel, func(current database.Character) (json.RawMessage, []inventory.AwardReceipt, error) {
		_, all, err := readSourceRaidProgress(current.State)
		if err != nil {
			return nil, nil, err
		}
		p := all[scope]
		plan, exists := p.Pending[run]
		if !s.validOwner(current) || !exists || plan.Account != current.AccountID || plan.Role != current.ID || plan.Source != current.ConfigVersion || plan.Content != s.Awarder.Catalog.Source.Checksum || plan.Scope != scope || plan.Run != run || plan.Rules == "" || plan.Products == nil || plan.PersonalClaimed {
			return nil, nil, fmt.Errorf("no owned source raid reward parcel")
		}
		next := current.State
		var receipts []inventory.AwardReceipt
		for _, product := range plan.Products {
			if product.Template == 0 || product.Amount == 0 {
				return nil, nil, fmt.Errorf("invalid frozen source raid product")
			}
			var receipt inventory.AwardReceipt
			next, receipt, err = s.Awarder.Grant(next, product.Template, product.Amount)
			if err != nil {
				return nil, nil, err
			}
			receipts = append(receipts, receipt)
		}
		state, _, err := readSourceRaidProgress(next)
		if err != nil {
			return nil, nil, err
		}
		if len(plan.Draw.Deferred) > 0 || len(plan.Draw.Common) > 0 {
			plan.PersonalClaimed = true
			p.Pending[run] = plan
		} else {
			delete(p.Pending, run)
		}
		all[scope] = p
		next, err = saveSourceRaidProgress(state, all)
		return next, receipts, err
	})
}

// RecoverPersonal never creates clears or draws. Retry only stored personal
// parcels, preserving shared obligations and unrelated character state. A
// blocked parcel does not prevent independent raids from recovering theirs.
func (s *SourceRaidRewardService) RecoverPersonal(ctx context.Context, role database.Character) (database.Character, error) {
	if !s.validOwner(role) {
		return role, fmt.Errorf("source raid recovery owner missing")
	}
	_, all, err := readSourceRaidProgress(role.State)
	if err != nil {
		return role, err
	}
	var scopes []string
	for scope := range all {
		scopes = append(scopes, scope)
	}
	sort.Strings(scopes)
	var failures []error
	for _, scope := range scopes {
		var runs []string
		for run, plan := range all[scope].Pending {
			if !plan.PersonalClaimed {
				runs = append(runs, run)
			}
		}
		sort.Strings(runs)
		for _, run := range runs {
			saved, _, err := s.ClaimPersonal(ctx, role, scope, run)
			if saved.ID != 0 {
				role = saved
			}
			if err != nil {
				failures = append(failures, fmt.Errorf("%s/%s: %w", scope, run, err))
			}
		}
	}
	return role, errors.Join(failures...)
}
