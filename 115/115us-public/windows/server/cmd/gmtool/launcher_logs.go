// [115US-NEW:log-query] 二开新增（上游基线无此文件）
package main

// 日志查询 API（5051 管理后台，scope=logs）。
//
// 目的：排查线上问题时，AI/运维可以不经人工拷贝直接读取云服上的网关日志。
// 兼容的只读端点（v2目录发现/分块读取/系统诊断见 launcher_diagnostics.go）：
//   GET /api/logs/files                          白名单文件列表（存在性/大小/修改时间）
//   GET /api/logs/tail?file=&lines=              文件尾部 N 行（默认 200，上限 2000）
//   GET /api/logs/query?file=&kind=&grep=&since=&until=&limit=
//     规则过滤查询。events.jsonl 按 JSON 字段 kind/time 过滤；文本日志按行首
//     Go log 时间戳（2006/01/02 15:04:05）尽力解析。grep 对原始行做不区分大小写
//     子串匹配。返回文件中**最后** limit 条命中（环形缓冲，全文件流式扫描）。
//
// 安全口径：仅 admin/被授予 logs scope 的子GM 可访问；固定别名兼容旧工具，
// 精确路径限定在部署 runtime 日志内，排除存档、穿越和目录链接；全部只读。

import (
	"bufio"
	"encoding/json"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"strings"
	"time"
)

// logWhitelist 保留传统路径，文件不存在时也在清单中报告。
// 实际会话和轮换日志由 discoverDiagnosticLogs 自动发现。
var logWhitelist = []struct {
	Name string
	Rel  string
}{
	{"events.jsonl", filepath.Join("runtime", "wireprobe", "events.jsonl")},
	{"wireprobe_ready.json", filepath.Join("runtime", "wireprobe", "ready.json")},
	{"wireprobe-console.log", filepath.Join("runtime", "wireprobe-console.log")},
	{"gmtool.log", filepath.Join("runtime", "gmtool.log")},
	{"gmbridge.log", filepath.Join("runtime", "gmbridge.log")},
}

// resolveLogFile 按逻辑名查白名单，返回绝对（相对 root 解析后的）路径。
// 第二返回值 false = 不在白名单。
func (s *server) resolveLogFile(name string) (string, bool) {
	// Exact discovered paths are stable across launches; aliases are convenience only.
	if strings.HasPrefix(name, "runtime/") {
		if !diagnosticLogName(name) {
			return "", false
		}
		p, err := diagnosticPath(s.paths.root, name)
		return p, err == nil
	}
	if p := s.discoveredLogAlias(name); p != "" {
		return p, true
	}
	for _, w := range logWhitelist {
		if w.Name == name {
			rel := filepath.Clean(w.Rel)
			if strings.Contains(rel, "..") {
				return "", false
			}
			p, err := diagnosticPath(s.paths.root, rel)
			return p, err == nil
		}
	}
	return "", false
}

func isJSONLName(name string) bool { return strings.HasSuffix(name, ".jsonl") }

func (s *server) handleLogFiles(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	files, issues, truncated := s.discoverDiagnosticLogs()
	launcherJSON(w, 200, map[string]any{"ok": true, "api_version": 2, "files": files,
		"issues": issues, "discovery_truncated": truncated, "root": s.paths.root,
		"server_time": time.Now().Format(time.RFC3339),
		"note":        "name 是可直接读取的精确路径；别名自动选择最近修改文件，不代表运行中进程。"})
}

// readTailBytes 读文件尾部至多 maxBytes 字节；若被截断，丢掉第一行残段。
func readTailBytes(path string, maxBytes int64) ([]byte, bool, error) {
	f, err := os.Open(path)
	if err != nil {
		return nil, false, err
	}
	defer f.Close()
	fi, err := f.Stat()
	if err != nil {
		return nil, false, err
	}
	size := fi.Size()
	start := int64(0)
	if size > maxBytes {
		start = size - maxBytes
	}
	if _, err := f.Seek(start, io.SeekStart); err != nil {
		return nil, false, err
	}
	buf, err := io.ReadAll(f)
	if err != nil {
		return nil, false, err
	}
	truncated := start > 0
	if truncated {
		// 丢弃第一行残段
		if i := indexByte(buf, '\n'); i >= 0 {
			buf = buf[i+1:]
		} else {
			buf = buf[:0]
		}
	}
	return buf, truncated, nil
}

func indexByte(b []byte, c byte) int {
	for i, x := range b {
		if x == c {
			return i
		}
	}
	return -1
}

