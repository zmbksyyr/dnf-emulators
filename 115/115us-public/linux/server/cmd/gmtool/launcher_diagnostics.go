package main

// Read-only diagnostics share the existing authenticated logs scope. No arbitrary
// filesystem, shell, SQL or service-control endpoint is exposed.
import (
	"context"
	"crypto/sha256"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"io/fs"
	"net/http"
	"os"
	"path/filepath"
	"runtime"
	"runtime/debug"
	"sort"
	"strconv"
	"strings"
	"time"

	"dfolan/internal/localgm"
)

// Reject junctions/symlinks, absolute paths and traversal on every component,
// including intermediate directories. Missing files remain reportable as missing.
func diagnosticPath(root, rel string) (string, error) {
	rel = filepath.FromSlash(rel)
	if rel == "" || filepath.IsAbs(rel) || strings.Contains(rel, ":") {
		return "", fmt.Errorf("invalid relative path")
	}
	parts := strings.Split(strings.ReplaceAll(rel, "\\", "/"), "/")
	for _, part := range parts {
		if part == "" || part == "." || part == ".." {
			return "", fmt.Errorf("invalid path component")
		}
	}
	base, err := filepath.Abs(root)
	if err != nil {
		return "", err
	}
	base, err = filepath.EvalSymlinks(base)
	if err != nil {
		return "", err
	}
	p := base
	for _, part := range parts {
		p = filepath.Join(p, part)
		info, e := os.Lstat(p)
		if os.IsNotExist(e) {
			continue
		}
		if e != nil {
			return "", e
		}
		if info.Mode()&(os.ModeSymlink|os.ModeIrregular) != 0 {
			return "", fmt.Errorf("linked path refused")
		}
	}
	resolved, e := filepath.EvalSymlinks(p)
	if e == nil && !strings.EqualFold(filepath.Clean(resolved), filepath.Clean(p)) {
		return "", fmt.Errorf("redirected path refused")
	}
	if e != nil && !os.IsNotExist(e) {
		return "", e
	}
	return p, nil
}

func diagnosticLogName(rel string) bool {
	rel = strings.ReplaceAll(rel, "\\", "/")
	if !strings.HasPrefix(rel, "runtime/") {
		return false
	}
	for _, part := range strings.Split(strings.ToLower(rel), "/") {
		if part == "storage" || part == "pgdata" || strings.Contains(part, "secret") || strings.Contains(part, "auth") || strings.Contains(part, "token") {
			return false
		}
	}
	name := filepath.Base(rel)
	if strings.HasSuffix(name, ".gz") {
		name = strings.TrimSuffix(name, ".gz")
	}
	for _, marker := range []string{".log.", ".jsonl.", ".err.", ".out."} {
		if i := strings.LastIndex(name, marker); i >= 0 {
			suffix := name[i+len(marker):]
			valid := suffix != ""
			for _, c := range suffix {
				if (c < '0' || c > '9') && c != '-' && c != '_' && c != '.' {
					valid = false
				}
			}
			if valid {
				return true
			}
		}
	}
	switch strings.ToLower(filepath.Ext(name)) {
	case ".log", ".jsonl", ".err", ".out":
		return true
	}
	return name == "ready.json"
}

type diagnosticFile struct {
	Name     string `json:"name"`
	Rel      string `json:"rel"`
	Exists   bool   `json:"exists"`
	Size     int64  `json:"size"`
	Modified string `json:"modified,omitempty"`
	Error    string `json:"error,omitempty"`
}

