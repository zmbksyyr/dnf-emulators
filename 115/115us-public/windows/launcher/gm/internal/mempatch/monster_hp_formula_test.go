//go:build windows

package mempatch

import (
	"math"
	"testing"
)

func TestNativeHPFormulaAndInjuryRatio(t *testing.T) {
	h := NativeHPLayerAudit{Rates: [4]float32{1, 1, 1, 1}, FinalRate: 0.014300001}
	for _, c := range []struct {
		base uint64
		max  int64
	}{{143, 2}, {14300, 204}, {7150, 102}} {
		_, v, e := h.maxima(c.base)
		if e != nil || v != c.max {
			t.Fatalf("base %d: %d %v", c.base, v, e)
		}
	}
	// A half-injured actor remains half-injured despite native truncation.
	current := uint64(1)
	for _, c := range []struct {
		old, new int64
		want     uint64
	}{{2, 204, 102}, {204, 102, 51}, {102, 2, 1}} {
		v, e := rescaleEffectiveHP(current, c.old, c.new)
		if e != nil || v != c.want {
			t.Fatalf("ratio %+v: %d %v", c, v, e)
		}
		current = v
	}
	// Fixed additive HP means the rule-factor ratio is not the max-HP ratio.
	h = NativeHPLayerAudit{Rates: [4]float32{1, 1, 1, 1}, Addition: 100}
	_, old, _ := h.maxima(100)
	_, next, _ := h.maxima(10000)
	if v, e := rescaleEffectiveHP(100, old, next); e != nil || v != 5050 {
		t.Fatalf("additive: %d %v", v, e)
	}
	if v, e := rescaleEffectiveHP(uint64(math.MaxInt64), math.MaxInt64, math.MaxInt64); e != nil || v != uint64(math.MaxInt64) {
		t.Fatalf("wide ratio: %d %v", v, e)
	}
	if _, e := rescaleEffectiveHP(3, 2, 204); e == nil {
		t.Fatal("over-max current accepted")
	}
	if _, e := rescaleEffectiveHP(1, 2, 0); e == nil {
		t.Fatal("zero max accepted")
	}
	h.FinalRate = 0.000001
	_, v, e := h.maxima(100)
	if e != nil || v != 1 {
		t.Fatalf("native clamp: %d %v", v, e)
	}
	// Float guards protect raw IEEE bits, including the sign bit.
	if f, e := decodeNativeFloat(nativeIntPair(math.Float32bits(-0.5))); e != nil || f != -0.5 {
		t.Fatalf("signed float: %v %v", f, e)
	}
}
