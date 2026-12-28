package raid

import (
	"dfolan/internal/catalog"
	"fmt"
)

// RaidRewardDraw deliberately leaves raid-wide draws, auctions, trophy shops
// and failure compensation to their owners. Those rows are not personal loot.
// The battle owner must establish clear/contribution eligibility before use;
// this function neither grants items nor changes weekly character progress.
type RaidRewardDraw struct {
	Personal []catalog.DelezieRewardRow
	Deferred []catalog.DelezieRewardRow
	Common   []catalog.DelezieCommonRewardRow
}

// DrawRaidPersonalRewards accepts a server-owned bounded random draw. Keeping
// source row identities allows the existing transactional award layer to
// freeze a selection before expanding native item wrappers.
func DrawRaidPersonalRewards(program catalog.DelezieModeRewards, pcroom bool, draw func(uint64) (uint64, error)) (RaidRewardDraw, error) {
	var out RaidRewardDraw
	if draw == nil {
		return out, fmt.Errorf("raid reward random source missing")
	}
	type key struct {
		kind  string
		group int32
	}
	var order []key
	pools := map[key][]catalog.DelezieRewardRow{}
	seen := map[int]bool{}
	for _, row := range program.Rewards {
		if seen[row.Row] || row.Weight == 0 || row.Template == 0 || row.Template < -1 {
			return RaidRewardDraw{}, fmt.Errorf("invalid reward row %d", row.Row)
		}
		seen[row.Row] = true
		switch row.Kind {
		case "bidding_item", "bidding_fail_item", "trophy_shop":
			out.Deferred = append(out.Deferred, row)
			continue
		case "pcroom_card":
			if !pcroom {
				continue
			}
		case "party_card", "squad_item", "special_item":
		default:
			return RaidRewardDraw{}, fmt.Errorf("unbound reward category %q", row.Kind)
		}
		k := key{row.Kind, row.Group}
		if _, exists := pools[k]; !exists {
			order = append(order, k)
		}
		pools[k] = append(pools[k], row)
	}
	if len(order) == 0 {
		return RaidRewardDraw{}, fmt.Errorf("no personal reward pools")
	}
	// Validate the entire plan before consuming random values.
	for _, row := range program.Common {
		if seen[row.Row] || row.Kind != "squad_item" || row.Weight == 0 || row.Template == 0 || row.Template < -1 {
			return RaidRewardDraw{}, fmt.Errorf("invalid shared reward row %d", row.Row)
		}
		seen[row.Row] = true
	}
	for _, k := range order {
		var total uint64
		for _, row := range pools[k] {
			total += uint64(row.Weight)
		}
		ticket, err := draw(total)
		if err != nil {
			return RaidRewardDraw{}, err
		}
		if ticket >= total {
			return RaidRewardDraw{}, fmt.Errorf("raid reward random value out of range")
		}
		for _, row := range pools[k] {
			if ticket < uint64(row.Weight) {
				out.Personal = append(out.Personal, row)
				break
			}
			ticket -= uint64(row.Weight)
		}
	}
	out.Common = append([]catalog.DelezieCommonRewardRow(nil), program.Common...)
	return out, nil
}
