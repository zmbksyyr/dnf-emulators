package resources

import (
	"context"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"sort"
	"time"

	"dfolauncher/internal/logbus"
)

// ManifestName 是发布包内"资源清单"的文件名（包根）。
//
// 路 1（zip 分发 + 自校验）的判据就是这个文件：包内每个受管文件的相对路径 + size + sha256 + 版本。
// 与发布仓库的 tools/manifest.json 同口径（那边是"包"的哈希，这里是"包内文件"的哈希），
// 所以同一个校验器既能核"从源链补下来的东西"，也能核"zip 解出来的东西"。
const ManifestName = "资源清单.json"

// ManifestSchema 是清单格式版本（将来加字段时用它判断兼容）。
const ManifestSchema = 1

// Entry 是清单里的一条受管文件。
type Entry struct {
	Path   string `json:"path"` // 包根相对路径（正斜杠）
	Size   int64  `json:"size"`
	SHA256 string `json:"sha256"`
}

// Manifest 是发布包内的资源清单。
type Manifest struct {
	Schema      int     `json:"schema"`
	Version     string  `json:"version"`      // 启动器版本（与 version.json 一致）
	GeneratedAt string  `json:"generated_at"` // RFC3339
	Entries     []Entry `json:"entries"`
}

// ManagedGlobs 是"受管文件"的包根相对匹配规则（唯一真源）。
//
// 与 internal/prebuilt 的受管包（server-bin / server-configs）以及内置释放范围保持一致：
//   - server/work/dfo-lan/configs/**                （server-configs 包 + 内置）
//   - server/work/dfo-lan/cmd/wireprobe/testdata/** （server-bin 包 + 内置）
//   - server/work/dfo-lan/runtime/*.bin             （server-bin 包 + 内置；网关 fixture）
//   - server/work/dfo-lan/bin/*.exe                 （server-bin 包）
//   - server/work/dfo_probe_tools/probe.exe         （server-bin 包）
//
// **只动这里列出的路径**：存档（runtime/storage/**）、设置、日志、客户端目录一律不在其中。
var ManagedGlobs = []string{
	"server/work/dfo-lan/configs/**",
	"server/work/dfo-lan/cmd/wireprobe/testdata/**",
	"server/work/dfo-lan/runtime/*.bin",
	"server/work/dfo-lan/bin/*.exe",
	"server/work/dfo_probe_tools/probe.exe",
}

// AuditReport 是"包内受管文件 vs 清单"的核对结果。
type AuditReport struct {
	// Total 是清单里的条目数。
	Total int `json:"total"`
	// Intact 是与清单逐字节一致的条目。
	Intact []string `json:"intact"`
	// Missing 是盘上找不到的条目。
	Missing []string `json:"missing"`
	// Corrupt 是盘上有、但内容与清单不符的条目（被改坏 / 换成了旧版）。
	Corrupt []string `json:"corrupt"`
	// Extra 是受管范围内、但清单没登记的条目（多半是历史残留）。
	Extra []string `json:"extra"`
	// Repaired 是这次按源链修好（重下 + 替换）的条目。
	Repaired []string `json:"repaired"`
	// BackupDir 是修复时的备份目录（没有修复时为空串）。
	BackupDir string `json:"backup_dir"`
}

// OK 报告"完整"（没有缺失、没有损坏）。
func (r AuditReport) OK() bool { return len(r.Missing) == 0 && len(r.Corrupt) == 0 }

// Verdict 是一句可放进日志/界面的结论。
func (r AuditReport) Verdict() string {
	switch {
	case r.Total == 0:
		return "没有资源清单可核（或清单为空）"
	case r.OK() && len(r.Extra) == 0:
		return fmt.Sprintf("完整：%d 个受管文件全部与清单一致", r.Total)
	case r.OK():
		return fmt.Sprintf("完整：%d 个受管文件与清单一致（另有 %d 个历史残留）", r.Total, len(r.Extra))
	default:
		return fmt.Sprintf("不完整：核对 %d 项，缺失 %d、被改坏 %d、历史残留 %d",
			r.Total, len(r.Missing), len(r.Corrupt), len(r.Extra))
	}
}

// BuildManifest 扫描包根，生成受管文件清单（用于打包时写进发布包）。
func BuildManifest(root, version string) (Manifest, error) {
	m := Manifest{Schema: ManifestSchema, Version: version, GeneratedAt: time.Now().Format(time.RFC3339)}
	for _, rel := range ManagedFiles(root) {
		full := filepath.Join(root, filepath.FromSlash(rel))
		info, err := os.Stat(full)
		if err != nil || !info.Mode().IsRegular() {
			continue
		}
		sum, err := hashFile(full)
		if err != nil {
			return m, err
		}
		m.Entries = append(m.Entries, Entry{Path: rel, Size: info.Size(), SHA256: sum})
	}
	return m, nil
}

