package main

import (
	"context"
	"crypto/sha256"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"time"

	"dfolan/internal/database"
)

func main() {
	if len(os.Args) == 4 && os.Args[1] == "snapshot-file" {
		if err := snapshotFile(os.Args[2], os.Args[3]); err != nil {
			fmt.Fprintln(os.Stderr, err)
			os.Exit(1)
		}
		return
	}
	if len(os.Args) != 3 {
		fmt.Fprintln(os.Stderr, "usage: cloudsnapshot <sqlite path> <private backup directory>")
		os.Exit(2)
	}
	ctx, cancel := context.WithTimeout(context.Background(), 30*time.Minute)
	defer cancel()
	entry, err := database.Backup(ctx, database.SQLiteTarget(os.Args[1]), os.Args[2], nil)
	if err == nil {
		err = database.VerifyBackup(entry)
	}
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
	result := struct {
		Path string `json:"path"`
		Hash string `json:"hash"`
	}{filepath.Join(entry.Directory, entry.Files[0].Name), entry.Files[0].SHA256}
	if err := json.NewEncoder(os.Stdout).Encode(result); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}

func snapshotFile(source, target string) (err error) {
	in, err := os.Open(source)
	if err != nil {
		return fmt.Errorf("open live file: %w", err)
	}
	defer in.Close()
	info, err := in.Stat()
	if err != nil {
		return err
	}
	if !info.Mode().IsRegular() {
		return fmt.Errorf("source is not a regular file: %s", source)
	}
	out, err := os.OpenFile(target, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0600)
	if err != nil {
		return err
	}
	defer func() {
		if err != nil {
			_ = os.Remove(target)
		}
	}()
	hash := sha256.New()
	_, err = io.CopyN(io.MultiWriter(out, hash), in, info.Size())
	if closeErr := out.Close(); err == nil {
		err = closeErr
	}
	if err != nil {
		return fmt.Errorf("copy live file: %w", err)
	}
	return json.NewEncoder(os.Stdout).Encode(struct {
		Path string `json:"path"`
		Hash string `json:"hash"`
		Bytes int64 `json:"bytes"`
	}{target, fmt.Sprintf("%X", hash.Sum(nil)), info.Size()})
}
