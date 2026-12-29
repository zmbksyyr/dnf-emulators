package catalog

import (
	"fmt"
	"regexp"
	"strconv"
	"strings"

	"dnflocal/internal/pvf"
)

const PvfSynopsisPath = "n_quest/chronology/dnfsynopsis.cos"

type SynopsisCatalog struct {
	Quests map[int32]int32
}

// Has reports whether id is a synopsis index declared by dnfsynopsis.cos.
func (c SynopsisCatalog) Has(id int32) bool {
	_, ok := c.Quests[id]
	return ok
}

var (
	synopsisListPattern  = regexp.MustCompile(`(?s)\[list\](.*?)\[/list\]`)
	synopsisIndexPattern = regexp.MustCompile(`\[index\]\s*([0-9]+)`)
	synopsisQuestPattern = regexp.MustCompile(`\[quest index\]\s*([0-9]+)`)
)

// ImportSynopsisCatalog reads n_quest/chronology/dnfsynopsis.cos, the UTF-16
// text catalog used by PvfSynopsisCatalog on the CN 115 reference server.
func ImportSynopsisCatalog(a *pvf.Archive) (SynopsisCatalog, error) {
	if a == nil {
		return SynopsisCatalog{}, fmt.Errorf("synopsis catalog requires PVF archive")
	}
	text, err := a.ReadText(PvfSynopsisPath)
	if err != nil {
		return SynopsisCatalog{}, fmt.Errorf("read %s: %w", PvfSynopsisPath, err)
	}
	return ParseSynopsisText(text)
}

// ParseSynopsisText parses the UTF-16-decoded dnfsynopsis.cos text. Each
// [list] block must contain exactly one non-negative [index] and one positive
// [quest index]; duplicate synopsis indices are rejected.
func ParseSynopsisText(text string) (SynopsisCatalog, error) {
	if n := strings.Count(text, "[list]"); n == 0 || n != strings.Count(text, "[/list]") {
		return SynopsisCatalog{}, fmt.Errorf("invalid or empty synopsis catalog")
	}
	blocks := synopsisListPattern.FindAllStringSubmatch(text, -1)
	if len(blocks) == 0 || len(blocks) != strings.Count(text, "[list]") {
		return SynopsisCatalog{}, fmt.Errorf("incomplete synopsis catalog")
	}
	quests := make(map[int32]int32, len(blocks))
	for _, block := range blocks {
		inner := block[1]
		if strings.Contains(inner, "[list]") || strings.Contains(inner, "[/list]") {
			return SynopsisCatalog{}, fmt.Errorf("nested synopsis entry")
		}
		indexMatch := synopsisIndexPattern.FindStringSubmatch(inner)
		questMatch := synopsisQuestPattern.FindStringSubmatch(inner)
		if len(indexMatch) != 2 || len(questMatch) != 2 {
			return SynopsisCatalog{}, fmt.Errorf("invalid synopsis entry")
		}
		index, err := strconv.ParseInt(indexMatch[1], 10, 32)
		if err != nil || index < 0 {
			return SynopsisCatalog{}, fmt.Errorf("invalid synopsis index")
		}
		quest, err := strconv.ParseInt(questMatch[1], 10, 32)
		if err != nil || quest <= 0 {
			return SynopsisCatalog{}, fmt.Errorf("invalid synopsis quest index")
		}
		if _, exists := quests[int32(index)]; exists {
			return SynopsisCatalog{}, fmt.Errorf("duplicate synopsis index %d", index)
		}
		if strings.Count(inner, "[index]") != 1 || strings.Count(inner, "[quest index]") != 1 {
			return SynopsisCatalog{}, fmt.Errorf("invalid synopsis scalar")
		}
		quests[int32(index)] = int32(quest)
	}
	if len(quests) == 0 {
		return SynopsisCatalog{}, fmt.Errorf("empty synopsis catalog")
	}
	return SynopsisCatalog{Quests: quests}, nil
}
