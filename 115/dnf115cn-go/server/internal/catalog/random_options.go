package catalog

import (
	cryptorand "crypto/rand"
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"math"
	"math/big"
	"os"
	"path"
	"sort"
	"strings"
)

type RandomOptionValue struct {
	Type, Value1, Value2 byte
}

type RandomOptionWeightedQuantity struct {
	Quantity byte  `json:"quantity"`
	Weight   int64 `json:"weight"`
}

type RandomOptionWeightedID struct {
	ID     byte  `json:"id"`
	Weight int64 `json:"weight"`
}

type RandomOptionBreakCost struct {
	Rarity, Level, Slot, Cost int32
}

type RandomOptionCatalog struct {
	Source     pvf.ArchiveSnapshot
	Rules      map[string]Script
	Quantity   map[int32][]RandomOptionWeightedQuantity
	Initial    map[int32]map[string][3]int32
	Groups     map[int32][]RandomOptionWeightedID
	Options    map[byte]Script
	BreakCosts []RandomOptionBreakCost
}

type RandomOptionCandidate struct {
	Value  RandomOptionValue
	Weight int64
}

type RandomOptionPlan struct {
	Cost     uint32
	Quantity []RandomOptionWeightedQuantity
	Groups   [][]RandomOptionCandidate
}

func randomOptionSections(cells []pvf.Token, name string) [][]pvf.Token {
	var out [][]pvf.Token
	for index := 0; index < len(cells); index++ {
		if cells[index].Type != 3 || !strings.EqualFold(cells[index].Text, name) {
			continue
		}
		endTag := "[/" + strings.TrimPrefix(strings.TrimSuffix(name, "]"), "[") + "]"
		end := index + 1
		for end < len(cells) && !(cells[end].Type == 3 && strings.EqualFold(cells[end].Text, endTag)) {
			end++
		}
		out = append(out, cells[index+1:end])
		index = end
	}
	return out
}

func randomOptionInts(cells []pvf.Token) []int32 {
	var out []int32
	for _, cell := range cells {
		if cell.Type == 0 {
			out = append(out, cell.Value)
		}
	}
	return out
}

func ImportRandomOptions(archive *pvf.Archive) (RandomOptionCatalog, error) {
	catalog := RandomOptionCatalog{
		Source:   archive.Snapshot(),
		Rules:    map[string]Script{},
		Quantity: map[int32][]RandomOptionWeightedQuantity{},
		Initial:  map[int32]map[string][3]int32{},
		Groups:   map[int32][]RandomOptionWeightedID{},
		Options:  map[byte]Script{},
	}
	for _, name := range []string{
		"etc/randomoption/randomizedoptionoverall2.etc",
		"etc/randomoption/optionquantity.etc",
		"etc/randomoption/optiongroupselection.etc",
		"etc/randomoption/optiongrouping.etc",
		"etc/randomoption/randomoption.lst",
	} {
		script, err := ReadScript(archive, name)
		if err != nil {
			return catalog, err
		}
		catalog.Rules[name] = script
	}
	quantity := catalog.Rules["etc/randomoption/optionquantity.etc"].Cells
	for rarity, tag := range map[int32]string{2: "[common]", 3: "[unique]"} {
		sections := randomOptionSections(quantity, tag)
		if len(sections) != 1 {
			return catalog, fmt.Errorf("random-option quantity section %s count=%d", tag, len(sections))
		}
		values := randomOptionInts(sections[0])
		for index := 0; index+1 < len(values); index += 2 {
			if values[index] >= 1 && values[index] <= 3 && values[index+1] > 0 {
				catalog.Quantity[rarity] = append(catalog.Quantity[rarity], RandomOptionWeightedQuantity{byte(values[index]), int64(values[index+1])})
			}
		}
	}
	selection := catalog.Rules["etc/randomoption/optiongroupselection.etc"].Cells
	for _, cells := range randomOptionSections(selection, "[choose option group]") {
		for index, cell := range cells {
			if cell.Type != 6 || index < 2 || cells[index-2].Type != 0 || cells[index-1].Type != 0 || cells[index-1].Value != -1 {
				continue
			}
			rarity := cells[index-2].Value
			if rarity != 2 && rarity != 3 {
				continue
			}
			var groups [3]int32
			count := 0
			for cursor := index + 1; cursor < len(cells) && count < 3 && cells[cursor].Type != 6; cursor++ {
				if cells[cursor].Type == 0 && cells[cursor].Value >= 1000 && cells[cursor].Value < 2000 {
					groups[count] = cells[cursor].Value
					count++
				}
			}
			if count == 3 {
				if catalog.Initial[rarity] == nil {
					catalog.Initial[rarity] = map[string][3]int32{}
				}
				catalog.Initial[rarity][normalizeRandomOptionKey(cell.Text)] = groups
			}
		}
	}
	grouping := catalog.Rules["etc/randomoption/optiongrouping.etc"].Cells
	needed := map[byte]bool{}
	for _, cells := range randomOptionSections(grouping, "[option group]") {
		values := randomOptionInts(cells)
		if len(values) < 3 {
			continue
		}
		for index := 1; index+1 < len(values); index += 2 {
			if values[index] > 0 && values[index] <= math.MaxUint8 && values[index+1] > 0 {
				id := byte(values[index])
				catalog.Groups[values[0]] = append(catalog.Groups[values[0]], RandomOptionWeightedID{id, int64(values[index+1])})
				needed[id] = true
			}
		}
	}
	overall := catalog.Rules["etc/randomoption/randomizedoptionoverall2.etc"].Cells
	sections := randomOptionSections(overall, "[break seal cost]")
	if len(sections) != 1 {
		return catalog, fmt.Errorf("random-option break cost section count=%d", len(sections))
	}
	values := randomOptionInts(sections[0])
	for index := 0; index+3 < len(values); index += 4 {
		row := RandomOptionBreakCost{values[index], values[index+1], values[index+2], values[index+3]}
		if (row.Rarity == 2 || row.Rarity == 3) && row.Level >= 0 && row.Slot >= 0 && row.Cost >= 0 {
			catalog.BreakCosts = append(catalog.BreakCosts, row)
		}
	}
	paths, err := IndexedPaths(catalog.Rules["etc/randomoption/randomoption.lst"].Cells)
	if err != nil {
		return catalog, err
	}
	for id := range needed {
		optionPath, ok := paths[uint32(id)]
		if !ok {
			return catalog, fmt.Errorf("random-option %d path missing", id)
		}
		script, err := ReadScript(archive, path.Join("etc/randomoption", optionPath))
		if err != nil {
			return catalog, err
		}
		catalog.Options[id] = script
	}
	return catalog, nil
}

