//go:build !linux

package main

import (
	"io"
	"os"
)

func openEventLog(path string) (io.WriteCloser, error) {
	return os.OpenFile(path, os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0600)
}
func configureRuntimeLog(dir string) (func(), error) { return func() {}, nil }
