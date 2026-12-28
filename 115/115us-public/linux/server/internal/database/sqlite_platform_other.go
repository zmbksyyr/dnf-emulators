//go:build !linux

package database

func sqlitePlatformParameters() string { return "" }
