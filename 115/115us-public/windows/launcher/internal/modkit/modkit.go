// Package modkit 实现多 mod 的统一挂载入口（离线改盘路线）：
// 清单解析 → 冲突检测 → 备份/日志先行 → 原子应用 → 可复核还原。
//
// 与 internal/modtool（单 mod 汉化）互不依赖、互不共享状态：
// modtool 继续管 .launcher-mods/localization，modkit 管自己的
// .launcher-mods/modkit 命名空间。两者都要求"游戏退出后才允许写客户端"。
//
// 安全规则（引擎硬门，见 docs/modkit.md）：
//   - DFO.exe 在运行时拒绝一切写操作（dry-run 除外）；
//   - 同一目标路径被两个 mod 声明 → 冲突报告并拒绝，绝不静默覆盖；
//   - 所有替换都是"先备份 + 先写注册表，再动目标文件"；
//   - 还原/删除前逐字节核对哈希，现场被第三方改动时保留现场并拒绝。
package modkit

import (
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"time"
)

// Schema 是清单与注册表共用的结构版本；大于它的清单直接拒绝。
const Schema = 1

// 权限位定义已随四层架构收拢到 layer.go（新增 server.hook / pvf.merge /
// resource.npk / resource.index），这里只留一个指针注释，避免两处漂移。

var operation sync.Mutex

// StateRoot 是 modkit 在客户端目录下的全部落盘位置。
func StateRoot(client string) string {
	return filepath.Join(client, ".launcher-mods", "modkit")
}

func registryPath(client string) string { return filepath.Join(StateRoot(client), "registry.json") }

func auditPath(client string) string { return filepath.Join(StateRoot(client), "audit.jsonl") }

// backupRoot 存放"被替换前的原文件"，按 mod id 再按目标相对路径保序存放。
func backupRoot(client, modID string) string {
	return filepath.Join(StateRoot(client), "backups", modID)
}

// workRoot 存放脚本步骤的产物（如 PVF 合并输出），按 mod id 与步骤名分目录。
func workRoot(client, modID string) string {
	return filepath.Join(StateRoot(client), "work", modID)
}

// Entry 是注册表里一条已应用挂载的还原依据；先落盘、后动文件。
// OriginalSHA256 为空表示目标原本不存在（卸载时删除而不是还原）。
type Entry struct {
	Kind            string `json:"kind"`                      // 原始挂载 kind，展示用
	Target          string `json:"target"`                    // 客户端相对路径（正斜杠）
	Work            string `json:"work,omitempty"`            // script 步骤的工作目录名
	Backup          string `json:"backup,omitempty"`          // 备份文件的客户端相对路径（backups/<id>/...）
	OriginalSHA256  string `json:"originalSHA256,omitempty"`  // "" = 原本不存在
	InstalledSHA256 string `json:"installedSHA256,omitempty"` // 应用后现场的哈希
	Note            string `json:"note,omitempty"`
}

// ModRecord 是一个已安装 mod 的完整还原凭据。
//
// Schema 字段（v2 新增，可空）说明这条记录来自哪种清单：0/1 = 旧的扁平 mounts，
// 2 = 四层清单。旧记录不带该字段时按 1 处理，所以老注册表读进来仍然有效。
type ModRecord struct {
	ID             string `json:"id"`
	Name           string `json:"name"`
	Version        string `json:"version"`
	ManifestSHA256 string `json:"manifestSHA256"` // 清单本身的哈希，防止装完后清单被改
	SourceRoot     string `json:"sourceRoot"`
	InstalledAt    string `json:"installedAt"`
	// RequiresSnapshot 是安装时清单 requires 的快照：卸载依赖检查不依赖清单文件存活。
	RequiresSnapshot []string `json:"requiresSnapshot,omitempty"`
	Entries          []Entry  `json:"entries"`

	// —— 四层（schema 2）新增，全部可空，旧记录读进来是零值 ——
	// Schema 是安装时用的清单 schema（2 = 四层）。
	Schema int `json:"schema,omitempty"`
	// Layers 是安装时声明的层（server/pvf/client/resource 的子集）。
	Layers []string `json:"layers,omitempty"`
	// PackageSHA256 是 mod 包（zip）的哈希：重装/升级时判断"还是不是当初那一包"。
	PackageSHA256 string `json:"packageSHA256,omitempty"`
}

