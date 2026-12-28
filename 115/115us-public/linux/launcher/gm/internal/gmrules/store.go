package gmrules

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"time"
)

// 存放约定（与 110 一致：规则文件跟服务端运行目录放在一起，带 .bak 与 .lock）：
//
//	<root>/server/work/dfo-lan/runtime/storage/dungeon-rules.json
//	<root>/server/work/dfo-lan/runtime/storage/dungeon-rules.json.bak
//	<root>/server/work/dfo-lan/runtime/storage/dungeon-rules.json.lock
//
// runtime/storage 是服务端自己的可写运行目录（local.json / pgdata / redis.conf 都在这），
// 既不会被 git 跟踪，也在启动器与服务端两侧都能定位到。
const (
	FileName     = "dungeon-rules.json"
	BackupSuffix = ".bak"
	LockSuffix   = ".lock"
	// MaxImportBytes 是单次批量导入接受的总字节数（110 同样是 2 MB 上限）。
	MaxImportBytes = 2 << 20
	// MaxImportFiles 是单次批量导入的文件数上限（110 同样是 32 个）。
	MaxImportFiles = 32
	// lockStaleAfter 之后视为陈旧锁（上一次写入被强杀），允许接管。
	lockStaleAfter = 2 * time.Minute
)

// Store 是规则文件的读写入口。零值不可用，请用 NewStore。
type Store struct {
	// Path 是规则文件路径。
	Path string
	// CatalogVersion 是当前副本目录指纹：Load 时用来提示「规则文件与当前目录不匹配」。
	CatalogVersion string
}

// NewStore 依据 115us 环境根目录构造 Store。
func NewStore(root string) Store {
	return Store{Path: filepath.Join(root, "server", "work", "dfo-lan", "runtime", "storage", FileName)}
}

// Load 读取规则文件。
//   - 文件不存在：返回一份带当前目录指纹的空规则集（首次使用，不是错误）；
//   - 文件损坏：回落到 .bak；.bak 也不可用才报错，并把损坏文件留在原地供排查；
//   - catalogVersion 不匹配：不报错（服务端可能刚换了客户端资源），由界面提示。
func (s Store) Load() (Set, error) {
	if strings.TrimSpace(s.Path) == "" {
		return Set{}, errors.New("规则文件路径为空")
	}
	data, err := os.ReadFile(s.Path)
	if err != nil {
		if os.IsNotExist(err) {
			return NewSet(s.CatalogVersion), nil
		}
		return Set{}, err
	}
	set, err := decodeSet(data)
	if err == nil {
		return set, nil
	}
	backup := s.Path + BackupSuffix
	if bak, bakErr := os.ReadFile(backup); bakErr == nil {
		if restored, decodeErr := decodeSet(bak); decodeErr == nil {
			return restored, fmt.Errorf("规则文件损坏（%v），已回退到 .bak；请检查后重新保存", err)
		}
	}
	return Set{}, fmt.Errorf("规则文件无法解析，且 .bak 不可用：%w", err)
}

// decodeSet 解析规则文件并补齐缺省字段（Normalize），避免「字段缺失」被当成 0 倍。
func decodeSet(data []byte) (Set, error) {
	var set Set
	if err := json.Unmarshal(data, &set); err != nil {
		return Set{}, err
	}
	if set.SchemaVersion == 0 {
		set.SchemaVersion = SchemaVersion
	}
	for i := range set.Rules {
		set.Rules[i].Normalize()
	}
	set.KeepOneEnabled("")
	return set, nil
}