// ManagedFiles 列出包根下**当前存在**的受管文件（包根相对、正斜杠、已排序）。
func ManagedFiles(root string) []string {
	var out []string
	for _, pattern := range ManagedGlobs {
		matches, err := filepath.Glob(filepath.Join(root, filepath.FromSlash(pattern)))
		if err != nil {
			continue
		}
		for _, hit := range matches {
			info, statErr := os.Stat(hit)
			if statErr != nil || !info.Mode().IsRegular() {
				continue
			}
			rel, relErr := filepath.Rel(root, hit)
			if relErr != nil {
				continue
			}
			out = append(out, filepath.ToSlash(rel))
		}
	}
	sort.Strings(out)
	return out
}

// LoadManifest 读发布包里的资源清单；文件不存在时返回 (零值, false, nil)。
func LoadManifest(root string) (Manifest, bool, error) {
	raw, err := os.ReadFile(filepath.Join(root, ManifestName))
	if err != nil {
		if os.IsNotExist(err) {
			return Manifest{}, false, nil
		}
		return Manifest{}, false, err
	}
	var m Manifest
	if err := json.Unmarshal(raw, &m); err != nil {
		return Manifest{}, false, fmt.Errorf("%s 解析失败：%w", ManifestName, err)
	}
	if m.Schema != ManifestSchema {
		return Manifest{}, false, fmt.Errorf("%s 的 schema=%d 不认识（本启动器只认 %d）", ManifestName, m.Schema, ManifestSchema)
	}
	return m, true, nil
}

// WriteManifest 把清单写到包根（打包脚本用；幂等，UTF-8 无 BOM）。
func WriteManifest(root string, m Manifest) error {
	raw, err := json.MarshalIndent(m, "", "  ")
	if err != nil {
		return err
	}
	return os.WriteFile(filepath.Join(root, ManifestName), append(raw, '\n'), 0o644)
}

// Audit 核对包根里的受管文件与清单是否一致（纯本地、零网络）。
//
// 这是路 1「zip 分发 + 自校验」与玩家「自检」共用的那一个校验器：
//
//	清单有、盘上没有   → Missing（缺失）
//	清单有、盘上有但不同 → Corrupt（被改坏 / 旧资源）
//	受管范围内、清单没有 → Extra（历史残留）
func Audit(root string, m Manifest) AuditReport {
	var rep AuditReport
	rep.Total = len(m.Entries)
	listed := make(map[string]bool, len(m.Entries))
	for _, e := range m.Entries {
		listed[e.Path] = true
		full := filepath.Join(root, filepath.FromSlash(e.Path))
		info, err := os.Stat(full)
		if err != nil || !info.Mode().IsRegular() {
			rep.Missing = append(rep.Missing, e.Path)
			continue
		}
		got, err := hashFile(full)
		if err != nil || got != e.SHA256 {
			rep.Corrupt = append(rep.Corrupt, e.Path)
			continue
		}
		rep.Intact = append(rep.Intact, e.Path)
	}
	for _, rel := range ManagedFiles(root) {
		if !listed[rel] {
			rep.Extra = append(rep.Extra, rel)
		}
	}
	return rep
}

// AuditAndRepair 是"自检 + 能修则修"的玩家可见入口：
// 先纯本地核一遍（零网络），有问题再按源链修（与"启动时校验"同一套逻辑），
// 最后把修复后的结论作为报告返回。
//
// 没有资源清单的包（不是 zip 路线的包）返回零值报告：那说明"该不该修"由启动时的受管资源
// 校验负责，这里不重复判断、也不报错。
func AuditAndRepair(ctx context.Context, root string, log *logbus.Bus) (AuditReport, error) {
	m, ok, err := LoadManifest(root)
	if err != nil {
		return AuditReport{}, err
	}
	if !ok {
		return AuditReport{}, nil
	}
	first := Audit(root, m)
	if first.OK() {
		return first, nil
	}
	rep, _, syncErr := SyncForced(ctx, root, root, log, Hooks{}, nil)
	if syncErr != nil {
		return first, syncErr
	}
	after := Audit(root, m)
	after.Repaired = append(after.Repaired, first.Missing...)
	after.Repaired = append(after.Repaired, first.Corrupt...)
	after.BackupDir = rep.BackupDir
	return after, nil
}
