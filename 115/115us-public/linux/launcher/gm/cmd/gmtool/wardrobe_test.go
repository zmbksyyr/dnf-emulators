package main

import (
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"reflect"
	"testing"
)

func TestWardrobePoolIncludesAlternativeChoices(t *testing.T) {
	tokens := []pvf.Token{{Type: 3, Text: "[booster select category]"}, {Type: 0, Value: 1}, {Type: 3, Text: "[avatar]"}}
	for _, id := range []int32{1001, 1002, 1001} {
		tokens = append(tokens, pvf.Token{Type: 0, Value: id}, pvf.Token{Type: 0, Value: 1}, pvf.Token{Type: 0}, pvf.Token{Type: 0})
	}
	tokens = append(tokens, pvf.Token{Type: 3, Text: "[/avatar]"}, pvf.Token{Type: 3, Text: "[/booster select category]"})
	if got := avatarBoxPool(tokens); !reflect.DeepEqual(got, []uint32{1001, 1002}) {
		t.Fatalf("pool lost alternatives: %v", got)
	}
}
func TestWardrobePolicyRejectsEveryConfiguredDimension(t *testing.T) {
	it := wardrobeItem{ID: 1001, Part: "coat", Name: "Test Outfit", Sets: []string{"box:99"}}
	for _, p := range []wardrobePolicy{{IDs: []uint32{1001}}, {Parts: []string{"coat"}}, {Sets: []string{"box:99"}}, {Keywords: []string{"OUTFIT"}}} {
		if p.allows(it) {
			t.Fatalf("policy bypass: %+v", p)
		}
	}
}
func TestResourcePipeRejectsWardrobePurchaseAndValidation(t *testing.T) {
	s := &server{resourcesOnly: true}
	for _, method := range []string{"wardrobe.purchase", "wardrobe.validate"} {
		if _, err := s.bridgeCall(bridgeRequest{Method: method}); err == nil {
			t.Fatalf("resource process allowed %s", method)
		}
	}
}
