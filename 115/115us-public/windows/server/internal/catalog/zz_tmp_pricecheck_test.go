// [115US-NEW:misc-tmp] 二开新增（上游基线无此文件）
package catalog

import (
	"os"
	"sort"
	"strings"
	"testing"
)

// 临时诊断：按子目录统计装备售价投影（零售价 vs 有售价）。
func TestZZTmpEquipmentSellPrice(t *testing.T) {
	p := os.Getenv("DFO_PVF_CORE_TEST_ARCHIVE")
	if p == "" {
		t.Skip("set DFO_PVF_CORE_TEST_ARCHIVE")
	}
	a, err := OpenTestArchiveCached(p, os.Getenv("DFO_PVF_CORE_TEST_SHA256"))
	if err != nil {
		t.Fatal(err)
	}
	defer a.Close()
	joint, err := ImportItemBasics(a, ItemBasicOptions{Prices: true})
	if err != nil {
		t.Fatal(err)
	}
	group := func(path string) string {
		parts := strings.Split(path, "/")
		if len(parts) >= 3 {
			return strings.Join(parts[:3], "/")
		}
		return path
	}
	total := map[string]int{}
	zero := map[string]int{}
	for id, entry := range joint.Index.Items {
		if entry.Kind != "equipment" {
			continue
		}
		g := group(entry.Path)
		total[g]++
		if price, ok := joint.Prices.Items[id]; !ok || price.Sell == 0 {
			zero[g]++
		}
	}
	keys := make([]string, 0, len(total))
	for g := range total {
		keys = append(keys, g)
	}
	sort.Slice(keys, func(i, j int) bool { return total[keys[i]] > total[keys[j]] })
	for i, g := range keys {
		if i >= 30 {
			break
		}
		t.Logf("group=%-46s total=%-7d zero=%-7d pct=%.0f%%", g, total[g], zero[g], 100*float64(zero[g])/float64(total[g]))
	}
}
