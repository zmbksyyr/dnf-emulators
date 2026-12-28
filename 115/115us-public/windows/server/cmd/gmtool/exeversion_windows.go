// [115US-NEW:gmtool-5051] 二开新增（上游基线无此文件）
//go:build windows

package main

import (
	"strings"
	"unsafe"

	"golang.org/x/sys/windows"
)

// exeFileVersion 读取 exe 文件属性里的 FileVersion（VERSIONINFO）；无版本资源时返回空串。
// 用于登录器分发（data/launcher/DFOplayer.exe）的版本号自动识别。
func exeFileVersion(path string) string {
	var zero windows.Handle
	size, err := windows.GetFileVersionInfoSize(path, &zero)
	if err != nil || size == 0 {
		return ""
	}
	data := make([]byte, size)
	if err := windows.GetFileVersionInfo(path, 0, size, unsafe.Pointer(&data[0])); err != nil {
		return ""
	}
	var strPtr *uint16
	var strLen uint32
	for _, sub := range []string{
		`\StringFileInfo\040904b0\FileVersion`, // goversioninfo 默认（英语 · Unicode）
		`\StringFileInfo\040904e4\FileVersion`, // 英语 · ANSI
	} {
		strPtr, strLen = nil, 0
		if err := windows.VerQueryValue(unsafe.Pointer(&data[0]), sub, unsafe.Pointer(&strPtr), &strLen); err == nil && strPtr != nil && strLen > 0 {
			return trimFileVersion(windows.UTF16PtrToString(strPtr))
		}
	}
	return ""
}

// trimFileVersion "0.5.0.0" → "0.5.0"（去掉末尾多余的 .0 段）。
func trimFileVersion(v string) string {
	v = strings.TrimSpace(v)
	for strings.Count(v, ".") > 2 && strings.HasSuffix(v, ".0") {
		v = strings.TrimSuffix(v, ".0")
	}
	return v
}
