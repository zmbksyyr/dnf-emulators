//go:build linux

package main

import (
	"dfolan/internal/rotatelog"
	"io"
	"log"
	"path/filepath"
)

func openEventLog(path string) (io.WriteCloser, error) {
	return rotatelog.Open(path, 32<<20, 3)
}
func configureRuntimeLog(dir string) (func(), error) {
	w, err := rotatelog.Open(filepath.Join(dir, "server.log"), 16<<20, 3)
	if err != nil {
		return nil, err
	}
	previous := log.Writer()
	log.SetOutput(w)
	return func() { log.SetOutput(previous); w.Close() }, nil
}
