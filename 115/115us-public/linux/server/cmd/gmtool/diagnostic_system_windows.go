//go:build windows

package main

import (
	"context"
	"encoding/base64"
	"encoding/binary"
	"encoding/json"
	"os"
	"os/exec"
	"path/filepath"
	"syscall"
	"time"
	"unicode/utf16"
)

// Fixed local queries only. Do not return CommandLine (may contain credentials).
// Extract just -out, -root, -storage and -profile to explain log/config locations.
func diagnosticSystem(parent context.Context) map[string]any {
	const script = `$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false)
$names=@('wireprobe-pvf.exe','gmtool.exe','gmbridge.exe','ServerLauncher.exe','dfolauncher.exe')
$processes=@(Get-CimInstance Win32_Process | Where-Object { ($names -contains $_.Name) -or ($_.Name -like 'wireprobe*.exe') } | ForEach-Object {
  $paths=@{}
  foreach($flag in @('out','root','storage','profile')) {
    $pattern='(?:^|\s)-'+$flag+'(?:=|\s+)(?:"([^"]+)"|([^\s]+))'
    $match=[regex]::Match($_.CommandLine,$pattern)
    if($match.Success){$paths[$flag]=($match.Groups[1].Value+$match.Groups[2].Value)}
  }
  $created=$null
  if($_.CreationDate){$created=$_.CreationDate.ToString('o')}
  @{name=$_.Name;pid=$_.ProcessId;parent_pid=$_.ParentProcessId;executable=$_.ExecutablePath;created=$created;paths=$paths}
})
$system=Get-CimInstance Win32_OperatingSystem
$disks=@(Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' | Select-Object DeviceID,Size,FreeSpace)
$ports=@(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Where-Object {$_.OwningProcess -in $processes.pid} | Select-Object LocalAddress,LocalPort,OwningProcess)
@{processes=$processes;listening=$ports;disks=$disks;memory_total_kb=$system.TotalVisibleMemorySize;memory_free_kb=$system.FreePhysicalMemory;last_boot=$system.LastBootUpTime.ToString('o')} | ConvertTo-Json -Depth 6 -Compress`
	units := utf16.Encode([]rune(script))
	data := make([]byte, len(units)*2)
	for i, u := range units {
		binary.LittleEndian.PutUint16(data[i*2:], u)
	}
	ctx, cancel := context.WithTimeout(parent, 12*time.Second)
	defer cancel()
	powershell := filepath.Join(os.Getenv("SystemRoot"), "System32", "WindowsPowerShell", "v1.0", "powershell.exe")
	cmd := exec.CommandContext(ctx, powershell, "-NoProfile", "-NonInteractive", "-EncodedCommand", base64.StdEncoding.EncodeToString(data))
	cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true, CreationFlags: 0x08000000}
	b, err := cmd.Output()
	if err != nil {
		return map[string]any{"available": false, "error": "系统只读查询失败或超时；日志接口仍可独立使用"}
	}
	var result map[string]any
	if json.Unmarshal(b, &result) != nil {
		return map[string]any{"available": false, "error": "系统查询返回格式异常"}
	}
	result["available"] = true
	return result
}
