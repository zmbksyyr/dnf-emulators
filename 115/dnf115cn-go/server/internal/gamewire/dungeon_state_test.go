package gamewire

import (
	"dnflocal/internal/catalog"
	"testing"
)

func TestStartMapStateCarriesLayerOperationAndPayload(t *testing.T) {
	r := catalog.Room{ID: 100008683, X: 0, Y: 0}
	base, err := StartMapState(r, 1, 0, 1)
	if err != nil {
		t.Fatal(err)
	}
	if base[2] != 0 || base[31] != 1 {
		t.Fatalf("base flags=%d/%d", base[2], base[31])
	}
	layer, err := StartMapState(r, 2, 1, 2)
	if err != nil {
		t.Fatal(err)
	}
	if layer[2] != 1 || layer[31] != 2 {
		t.Fatalf("layer flags=%d/%d", layer[2], layer[31])
	}
}
