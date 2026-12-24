// [115US-NEW:gmtool-5051] 二开新增（上游基线无此文件）
//go:build !windows

package main

// exeFileVersion 非 Windows 平台无 VERSIONINFO 可读，返回空串（版本号由后台手动定义）。
func exeFileVersion(string) string { return "" }