func (s *server) discoverDiagnosticLogs() ([]diagnosticFile, []string, bool) {
	files, issues := []diagnosticFile{}, []string{}
	base, err := diagnosticPath(s.paths.root, "runtime")
	if err != nil {
		return files, []string{err.Error()}, false
	}
	root, err := filepath.Abs(s.paths.root)
	if err != nil {
		return files, []string{err.Error()}, false
	}
	root, err = filepath.EvalSymlinks(root)
	if err != nil {
		return files, []string{err.Error()}, false
	}
	count, truncated := 0, false
	err = filepath.WalkDir(base, func(p string, d fs.DirEntry, walkErr error) error {
		count++
		if count > 20000 {
			truncated = true
			return fs.SkipAll
		}
		rel, e := filepath.Rel(root, p)
		if e != nil {
			return e
		}
		rel = filepath.ToSlash(rel)
		if walkErr != nil {
			issues = append(issues, rel+": "+walkErr.Error())
			if d != nil && d.IsDir() {
				return fs.SkipDir
			}
			return nil
		}
		if d.Type()&(os.ModeSymlink|os.ModeIrregular) != 0 {
			issues = append(issues, rel+": linked path skipped")
			if d.IsDir() {
				return fs.SkipDir
			}
			return nil
		}
		if d.IsDir() {
			if strings.Count(rel, "/") > 5 {
				truncated = true
				issues = append(issues, rel+": discovery depth limit reached")
				return fs.SkipDir
			}
			if p != base && (strings.EqualFold(d.Name(), "storage") || strings.EqualFold(d.Name(), "pgdata")) {
				return fs.SkipDir
			}
			return nil
		}
		if !diagnosticLogName(rel) {
			return nil
		}
		entry := diagnosticFile{Name: rel, Rel: rel}
		if _, e := diagnosticPath(s.paths.root, rel); e != nil {
			entry.Error = e.Error()
		} else if info, e := d.Info(); e != nil {
			entry.Error = e.Error()
		} else if info.Mode().IsRegular() {
			entry.Exists, entry.Size, entry.Modified = true, info.Size(), info.ModTime().Format(time.RFC3339Nano)
		}
		files = append(files, entry)
		return nil
	})
	if err != nil {
		issues = append(issues, err.Error())
	}
	// Keep missing traditional locations visible, so a missing file is never an
	// empty successful search result. Exact discovered paths are always listed.
	seen := map[string]bool{}
	for _, f := range files {
		seen[f.Rel] = true
	}
	for _, wl := range logWhitelist {
		rel := filepath.ToSlash(wl.Rel)
		if !seen[rel] {
			files = append(files, diagnosticFile{Name: rel, Rel: rel})
		}
	}
	sort.Slice(files, func(i, j int) bool { return files[i].Rel < files[j].Rel })
	return files, issues, truncated
}

func (s *server) discoveredLogAlias(name string) string {
	names := map[string]string{"events.jsonl": "events.jsonl", "wireprobe_ready.json": "ready.json", "wireprobe-console.log": "wireprobe-console.log", "gmtool.log": "gmtool.log", "gmbridge.log": "gmbridge.log", "gateway.err": "gateway.err", "gateway.out": "gateway.out", "helper.err": "helper.err", "helper.out": "helper.out"}
	base, ok := names[name]
	if !ok {
		return ""
	}
	files, _, _ := s.discoverDiagnosticLogs()
	var best diagnosticFile
	var bestTime time.Time
	for _, f := range files {
		if f.Exists && filepath.Base(f.Rel) == base {
			stamp, _ := time.Parse(time.RFC3339Nano, f.Modified)
			if best.Rel == "" || stamp.After(bestTime) {
				best, bestTime = f, stamp
			}
		}
	}
	if best.Rel == "" {
		return ""
	}
	p, _ := diagnosticPath(s.paths.root, best.Rel)
	return p
}

// Byte paging preserves long lines and encodings. Capture an end offset once;
// subsequent appends do not extend the download. Prefix/end fingerprints detect
// truncation and common rotation/replacement; this is not an atomic disk snapshot.
func diagnosticSnapshot(f *os.File, size int64) (string, error) {
	h := sha256.New()
	fmt.Fprintf(h, "%d:", size)
	for _, off := range []int64{0, max(int64(0), size-4096)} {
		n := min(int64(4096), size-off)
		b := make([]byte, n)
		if n > 0 {
			if _, err := f.ReadAt(b, off); err != nil {
				return "", err
			}
		}
		h.Write(b)
	}
	return hex.EncodeToString(h.Sum(nil)), nil
}

