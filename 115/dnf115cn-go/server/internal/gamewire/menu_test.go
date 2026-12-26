package gamewire

import (
	"bytes"
	"testing"
)

func TestMenuReturnAndExitShapes(t *testing.T) {
	if e := ValidateMenu(7, nil); e != nil {
		t.Fatal(e)
	}
	if e := ValidateMenu(7, []byte{1}); e == nil {
		t.Fatal("accepted unexpected menu data")
	}
	if e := ValidateMenu(3, make([]byte, 16)); e != nil {
		t.Fatal(e)
	}
	p := make([]byte, 16)
	p[4] = 1
	if e := ValidateMenu(3, p); e == nil {
		t.Fatal("accepted invalid exit flags")
	}
	if !bytes.Equal(MenuAck(), []byte{1, 0, 0, 0, 0}) {
		t.Fatal("native mandatory u32 missing")
	}
}
