package catalog

import (
	"testing"
	"time"
)

func TestUpgradePotionRulesFromRealPVF(t *testing.T) {
	cat := loadedUpgradeTicketCatalog(t)
	usual, matched, err := cat.UpgradePotionRule(10004744)
	if err != nil || !matched {
		t.Fatalf("10004744 matched=%v err=%v", matched, err)
	}
	if usual.Mode != UpgradeModeReinforce || usual.Item != 10004744 || usual.Group != 351 || usual.Bonus != 3000 || usual.DurationMs != 180000 {
		t.Fatalf("usual rule = %+v", usual)
	}
	amplify, matched, err := cat.UpgradePotionRule(10004745)
	if err != nil || !matched {
		t.Fatalf("10004745 matched=%v err=%v", matched, err)
	}
	if amplify.Mode != UpgradeModeAmplify || amplify.Item != 10004745 || amplify.Group != 352 || amplify.Bonus != 3000 || amplify.DurationMs != 180000 {
		t.Fatalf("amplify rule = %+v", amplify)
	}
	if _, matched, err := cat.UpgradePotionRule(3037); err != nil || matched {
		t.Fatalf("3037 matched=%v err=%v, want ordinary stackable", matched, err)
	}
	if _, matched, err := cat.UpgradePotionRule(999999999); err != nil || matched {
		t.Fatalf("unknown item matched=%v err=%v", matched, err)
	}
	state := make([]byte, 212)
	now := time.Unix(1790000000, 0).UTC()
	if err := cat.CheckUpgradePotionEligibility(usual, 115, "[fighter]", 1, state, now); err != nil {
		t.Fatalf("eligibility: %v", err)
	}
	if err := cat.CheckUpgradePotionEligibility(usual, 115, "[fighter]", 0, state, now); err == nil {
		t.Fatal("zero quantity accepted")
	}
}
