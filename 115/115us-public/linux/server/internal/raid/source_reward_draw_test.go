package raid

import (
	"dfolan/internal/catalog"
	"fmt"
	"testing"
)

func TestRaidSourceDrawWeightsAndDeferredRewards(t *testing.T) {
	p := catalog.DelezieModeRewards{Rewards: []catalog.DelezieRewardRow{
		{Row: 1, Kind: "party_card", Group: -1, Weight: 2, Template: 101},
		{Row: 2, Kind: "party_card", Group: -1, Weight: 3, Template: 102},
		{Row: 3, Kind: "special_item", Group: -1, Weight: 1, Template: -1},
		{Row: 4, Kind: "pcroom_card", Group: -1, Weight: 1, Template: 104},
		{Row: 5, Kind: "bidding_item", Group: 0, Weight: 1, Template: 105},
		{Row: 6, Kind: "bidding_fail_item", Group: -1, Weight: 1, Template: 106},
		{Row: 7, Kind: "trophy_shop", Group: -1, Weight: 1, Template: -1},
	}, Common: []catalog.DelezieCommonRewardRow{{Row: 8, Kind: "squad_item", Weight: 1, Template: 108}}}
	for ticket := uint64(0); ticket < 5; ticket++ {
		calls := 0
		got, err := DrawRaidPersonalRewards(p, false, func(n uint64) (uint64, error) {
			calls++
			if calls == 1 {
				if n != 5 {
					t.Fatal(n)
				}
				return ticket, nil
			}
			return 0, nil
		})
		if err != nil || calls != 2 || len(got.Personal) != 2 || len(got.Deferred) != 3 || len(got.Common) != 1 || got.Personal[1].Template != -1 {
			t.Fatal(got, calls, err)
		}
		want := int32(101)
		if ticket >= 2 {
			want = 102
		}
		if got.Personal[0].Template != want {
			t.Fatal("weighted boundary wrong", ticket, got)
		}
	}
	got, err := DrawRaidPersonalRewards(p, true, func(n uint64) (uint64, error) { return n - 1, nil })
	if err != nil || len(got.Personal) != 3 {
		t.Fatal(got, err)
	}
	for _, draw := range []func(uint64) (uint64, error){nil, func(n uint64) (uint64, error) { return n, nil }, func(uint64) (uint64, error) { return 0, fmt.Errorf("rng failed") }} {
		got, err := DrawRaidPersonalRewards(p, false, draw)
		if err == nil || len(got.Personal) != 0 || len(got.Deferred) != 0 {
			t.Fatal("partial reward escaped", got, err)
		}
	}
	p.Rewards = append(p.Rewards, p.Rewards[0])
	if _, err := DrawRaidPersonalRewards(p, false, func(uint64) (uint64, error) { t.Fatal("invalid source consumed randomness"); return 0, nil }); err == nil {
		t.Fatal("duplicate row accepted")
	}
}
