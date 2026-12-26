package catalog

import (
	"dnflocal/internal/pvf"
	"testing"
)

func TestResolveSourceStackLimitDefaultAndValidation(t *testing.T) {
	cases := []struct {
		name   string
		tokens []pvf.Token
		want   uint32
		ok     bool
	}{
		{name: "missing-or-empty", tokens: nil, want: DefaultStackLimit, ok: true},
		{name: "explicit-zero", tokens: []pvf.Token{{Type: 0, Value: 0}}, want: DefaultStackLimit, ok: true},
		{name: "positive-kept", tokens: []pvf.Token{{Type: 0, Value: 999}}, want: 999, ok: true},
		{name: "negative-rejected", tokens: []pvf.Token{{Type: 0, Value: -1}}, ok: false},
		{name: "wrong-type-rejected", tokens: []pvf.Token{{Type: 2, Value: 1}}, ok: false},
		{name: "multi-token-rejected", tokens: []pvf.Token{{Type: 0, Value: 1}, {Type: 0, Value: 2}}, ok: false},
	}
	for _, tc := range cases {
		got, ok := resolveSourceStackLimit(tc.tokens)
		if got != tc.want || ok != tc.ok {
			t.Fatalf("%s: got (%d,%v), want (%d,%v)", tc.name, got, ok, tc.want, tc.ok)
		}
	}
}

func TestEffectiveStackLimitZeroUsesDefault(t *testing.T) {
	if got := EffectiveStackLimit(0); got != DefaultStackLimit {
		t.Fatalf("zero limit resolved to %d, want %d", got, DefaultStackLimit)
	}
	if got := EffectiveStackLimit(999); got != 999 {
		t.Fatalf("positive limit changed to %d", got)
	}
}
