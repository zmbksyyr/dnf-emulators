package catalog

import (
	"dfolan/internal/catalog/pvf"
	"fmt"
	"sort"
	"strings"
)

// Symbol companions identify native scripted content, not executable raids.
// Only a sibling with a complete entry header is a raid entrance candidate;
// town matching and the existing ambiguity checks still apply to binding.
func discoverRaidETCScripts(a *pvf.Archive) ([]string, error) {
	var paths []string
	err := a.IterateFiles(func(file pvf.File) error {
		path := strings.ToLower(strings.ReplaceAll(file.ArchivePath, "\\", "/"))
		if !strings.HasSuffix(path, ".etc.symbol") {
			return nil
		}
		path = strings.TrimSuffix(path, ".symbol")
		if _, ok := a.FindFile(path); !ok {
			return nil
		}
		tokens, err := a.Tokens(path)
		if err != nil {
			return fmt.Errorf("raid discovery %s: %w", path, err)
		}
		if raidETCEntryHeaderPresent(tokens) {
			paths = append(paths, path)
		}
		return nil
	})
	sort.Strings(paths)
	return paths, err
}

func raidETCEntryHeaderPresent(tokens []pvf.Token) bool {
	var member, minimum, party, waiting bool
	for _, token := range tokens {
		if token.Type != 3 {
			continue
		}
		switch token.Text {
		case "[RAID MEMBER MAX]":
			member = true
		case "[RAID START MINIMUM MEMBER]":
			minimum = true
		case "[RAID PARTY MAX]":
			party = true
		case "[WAITING ROOM]":
			waiting = true
		}
	}
	return member && minimum && party && waiting
}

func raidEntryMatchesChannel(kind uint32, attr ChannelAttributes, town uint32, explicit []uint32) bool {
	if attr.Town != int(town) {
		return false
	}
	if len(explicit) == 0 {
		return attr.IsRaid
	}
	// An explicit source list is authoritative even when an unrelated raid
	// channel shares this town. Do not widen it with the generic isRaid flag.
	for _, channel := range explicit {
		if channel == kind {
			return true
		}
	}
	return false
}
