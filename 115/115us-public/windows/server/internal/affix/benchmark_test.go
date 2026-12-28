package affix

import (
	"testing"

	"dfolan/internal/catalog"
)

// BenchmarkRoll 只为留基线：整池 4 槽抽样，不做优化。
func BenchmarkRoll(b *testing.B) {
	pool, err := catalog.LoadAffixPool("../../configs/affix_pool_by_position.json")
	if err != nil {
		b.Fatalf("load pool: %v", err)
	}
	if err := Init(pool); err != nil {
		b.Fatalf("init pool: %v", err)
	}
	b.ResetTimer()
	for i := 0; i < b.N; i++ {
		if _, err := Roll(uint64(i)+1, "weapon", SlotCount); err != nil {
			b.Fatal(err)
		}
	}
}