// logLine 是 tail/query 的统一输出行。Raw 过长时会被截断（raw_truncated=true）。
type logLine struct {
	LineNo       int    `json:"line_no"`
	Time         string `json:"time,omitempty"`
	Kind         string `json:"kind,omitempty"`
	Raw          string `json:"raw"`
	RawTruncated bool   `json:"raw_truncated,omitempty"`
}

// 单行输出上限 64KB：connection_panic_recovered 事件的 stack 字段是完整 Go 堆栈
// （常见 4~20KB），8KB 会截掉堆栈尾部；64KB 覆盖最坏情况又防止超大帧打爆响应。
const maxRawLineOut = 65536

func makeLogLine(no int, raw []byte) logLine {
	s := strings.TrimRight(string(raw), "\r\n")
	l := logLine{LineNo: no, Raw: s}
	if len(l.Raw) > maxRawLineOut {
		l.Raw = l.Raw[:maxRawLineOut]
		l.RawTruncated = true
	}
	return l
}

func (s *server) handleLogTail(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	name := r.URL.Query().Get("file")
	path, ok := s.resolveLogFile(name)
	if !ok {
		writeErr(w, 400, "file 不在白名单；先 GET /api/logs/files 看可读文件")
		return
	}
	lines := atoiDefault(r.URL.Query().Get("lines"), 200)
	if lines <= 0 || lines > 2000 {
		lines = 200
	}
	// 尾部最多读 8MB：events.jsonl 单帧 plain_hex 可达数 KB，2000 行上限留足余量。
	buf, truncated, err := readTailBytes(path, 8<<20)
	if err != nil {
		writeErr(w, 404, "读取失败：%v", err)
		return
	}
	all := strings.Split(string(buf), "\n")
	// 去掉末尾空行
	for len(all) > 0 && strings.TrimSpace(all[len(all)-1]) == "" {
		all = all[:len(all)-1]
	}
	if len(all) > lines {
		all = all[len(all)-lines:]
		truncated = true
	}
	out := make([]logLine, 0, len(all))
	for i, ln := range all {
		out = append(out, makeLogLine(i+1, []byte(ln)))
	}
	launcherJSON(w, 200, map[string]any{
		"ok": true, "file": name, "resolved_path": path, "returned": len(out), "truncated": truncated, "lines": out,
	})
}

// parseLogTime 尽力解析查询参数的 since/until。支持 RFC3339、本地 "2006-01-02 15:04:05"、
// "2006-01-02T15:04:05"、日期 "2006-01-02"。无时区的按服务器本地时间。
func parseLogTime(v string) (time.Time, bool) {
	v = strings.TrimSpace(v)
	if v == "" {
		return time.Time{}, false
	}
	if t, err := time.Parse(time.RFC3339Nano, v); err == nil {
		return t, true
	}
	for _, layout := range []string{"2006-01-02 15:04:05", "2006-01-02T15:04:05", "2006-01-02"} {
		if t, err := time.ParseInLocation(layout, v, time.Local); err == nil {
			return t, true
		}
	}
	return time.Time{}, false
}

// goLogPrefixTime 解析 gmtool.log/gmbridge.log 行首的 Go log 时间戳
// （"2006/01/02 15:04:05 "），不是该形状返回 false。
func goLogPrefixTime(line string) (time.Time, bool) {
	if len(line) < 19 {
		return time.Time{}, false
	}
	t, err := time.ParseInLocation("2006/01/02 15:04:05", line[:19], time.Local)
	if err != nil {
		return time.Time{}, false
	}
	return t, true
}

