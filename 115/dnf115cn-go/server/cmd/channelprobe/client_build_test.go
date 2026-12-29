package main

import "testing"

func TestPreloginCommandUsesExactBuildRegistration(t *testing.T) {
	for build, want := range map[string]uint16{"55.9.19.0": 2459, "56.0.21.0": 2496} {
		if got, err := preloginCommand(build); err != nil || got != want {
			t.Fatalf("%s=%d, %v want %d", build, got, err, want)
		}
	}
	if _, err := preloginCommand("other"); err == nil {
		t.Fatal("unknown protocol accepted")
	}
}