type Registry struct {
	Schema int         `json:"schema"`
	Mods   []ModRecord `json:"mods"`
}

// LoadRegistry 读取安装注册表；不存在时返回空表（首次安装）。
func LoadRegistry(client string) (*Registry, error) {
	b, err := os.ReadFile(registryPath(client))
	if os.IsNotExist(err) {
		return &Registry{Schema: Schema}, nil
	}
	if err != nil {
		return nil, err
	}
	var reg Registry
	if err := json.Unmarshal(b, &reg); err != nil {
		return nil, fmt.Errorf("modkit 注册表损坏：%w", err)
	}
	if reg.Schema != Schema {
		return nil, fmt.Errorf("modkit 注册表版本不支持：%d", reg.Schema)
	}
	return &reg, nil
}

// saveRegistry 原子落盘注册表；每次条目变更后立即调用，保证"日志先于现场"。
func saveRegistry(client string, reg *Registry) error {
	b, err := json.MarshalIndent(reg, "", "  ")
	if err != nil {
		return err
	}
	return writeFileAtomic(registryPath(client), func(w io.Writer) error {
		_, err := w.Write(append(b, '\n'))
		return err
	})
}

func (r *Registry) find(id string) *ModRecord {
	for i := range r.Mods {
		if strings.EqualFold(r.Mods[i].ID, id) {
			return &r.Mods[i]
		}
	}
	return nil
}

// ownerOf 返回声明了该目标路径（区分大小写地归一后）的 mod id。
func (r *Registry) ownerOf(target string) string {
	key := normalizeKey(target)
	for _, mod := range r.Mods {
		for _, e := range mod.Entries {
			if normalizeKey(e.Target) == key {
				return mod.ID
			}
		}
	}
	return ""
}

// requiresInstalled 检查依赖的 mod 是否已安装（供安装与卸载双向把关）。
func (r *Registry) requiresInstalled(id string) bool { return r.find(id) != nil }

func appendAudit(client, modID, action, target, note string) {
	row := struct {
		Time   string `json:"time"`
		Mod    string `json:"mod"`
		Action string `json:"action"`
		Target string `json:"target,omitempty"`
		Note   string `json:"note,omitempty"`
	}{time.Now().Format(time.RFC3339), modID, action, target, note}
	b, err := json.Marshal(row)
	if err != nil {
		return
	}
	f, err := os.OpenFile(auditPath(client), os.O_CREATE|os.O_APPEND|os.O_WRONLY, 0600)
	if err != nil {
		return
	}
	defer f.Close()
	_, _ = f.Write(append(b, '\n'))
}

// FileSHA256 计算文件哈希；文件不存在返回 ("", 0, nil)，由调用方决定语义。
func FileSHA256(path string) (string, int64, error) {
	f, err := os.Open(path)
	if os.IsNotExist(err) {
		return "", 0, nil
	}
	if err != nil {
		return "", 0, err
	}
	defer f.Close()
	h := sha256.New()
	n, err := io.Copy(h, f)
	if err != nil {
		return "", 0, err
	}
	return hex.EncodeToString(h.Sum(nil)), n, nil
}

// writeFileAtomic 用同目录临时文件 + MoveFileEx 原子替换目标；
// 校验或落盘失败时保留原文件（沿用 modtool/fonts.go 的既有做法）。
func writeFileAtomic(target string, write func(io.Writer) error) error {
	if err := os.MkdirAll(filepath.Dir(target), 0755); err != nil {
		return err
	}
	out, err := os.CreateTemp(filepath.Dir(target), ".modkit-*")
	if err != nil {
		return err
	}
	defer os.Remove(out.Name())
	if err = write(out); err == nil {
		err = out.Sync()
	}
	closeErr := out.Close()
	if err == nil {
		err = closeErr
	}
	if err != nil {
		return err
	}
	return renameReplace(out.Name(), target)
}

// normalizeKey 把相对路径归一成比较键：正斜杠、全小写（NTFS 不区分大小写）。
func normalizeKey(p string) string { return strings.ToLower(filepath.ToSlash(p)) }