func (s *server) handleDiagnosticRead(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, 405, "仅支持 GET")
		return
	}
	q := r.URL.Query()
	name := q.Get("file")
	// No moving aliases for paging, otherwise a restart could mix two sessions.
	if !strings.HasPrefix(name, "runtime/") || !diagnosticLogName(name) {
		writeErr(w, 400, "请使用 files 返回的 runtime/ 精确路径")
		return
	}
	p, err := diagnosticPath(s.paths.root, name)
	if err != nil {
		writeErr(w, 400, "路径拒绝：%v", err)
		return
	}
	f, err := os.Open(p)
	if err != nil {
		writeErr(w, 404, "日志文件不可读：%v", err)
		return
	}
	defer f.Close()
	info, err := f.Stat()
	if err != nil || !info.Mode().IsRegular() {
		writeErr(w, 400, "不是普通文件")
		return
	}
	offset := int64(0)
	if q.Has("offset") {
		offset, err = strconv.ParseInt(q.Get("offset"), 10, 64)
		if err != nil || offset < 0 {
			writeErr(w, 400, "offset 无效")
			return
		}
	}
	end := info.Size()
	if q.Has("end") {
		end, err = strconv.ParseInt(q.Get("end"), 10, 64)
		if err != nil || end < 0 {
			writeErr(w, 400, "end 无效")
			return
		}
	}
	if offset > end || end > info.Size() {
		writeErr(w, 409, "日志已缩短或读取范围失效，请重新获取")
		return
	}
	stamp, err := diagnosticSnapshot(f, end)
	if err != nil {
		writeErr(w, 409, "快照边界读取失败")
		return
	}
	if q.Get("snapshot") != "" && q.Get("snapshot") != stamp {
		writeErr(w, 409, "日志已替换或改写，请重新获取，不能混合旧下载")
		return
	}
	if offset > 0 && q.Get("snapshot") == "" {
		writeErr(w, 400, "续读必须携带 snapshot")
		return
	}
	n := min(int64(1<<20), end-offset)
	data := make([]byte, n)
	if n > 0 {
		if _, err = f.ReadAt(data, offset); err != nil {
			writeErr(w, 409, "日志读取期间发生变化")
			return
		}
	}
	stampAfter, err := diagnosticSnapshot(f, end)
	if err != nil || stampAfter != stamp {
		writeErr(w, 409, "日志读取期间发生变化")
		return
	}
	w.Header().Set("Cache-Control", "no-store")
	launcherJSON(w, 200, map[string]any{"ok": true, "file": name, "offset": offset, "next_offset": offset + n, "end": end, "snapshot": stamp, "eof": offset+n == end, "data_base64": base64.StdEncoding.EncodeToString(data), "chunk_sha256": fmt.Sprintf("%x", sha256.Sum256(data)), "appended_bytes": info.Size() - end})
}

func diagnosticMetadata(p string, hash bool) map[string]any {
	m := map[string]any{"path": p, "exists": false}
	info, err := os.Stat(p)
	if err != nil {
		m["error"] = err.Error()
		return m
	}
	m["exists"], m["size"], m["modified"] = true, info.Size(), info.ModTime().Format(time.RFC3339Nano)
	if hash && info.Mode().IsRegular() {
		if info.Size() > 128<<20 {
			m["hash_error"] = "file exceeds 128MB budget"
			return m
		}
		f, err := os.Open(p)
		if err != nil {
			m["hash_error"] = err.Error()
			return m
		}
		defer f.Close()
		h := sha256.New()
		_, err = io.Copy(h, io.LimitReader(f, 129<<20))
		after, statErr := f.Stat()
		if err == nil && statErr == nil && info.Size() == after.Size() && info.ModTime() == after.ModTime() {
			m["sha256"] = hex.EncodeToString(h.Sum(nil))
		} else {
			m["hash_error"] = "file changed or read failed"
		}
	}
	return m
}

func (s *server) handleDiagnostics(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, 405, "仅支持 GET")
		return
	}
	files, issues, truncated := s.discoverDiagnosticLogs()
	exe, _ := os.Executable()
	cwd, _ := os.Getwd()
	hostname, _ := os.Hostname()
	build := map[string]any{"go": runtime.Version()}
	if bi, ok := debug.ReadBuildInfo(); ok {
		build["module"] = bi.Main.Path
		for _, v := range bi.Settings {
			if strings.HasPrefix(v.Key, "vcs.") {
				build[v.Key] = v.Value
			}
		}
	}
	binaries := []map[string]any{}
	for _, rel := range []string{"bin/gmtool.exe", "bin/wireprobe-pvf.exe", "bin/dfolauncher.exe", "ServerLauncher.exe", "gmbridge/gmbridge.exe"} {
		p, e := diagnosticPath(s.paths.root, rel)
		if e == nil {
			m := diagnosticMetadata(p, true)
			m["identity"] = "file_on_disk_not_proof_of_running_version"
			binaries = append(binaries, m)
		}
	}
	bridge := map[string]any{"available": false}
	if s.dbPath != "" {
		if d, e := localgm.Read(s.dbPath); e == nil {
			bridge["descriptor_pid"], bridge["database"] = d.PID, d.Database
			ctx, cancel := context.WithTimeout(r.Context(), 2*time.Second)
			res, e := localgm.Call(ctx, d, nil)
			cancel()
			bridge["available"] = e == nil && res.Status == 200
			if e != nil {
				bridge["error"] = "在线桥健康读取失败"
			}
		} else {
			bridge["error"] = "在线桥描述文件缺失、无效或存档不匹配"
		}
	}
	storage := []map[string]any{}
	if s.dbPath != "" {
		for _, suffix := range []string{"", "-wal", "-shm"} {
			storage = append(storage, diagnosticMetadata(s.dbPath+suffix, false))
		}
	}
	w.Header().Set("Cache-Control", "no-store")
	system := diagnosticSystem(r.Context())
	if processes, ok := system["processes"].([]any); ok {
		for _, entry := range processes {
			if proc, ok := entry.(map[string]any); ok {
				if path, ok := proc["executable"].(string); ok && path != "" {
					proc["executable_on_disk"] = diagnosticMetadata(path, true)
				}
			}
		}
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "api_version": 2, "server_time": time.Now().Format(time.RFC3339Nano), "hostname": hostname, "os": runtime.GOOS, "arch": runtime.GOARCH, "root": s.paths.root, "cwd": cwd, "gmtool_pid": os.Getpid(), "gmtool_started": s.started, "gmtool_executable": diagnosticMetadata(exe, true), "build": build, "binaries": binaries, "storage": storage, "storage_config": s.paths.storage, "gateway_bridge": bridge, "system": system, "files": files, "issues": issues, "discovery_truncated": truncated, "limits": map[string]any{"query_tail_bytes": 64 << 20, "tail_bytes": 8 << 20, "read_chunk_bytes": 1 << 20, "discovery_entries": 20000, "scope": "deployment runtime logs; storage contents and arbitrary disk paths excluded"}})
}