// Save 校验并落盘整份规则集，返回落盘后的集合（revision 已换新）。
// 只做结构与字段校验：规则允许「先写好、等补丁到位再生效」，
// 能力位不支持的项由调用方通过 CapabilityWarnings 提示，不阻止保存。
// 写入顺序：先轮转 .bak，再原子替换主文件；失败不会留下半截文件。
func (s Store) Save(next Set) (Set, error) {
	if strings.TrimSpace(s.Path) == "" {
		return Set{}, errors.New("规则文件路径为空")
	}
	if next.SchemaVersion == 0 {
		next.SchemaVersion = SchemaVersion
	}
	for i := range next.Rules {
		next.Rules[i].Normalize()
	}
	if err := (&next).ValidateRules(); err != nil {
		return Set{}, err
	}
	if next.CatalogVersion == "" {
		next.CatalogVersion = s.CatalogVersion
	}
	next.Revision = NewRevision()

	unlock, err := s.lock()
	if err != nil {
		return Set{}, err
	}
	defer unlock()
	// Prefer the rule newly enabled by this save; legacy ambiguous sets keep
	// their first enabled rule. Zero enabled rules is a valid stopped state.
	preferred := ""
	if previous, loadErr := s.Load(); loadErr == nil {
		wasEnabled := map[string]bool{}
		for _, rule := range previous.Rules {
			wasEnabled[rule.ID] = rule.Enabled
		}
		for _, rule := range next.Rules {
			if rule.Enabled && !wasEnabled[rule.ID] {
				preferred = rule.ID
				break
			}
		}
	}
	next.KeepOneEnabled(preferred)

	if err := os.MkdirAll(filepath.Dir(s.Path), 0o755); err != nil {
		return Set{}, err
	}
	// 备份轮转：旧 .bak 挪到 .bak.prev，再把当前文件写成新的 .bak。
	// 这样连存两次之后仍能回到上上版，而不是只剩一份被反复覆盖的备份。
	if bak, err := os.ReadFile(s.Path + BackupSuffix); err == nil && len(bak) > 0 {
		_ = os.WriteFile(s.Path+BackupSuffix+".prev", bak, 0o644)
	}
	if current, err := os.ReadFile(s.Path); err == nil && len(current) > 0 {
		if err := os.WriteFile(s.Path+BackupSuffix, current, 0o644); err != nil {
			return Set{}, fmt.Errorf("备份当前规则失败，已放弃写入：%w", err)
		}
	}
	data, err := json.MarshalIndent(next, "", "  ")
	if err != nil {
		return Set{}, err
	}
	data = append(data, '\n')
	if err := writeAtomic(s.Path, data); err != nil {
		return Set{}, err
	}
	return next, nil
}

// Reset 把规则清空（同样走 Save，所以会留下 .bak 供后悔）。
func (s Store) Reset() (Set, error) {
	return s.Save(NewSet(s.CatalogVersion))
}

// Export 生成「批量导出」文件内容（与 110 的格式互通）。
func (s Store) Export(set Set) ([]byte, error) {
	file := ExportFile{
		Format:         ExportFormat,
		SchemaVersion:  SchemaVersion,
		CatalogVersion: set.CatalogVersion,
		Rules:          set.Rules,
	}
	return json.MarshalIndent(file, "", "  ")
}

// ImportReport 描述一次批量导入的结果。
type ImportReport struct {
	Imported int      `json:"imported"`
	Skipped  int      `json:"skipped"`
	Warnings []string `json:"warnings,omitempty"`
	// SourceCatalogVersions 记录导入文件自称的副本目录指纹（用于提示差异）。
	SourceCatalogVersions []string `json:"sourceCatalogVersions,omitempty"`
}

// ImportOptions 控制批量导入的宽松程度。
type ImportOptions struct {
	// AllowCatalogMismatch 为真时接受「按另一份副本目录写的」规则文件。
	//
	// 为什么需要它：110 的 catalogVersion 是它自己那份目录 JSON 的 SHA-256，
	// 115 的目录指纹由本工具的规范化投影算出，两者不可能相等。
	// 跨 110/115 搬运规则只能显式放宽这一条，并且必须把
	// 「哪些点名副本在当前目录里不存在」明确告诉使用者，而不是默默接受。
	AllowCatalogMismatch bool
}