func normalizeRandomOptionKey(value string) string {
	return strings.Join(strings.Fields(strings.ToLower(strings.Trim(value, "`[] "))), " ")
}

func randomOptionEquipmentKeys(item Item) []string {
	set := map[string]bool{}
	add := func(value string) {
		if value = normalizeRandomOptionKey(value); value != "" {
			set[value] = true
		}
	}
	typeCells := section(item.Source.Cells, "[equipment type]")
	equipmentType := ""
	if len(typeCells) > 0 && typeCells[0].Type == 6 {
		equipmentType = normalizeRandomOptionKey(typeCells[0].Text)
		add(equipmentType)
	}
	groupCells := section(item.Source.Cells, "[item group name]")
	if len(groupCells) > 0 && groupCells[0].Type == 6 {
		// The current armor definitions carry the exact random-option key,
		// such as la coat, in this PVF field.
		add(groupCells[0].Text)
	}
	parts := strings.Split(strings.ToLower(strings.ReplaceAll(item.Source.Path, "\\", "/")), "/")
	for index, part := range parts {
		switch part {
		case "weapon":
			if index+1 >= len(parts) {
				continue
			}
			weapon := parts[index+1]
			add(weapon)
			aliases := map[string]string{"boxglove": "bglove", "hsword": "lswd", "beamsword": "beamswd", "twinsword": "twinswd", "chakram": "chakraweapon"}
			add(aliases[weapon])
		case "cloth", "leather", "larmor", "harmor", "plate":
			prefix := map[string]string{"cloth": "cl", "leather": "lt", "larmor": "la", "harmor": "ha", "plate": "mt"}[part]
			// Current PVF random-option selection keys encode armor material and
			// slot together (for example la coat), while [equipment type] only
			// contains [coat]. Accept both path orders used by current resources.
			add(prefix + " " + equipmentType)
			if index > 0 && !strings.HasSuffix(parts[index-1], ".equ") {
				add(prefix + " " + parts[index-1])
			}
			if index+1 < len(parts) && !strings.HasSuffix(parts[index+1], ".equ") {
				add(prefix + " " + parts[index+1])
			}
		}
	}
	keys := make([]string, 0, len(set))
	for key := range set {
		keys = append(keys, key)
	}
	sort.Strings(keys)
	return keys
}

