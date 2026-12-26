package characters

import "testing"

func TestSkillPurchasePreservesCurrentFinalModeAndIgnoresOnlyCipherPadding(t *testing.T) {
	body := []byte{0, 1, 25, 0, 0, 1, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0}
	request, err := DecodeSkillPurchase(body)
	if err != nil {
		t.Fatal(err)
	}
	if request.Tree != 0 || request.FinalMode != 3 || len(request.Changes) != 1 || request.Changes[0].ID != 25 {
		t.Fatalf("decoded purchase=%+v", request)
	}
	body[7] = 1
	if _, err = DecodeSkillPurchase(body); err == nil {
		t.Fatal("nonzero transport alignment accepted")
	}
}