// 导入文件的两种来源形态。110 的「批量导出」文件带 format 标记，
// 而 110 服务端自己的规则文件（uslocalserver.db.dungeon-rules.json）没有这个字段 ——
// 后者才是玩家手上最常见的那份，所以两种都要收。
const (
	ShapeExport        = "export"         // dnf110us-dungeon-rules 导出文件
	ShapeServerSidecar = "server-sidecar" // 110 服务端 sidecar（无 format 字段）
)

// InspectExport 只解析导出文件的信封，用于在真正导入前判断目录版本与来源形态。
func InspectExport(data []byte) (ExportFile, string, error) {
	var file ExportFile
	if err := json.Unmarshal(data, &file); err != nil {
		return file, "", fmt.Errorf("不是合法 JSON：%w", err)
	}
	switch {
	case file.Format == ExportFormat:
	case file.Format == "":
		// 110 服务端的 sidecar：靠「有 rules 且每条规则都像规则」来认，避免把随便一段 JSON 收进来。
		if file.SchemaVersion != SchemaVersion || len(file.Rules) == 0 {
			return file, "", fmt.Errorf("缺少 format 标记，且不像 110 服务端的规则文件（schemaVersion=%d，规则 %d 条）", file.SchemaVersion, len(file.Rules))
		}
		return file, ShapeServerSidecar, nil
	default:
		return file, "", fmt.Errorf("文件的 format 是 %q，不是 %q", file.Format, ExportFormat)
	}
	if file.SchemaVersion != SchemaVersion {
		return file, "", fmt.Errorf("文件的版本是 %d，当前只接受 %d", file.SchemaVersion, SchemaVersion)
	}
	if len(file.Rules) == 0 {
		return file, "", fmt.Errorf("文件里没有任何规则")
	}
	return file, ShapeExport, nil
}