func (catalog RandomOptionCatalog) Resolve(item Item) (RandomOptionPlan, error) {
	var plan RandomOptionPlan
	rarityCells := section(item.Source.Cells, "[rarity]")
	levelCells := section(item.Source.Cells, "[minimum level]")
	randomCells := section(item.Source.Cells, "[random option]")
	if len(rarityCells) != 1 || rarityCells[0].Type != 0 || len(levelCells) != 1 || levelCells[0].Type != 0 || len(randomCells) != 1 || randomCells[0].Type != 0 || randomCells[0].Value <= 0 {
		return plan, fmt.Errorf("item is not a sourced magic-seal equipment")
	}
	rarity, level := rarityCells[0].Value, levelCells[0].Value
	selected := catalog.Initial[rarity]
	var groupIDs [3]int32
	found := false
	for _, key := range randomOptionEquipmentKeys(item) {
		if groupIDs, found = selected[key]; found {
			break
		}
	}
	if !found {
		return plan, fmt.Errorf("random-option equipment group missing")
	}
	plan.Quantity = append(plan.Quantity, catalog.Quantity[rarity]...)
	for _, groupID := range groupIDs {
		var candidates []RandomOptionCandidate
		for _, weighted := range catalog.Groups[groupID] {
			value, err := randomOptionValueAt(catalog.Options[weighted.ID], weighted.ID, level)
			if err != nil {
				return RandomOptionPlan{}, err
			}
			candidates = append(candidates, RandomOptionCandidate{value, weighted.Weight})
		}
		if len(candidates) == 0 {
			return RandomOptionPlan{}, fmt.Errorf("random-option group %d empty", groupID)
		}
		plan.Groups = append(plan.Groups, candidates)
	}
	bestLevel := int32(-1)
	for _, row := range catalog.BreakCosts {
		if row.Rarity == rarity && row.Slot == 1 && row.Level <= level && row.Level >= bestLevel {
			bestLevel, plan.Cost = row.Level, uint32(row.Cost)
		}
	}
	if bestLevel < 0 || len(plan.Quantity) == 0 || len(plan.Groups) != 3 {
		return RandomOptionPlan{}, fmt.Errorf("random-option plan incomplete")
	}
	return plan, nil
}

func randomOptionValueAt(script Script, id byte, level int32) (RandomOptionValue, error) {
	bestLevel := int32(-1)
	var best []pvf.Token
	for _, cells := range randomOptionSections(script.Cells, "[level]") {
		if len(cells) == 0 || cells[0].Type != 0 || cells[0].Value < 0 || cells[0].Value > level || cells[0].Value < bestLevel {
			continue
		}
		bestLevel, best = cells[0].Value, cells[1:]
	}
	if bestLevel < 0 {
		return RandomOptionValue{}, fmt.Errorf("random-option %d level %d missing", id, level)
	}
	if id >= 244 && id <= 247 {
		return RandomOptionValue{id, 1, 1}, nil
	}
	var numbers []float64
	for _, cell := range best {
		switch cell.Type {
		case 0:
			numbers = append(numbers, float64(cell.Value))
		case 2:
			numbers = append(numbers, float64(cell.Number))
		}
	}
	if len(numbers) < 2 {
		return RandomOptionValue{}, fmt.Errorf("random-option %d values missing", id)
	}
	encode := func(value float64) byte {
		value = math.Trunc(value)
		if value < math.MinInt8 {
			value = math.MinInt8
		}
		if value > math.MaxUint8 {
			value = math.MaxUint8
		}
		return byte(int64(value))
	}
	return RandomOptionValue{id, encode(numbers[len(numbers)-2]), encode(numbers[len(numbers)-1])}, nil
}

func secureWeightedIndex(weights []int64) (int, error) {
	var total int64
	for _, weight := range weights {
		if weight > 0 {
			total += weight
		}
	}
	if total <= 0 {
		return 0, fmt.Errorf("empty random-option weights")
	}
	value, err := cryptorand.Int(cryptorand.Reader, big.NewInt(total))
	if err != nil {
		return 0, err
	}
	roll := value.Int64()
	for index, weight := range weights {
		if weight <= 0 {
			continue
		}
		if roll < weight {
			return index, nil
		}
		roll -= weight
	}
	return 0, fmt.Errorf("random-option weights exhausted")
}

func (plan RandomOptionPlan) Roll() ([]RandomOptionValue, error) {
	quantityWeights := make([]int64, len(plan.Quantity))
	for index := range plan.Quantity {
		quantityWeights[index] = plan.Quantity[index].Weight
	}
	quantityIndex, err := secureWeightedIndex(quantityWeights)
	if err != nil {
		return nil, err
	}
	quantity := int(plan.Quantity[quantityIndex].Quantity)
	if quantity < 1 || quantity > 3 || quantity > len(plan.Groups) {
		return nil, fmt.Errorf("invalid random-option quantity")
	}
	used := map[byte]bool{}
	var out []RandomOptionValue
	for groupIndex := 0; groupIndex < quantity; groupIndex++ {
		group := plan.Groups[groupIndex]
		weights := make([]int64, len(group))
		for index := range group {
			if !used[group[index].Value.Type] {
				weights[index] = group[index].Weight
			}
		}
		selected, err := secureWeightedIndex(weights)
		if err != nil {
			return nil, err
		}
		out = append(out, group[selected].Value)
		used[group[selected].Value.Type] = true
	}
	return out, nil
}

func LoadRandomOptions(file, source string) (RandomOptionCatalog, error) {
	var catalog RandomOptionCatalog
	b, err := os.ReadFile(file)
	if err != nil {
		return catalog, err
	}
	if err = json.Unmarshal(b, &catalog); err != nil {
		return catalog, err
	}
	if catalog.Source.Checksum != source || len(catalog.Groups) == 0 || len(catalog.Options) == 0 {
		return catalog, fmt.Errorf("random-option source mismatch")
	}
	return catalog, nil
}
