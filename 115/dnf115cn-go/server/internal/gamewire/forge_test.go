package gamewire

import "testing"

func TestEncodeForgeSuccessLayoutWon(t *testing.T) {
	got, err := EncodeForgeSuccess(ForgeResultInput{
		MaterialSlot: 71, Remaining: 476, Before: 0, After: 1, Won: true, Space: 0, Slot: 2,
	})
	if err != nil {
		t.Fatal(err)
	}
	want := []byte{
		0x01, 0x47, 0x00, 0xdc, 0x01, 0x00, 0x00,
		0x00, 0x00, 0x01, 0x00, 0x02, 0x00, 0x00, 0x00, 0x00,
	}
	if len(got) != 16 || string(got) != string(want) {
		t.Fatalf("receipt = %x, want %x", got, want)
	}
}

func TestEncodeForgeSuccessLayoutLostAndWorn(t *testing.T) {
	got, err := EncodeForgeSuccess(ForgeResultInput{
		MaterialSlot: 72, Remaining: 0, Before: 10, After: 10, Won: false, Space: 3, Slot: 14,
	})
	if err != nil {
		t.Fatal(err)
	}
	want := []byte{
		0x01, 0x48, 0x00, 0x00, 0x00, 0x00, 0x00,
		0x0a, 0x01, 0x0a, 0x03, 0x0e, 0x00, 0x00, 0x00, 0x00,
	}
	if len(got) != 16 || string(got) != string(want) {
		t.Fatalf("receipt = %x, want %x", got, want)
	}
}

func TestEncodeForgeFailureLayout(t *testing.T) {
	if got := EncodeForgeFailure(ForgeFailureCode); len(got) != 4 || string(got) != "\x00\x01\x00\x00" {
		t.Fatalf("failure = %x, want 00010000", got)
	}
	if got := EncodeForgeFailure(0x1234); string(got) != "\x00\x34\x12\x00" {
		t.Fatalf("custom failure = %x", got)
	}
}

func TestEncodeForgeSuccessRejectsBadInput(t *testing.T) {
	cases := []ForgeResultInput{
		{MaterialSlot: -1, Space: 0, Slot: 2},
		{MaterialSlot: 1, Space: 1, Slot: 2},
		{MaterialSlot: 1, Space: 0, Slot: -1},
		{MaterialSlot: 1, Space: 0, Slot: 2, Before: 128},
		{MaterialSlot: 1, Space: 0, Slot: 2, After: 128},
	}
	for _, in := range cases {
		if _, err := EncodeForgeSuccess(in); err == nil {
			t.Fatalf("accepted bad input %+v", in)
		}
	}
}