func diagnosticSensitive(key string) bool {
	k := strings.ToLower(key)
	for _, word := range []string{"password", "passwd", "secret", "token", "credential", "private", "cookie", "authorization", "dsn", "apikey", "api_key", "access_key", "auth", "signing", "encryption"} {
		if strings.Contains(k, word) {
			return true
		}
	}
	return k == "key" || strings.HasSuffix(k, "_key")
}

func diagnosticRedact(v any) any {
	switch x := v.(type) {
	case map[string]any:
		out := map[string]any{}
		for k, v := range x {
			if diagnosticSensitive(k) {
				out[k] = "[REDACTED]"
			} else if strings.EqualFold(k, "args") || strings.EqualFold(k, "arguments") || strings.EqualFold(k, "command") {
				out[k] = "[OMITTED: opaque command arguments]"
			} else {
				out[k] = diagnosticRedact(v)
			}
		}
		return out
	case []any:
		out := make([]any, len(x))
		for i, v := range x {
			out[i] = diagnosticRedact(v)
		}
		return out
	default:
		return v
	}
}

// Config reads intentionally use named operational files, not arbitrary JSON:
// large game catalogs and credentials do not become an accidental export API.
var diagnosticConfigs = []string{"configs/pvf-default.json", "configs/channel.local.json", "configs/activity-settings.json", "configs/pvf-drop-policy.json", "configs/pvf-enhancement-policy.json", "runtime/storage/local.json"}

func (s *server) handleDiagnosticConfig(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, 405, "仅支持 GET")
		return
	}
	name := r.URL.Query().Get("file")
	if name == "" {
		launcherJSON(w, 200, map[string]any{"ok": true, "files": diagnosticConfigs})
		return
	}
	allowed := false
	for _, n := range diagnosticConfigs {
		if n == name {
			allowed = true
		}
	}
	if !allowed {
		writeErr(w, 400, "配置不在只读清单")
		return
	}
	p, e := diagnosticPath(s.paths.root, name)
	if e != nil {
		writeErr(w, 400, "配置路径拒绝")
		return
	}
	f, e := os.Open(p)
	if e != nil {
		writeErr(w, 404, "配置文件不可读：%v", e)
		return
	}
	defer f.Close()
	b, e := io.ReadAll(io.LimitReader(f, (2<<20)+1))
	if e != nil || len(b) > 2<<20 {
		writeErr(w, 413, "配置超过2MB或读取失败")
		return
	}
	var v any
	if json.Unmarshal([]byte(strings.TrimPrefix(string(b), "\ufeff")), &v) != nil {
		writeErr(w, 422, "配置不是有效JSON")
		return
	}
	w.Header().Set("Cache-Control", "no-store")
	launcherJSON(w, 200, map[string]any{"ok": true, "file": name, "content": diagnosticRedact(v), "sha256_on_disk": fmt.Sprintf("%x", sha256.Sum256(b)), "redacted": true, "note": "磁盘配置不等于运行中已加载配置"})
}
