package main

import "fmt"

// Both IDs come from the actual registration tables, not an ID delta applied
// to unrelated commands. 560 registers 144f57fa0 at 144f659d0 with edx=2496;
// its second prelogin command stays 1554 (144f659b9 -> 144f5a300).
func preloginCommand(build string) (uint16, error) {
	switch build {
	case "55.9.19.0":
		return 2459, nil
	case "56.0.21.0":
		return 2496, nil
	default:
		return 0, fmt.Errorf("unsupported client protocol build %q", build)
	}
}