func (s *server) handleLogQuery(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	q := r.URL.Query()
	name := q.Get("file")
	path, ok := s.resolveLogFile(name)
	if !ok {
		writeErr(w, 400, "file 不在白名单；先 GET /api/logs/files 看可读文件")
		return
	}
	limit := atoiDefault(q.Get("limit"), 200)
	if limit <= 0 || limit > 1000 {
		limit = 200
	}
	kindSet := map[string]bool{}
	if ks := strings.TrimSpace(q.Get("kind")); ks != "" {
		for _, k := range strings.Split(ks, ",") {
			if k = strings.TrimSpace(k); k != "" {
				kindSet[k] = true
			}
		}
	}
	grep := strings.ToLower(strings.TrimSpace(q.Get("grep")))
	since, hasSince := parseLogTime(q.Get("since"))
	until, hasUntil := parseLogTime(q.Get("until"))
	// until 只给日期时放宽到当天结束（含当天）
	if hasUntil && len(strings.TrimSpace(q.Get("until"))) == 10 {
		until = until.Add(24*time.Hour - time.Nanosecond)
	}
	jsonl := isJSONLName(name)

	f, err := os.Open(path)
	if err != nil {
		writeErr(w, 404, "读取失败：%v", err)
		return
	}
	defer f.Close()
	fi, err := f.Stat()
	if err != nil {
		writeErr(w, 500, "读取失败：%v", err)
		return
	}
	// 单次查询最多扫描尾部 64MB，防止超大日志拖垮请求；命中是"取最后 limit 条"，
	// 从尾部扫全段即可保证拿到最新命中。
	const maxScan = 64 << 20
	size := fi.Size()
	scanTruncated := false
	if size > maxScan {
		if _, err := f.Seek(size-maxScan, io.SeekStart); err == nil {
			scanTruncated = true
		}
	}

	reader := bufio.NewReaderSize(f, 256<<10)
	// Keep the same buffered reader after discarding the partial first line.
	if scanTruncated {
		_, _ = reader.ReadBytes('\n')
	}
	ring := make([]logLine, 0, limit)
	matchedTotal := 0
	var scannedBytes int64
	lineNo := 0
	for {
		raw, err := reader.ReadBytes('\n')
		if len(raw) > 0 {
			scannedBytes += int64(len(raw))
			lineNo++
			trimmed := strings.TrimRight(string(raw), "\r\n")
			if trimmed != "" && logLineMatch(trimmed, jsonl, kindSet, grep, since, hasSince, until, hasUntil) {
				matchedTotal++
				ll := makeLogLine(lineNo, raw)
				fillLogLineMeta(trimmed, jsonl, &ll)
				if len(ring) < limit {
					ring = append(ring, ll)
				} else {
					copy(ring, ring[1:])
					ring[limit-1] = ll
				}
			}
		}
		if err != nil {
			break
		}
	}
	launcherJSON(w, 200, map[string]any{
		"ok":             true,
		"file":           name,
		"resolved_path":  path,
		"size":           size,
		"scanned_bytes":  scannedBytes,
		"scan_truncated": scanTruncated,
		"matched_total":  matchedTotal,
		"returned":       len(ring),
		"query": map[string]any{
			"kind": q.Get("kind"), "grep": q.Get("grep"),
			"since": q.Get("since"), "until": q.Get("until"), "limit": limit,
		},
		"lines": ring,
	})
}

// logLineMatch 判断一行是否命中过滤规则。grep 先行（最便宜），kind/time 后判。
func logLineMatch(line string, jsonl bool, kindSet map[string]bool, grep string, since time.Time, hasSince bool, until time.Time, hasUntil bool) bool {
	if grep != "" && !strings.Contains(strings.ToLower(line), grep) {
		return false
	}
	needMeta := len(kindSet) > 0 || hasSince || hasUntil
	if !needMeta {
		return true
	}
	var kind string
	var t time.Time
	var hasT bool
	if jsonl {
		var m map[string]any
		if json.Unmarshal([]byte(line), &m) != nil {
			return false
		}
		kind, _ = m["kind"].(string)
		if ts, _ := m["time"].(string); ts != "" {
			if pt, err := time.Parse(time.RFC3339Nano, ts); err == nil {
				t, hasT = pt, true
			}
		}
	} else {
		t, hasT = goLogPrefixTime(line)
	}
	if len(kindSet) > 0 && !kindSet[kind] {
		return false
	}
	// 行内没有可解析时间时：设置了时间过滤就不命中（宁缺勿滥，避免把无时间行混进结果）
	if (hasSince || hasUntil) && !hasT {
		return false
	}
	if hasSince && t.Before(since) {
		return false
	}
	if hasUntil && t.After(until) {
		return false
	}
	return true
}

// fillLogLineMeta 把行内的 time/kind 提到输出结构里，方便调用方直接展示。
func fillLogLineMeta(line string, jsonl bool, ll *logLine) {
	if jsonl {
		var m map[string]any
		if json.Unmarshal([]byte(line), &m) == nil {
			ll.Kind, _ = m["kind"].(string)
			ll.Time, _ = m["time"].(string)
		}
		return
	}
	if t, ok := goLogPrefixTime(line); ok {
		ll.Time = t.Format("2006-01-02 15:04:05")
	}
}