// ImportAppend 把若干份导出文件追加到现有规则末尾（绝不覆盖已有规则）。
//   - 只接受 format = dnf110us-dungeon-rules、schemaVersion = 1 的文件；
//   - catalogVersion 与当前目录不一致时：默认整份拒绝（避免把别处副本清单的规则
//     混进来而无从解释命中结果）；opts.AllowCatalogMismatch 为真时接受，
//     但会写进 report.Warnings 让人看见；
//   - 每条规则的 id 重新生成（导入不覆盖、不复用原 id）；
//   - 结果条数不得超过 MaxRules。
func (s Store) ImportAppend(current Set, files [][]byte, caps Capabilities, opts ImportOptions) (Set, ImportReport, error) {
	var report ImportReport
	if len(files) > MaxImportFiles {
		return Set{}, report, fmt.Errorf("一次最多导入 %d 个文件（当前 %d 个）", MaxImportFiles, len(files))
	}
	total := 0
	for _, f := range files {
		total += len(f)
	}
	if total > MaxImportBytes {
		return Set{}, report, fmt.Errorf("导入内容合计 %d 字节，超过上限 %d 字节", total, MaxImportBytes)
	}
	next := current
	for i, data := range files {
		file, shape, err := InspectExport(data)
		if err != nil {
			return Set{}, report, fmt.Errorf("第 %d 个文件：%w", i+1, err)
		}
		if shape == ShapeServerSidecar {
			report.Warnings = append(report.Warnings, fmt.Sprintf("第 %d 个文件没有 format 标记，按 110 服务端的规则文件（sidecar）处理。", i+1))
		}
		if !strings.EqualFold(strings.TrimSpace(file.CatalogVersion), strings.TrimSpace(s.CatalogVersion)) {
			if !opts.AllowCatalogMismatch {
				return Set{}, report, fmt.Errorf("第 %d 个文件的副本目录版本与当前服务端不同（文件 %s / 当前 %s）：这份规则是按另一份副本清单写的",
					i+1, short(file.CatalogVersion), short(s.CatalogVersion))
			}
			report.Warnings = append(report.Warnings, fmt.Sprintf("第 %d 个文件是按另一份副本目录写的（文件 %s / 当前 %s），已按当前目录重新锚定：点名副本会按当前目录重新判断，等级区间类规则不受影响。",
				i+1, short(file.CatalogVersion), short(s.CatalogVersion)))
			report.SourceCatalogVersions = append(report.SourceCatalogVersions, file.CatalogVersion)
		}
		for j := range file.Rules {
			rule := file.Rules[j]
			rule.ID = NewRevision()
			rule.Normalize()
			// 只做**结构**校验：能力位（客户端补丁支持哪些字段）是环境属性，不是文件属性。
			// 同一份 110 规则在补丁装上之前就该能先导进来（只是暂不生效），
			// 否则「从 110 搬规则」这个主用途会被环境挡死；不支持的项写进报告提醒。
			if err := rule.Validate(); err != nil {
				return Set{}, report, fmt.Errorf("第 %d 个文件第 %d 条规则（%s）：%w", i+1, j+1, rule.Name, err)
			}
			if used := rule.unsupported(caps); len(used) > 0 && len(report.Warnings) < 24 {
				report.Warnings = append(report.Warnings, fmt.Sprintf("规则「%s」用到了当前客户端补丁不支持的能力：%s（已导入，暂不生效）", rule.Name, strings.Join(used, "、")))
			}
			if len(next.Rules) >= MaxRules {
				return Set{}, report, fmt.Errorf("导入后规则条数会超过上限 %d，已整份取消（先删除一些规则再导入）", MaxRules)
			}
			next.Rules = append(next.Rules, rule)
			report.Imported++
		}
	}
	// Keep the existing active rule, or the first enabled import if none exists.
	next.KeepOneEnabled("")
	if report.Imported == 0 {
		return Set{}, report, errors.New("这些文件里没有可导入的规则")
	}
	return next, report, nil
}

// lock 用 .lock 文件做互斥，避免两个 GM 窗口同时写坏规则文件。
// 陈旧锁（超过 lockStaleAfter）自动接管：上一次写入可能被强杀。
func (s Store) lock() (func(), error) {
	lockPath := s.Path + LockSuffix
	if info, err := os.Stat(lockPath); err == nil {
		if time.Since(info.ModTime()) < lockStaleAfter {
			return nil, fmt.Errorf("另一个 GM 窗口正在写入规则（%s），请稍后重试", filepath.Base(lockPath))
		}
		_ = os.Remove(lockPath)
	}
	f, err := os.OpenFile(lockPath, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o644)
	if err != nil {
		return nil, fmt.Errorf("无法创建规则锁：%w", err)
	}
	_, _ = f.WriteString(time.Now().Format(time.RFC3339))
	_ = f.Close()
	return func() { _ = os.Remove(lockPath) }, nil
}

// writeAtomic 先写同目录临时文件再改名，保证读者永远看到完整内容。
func writeAtomic(path string, data []byte) error {
	dir := filepath.Dir(path)
	tmp, err := os.CreateTemp(dir, ".dungeon-rules-*")
	if err != nil {
		return err
	}
	name := tmp.Name()
	if _, err = tmp.Write(data); err != nil {
		tmp.Close()
		os.Remove(name)
		return err
	}
	if err = tmp.Sync(); err != nil {
		tmp.Close()
		os.Remove(name)
		return err
	}
	if err = tmp.Close(); err != nil {
		os.Remove(name)
		return err
	}
	if err = os.Rename(name, path); err != nil {
		os.Remove(name)
		return err
	}
	return nil
}

// short 把长指纹截断成便于阅读的形式。
func short(s string) string {
	s = strings.TrimSpace(s)
	if len(s) <= 12 {
		return s
	}
	return s[:12] + "…"
}
