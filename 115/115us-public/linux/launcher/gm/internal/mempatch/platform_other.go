//go:build !windows

package mempatch

// SetClientPathHint has no process-patching role on the Linux management host.
func SetClientPathHint(string) {}
