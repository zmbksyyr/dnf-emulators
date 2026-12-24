package catalog

import "testing"

func TestGuildRulesSourceControlsFee(t *testing.T) {
	for _, tc := range []struct {
		text string
		gold uint32
	}{
		{"[guild create cost]\n17\n[guild mail]\n900", 17},
		{"\r\n[guild create cost]\r\n4294967295\r\n", 4294967295},
	} {
		r, err := ParseGuildRules(tc.text)
		if err != nil || r.CreateGold != tc.gold {
			t.Fatalf("got %+v, %v; want %d", r, err, tc.gold)
		}
	}
	for _, text := range []string{"", "[guild mail]\n3", "[guild create cost]\n0", "[guild create cost]\n-1",
		"[guild create cost]\n4294967296", "[guild create cost]\n1 2", "[guild create cost]\n1\n[guild create cost]\n2"} {
		if _, err := ParseGuildRules(text); err == nil {
			t.Fatalf("accepted malformed source %q", text)
		}
	}
}
