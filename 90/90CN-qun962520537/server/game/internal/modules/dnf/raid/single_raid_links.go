package raid

import (
	"errors"
	"fmt"

	dnfpvf "longheng.io/server/internal/modules/dnf/pvf"
)

// MaxSingleRaidWeeklyLinks bounds the native [enter count] field.
const MaxSingleRaidWeeklyLinks = 255

// SingleRaidLinkLimit reports how many consecutive single-raid entry links are
// configured for one route. The single raid link system keeps one sequential
// dungeon list per entry count; unlike the ordinary [WEEKLY CLEAR COUNT] (the
// normal raid's clears), that list is what defines how many single-mode entries
// exist. Anton and Luke PVFs commonly carry a normal weekly limit of 7 while
// only two single-mode links exist, so the single Anton HP catalog must be
// validated against this link count instead of the ordinary weekly limit.
func SingleRaidLinkLimit(source dnfpvf.Source, route byte) (int, error) {
	if route > 1 {
		return 0, fmt.Errorf("single raid link route invalid")
	}
	if _, err := LoadSingleRaidSequence(source, route, 0); err != nil {
		return 0, err
	}
	for limit := 1; limit < MaxSingleRaidWeeklyLinks; limit++ {
		_, err := LoadSingleRaidSequence(source, route, limit)
		if err == nil {
			continue
		}
		if errors.Is(err, ErrSingleRaidLinkMissing) {
			return limit, nil
		}
		return 0, err
	}
	return 0, fmt.Errorf("single raid link limit exceeds native entry count")
}
