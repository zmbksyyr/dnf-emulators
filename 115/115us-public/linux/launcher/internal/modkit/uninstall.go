package modkit

import (
	"fmt"
	"os"
	"path/filepath"
	"strings"
)

// Uninstall 按注册表逐条还原一个 mod 的全部挂载，顺序与安装相反。
// 还原前逐字节核对：现场必须是"我们装的状态"或"本来就是原状"，否则拒绝；
// 唯一例外是 Installed 留空的条目（脚本/补丁中途失败）——按可信备份强制还原。
func Uninstall(client, modID string, opts *Options) (*Result, error) {
	operation.Lock()
	defer operation.Unlock()
	res := &Result{ModID: modID}
	if opts == nil {
		opts = &Options{}
	}
	if !opts.DryRun && len(findClientProcesses()) > 0 {
		return res, fmt.Errorf("请先退出游戏，再安装/卸载 MOD")
	}
	reg, err := LoadRegistry(client)
	if err != nil {
		return res, err
	}
	rec := reg.find(modID)
	if rec == nil {
		return res, fmt.Errorf("mod %s 尚未通过 modkit 安装", modID)
	}
	if blocker := findDependent(reg, modID); blocker != "" {
		return res, fmt.Errorf("mod %s 被 %s 依赖，请先卸载 %s", modID, blocker, blocker)
	}
	if opts.DryRun {
		for i := len(rec.Entries) - 1; i >= 0; i-- {
			if e := rec.Entries[i]; e.Target != "" {
				res.line("将还原：%s（%s）", e.Target, e.Kind)
			}
		}
		return res, nil
	}
	for i := len(rec.Entries) - 1; i >= 0; i-- {
		e := rec.Entries[i]
		if e.Target == "" {
			continue // 纯记录条目
		}
		backup := ""
		if e.Backup != "" {
			backup = filepath.Join(StateRoot(client), filepath.FromSlash(e.Backup))
		}
		var err error
		switch {
		case e.OriginalSHA256 == "":
			// 由本 mod 新增的文件：哈希一致才删除。
			if e.InstalledSHA256 == "" {
				res.line("跳过（安装中断且无法核对现场，需手工处理）：%s", e.Target)
				continue
			}
			err = removeVerified(client, e.Target, e.InstalledSHA256)
		case e.InstalledSHA256 == "":
			// 脚本/补丁未完成：日志先行的备份是唯一可信状态，强制还原。
			err = forceRestore(client, e.Target, backup, e.OriginalSHA256)
		default:
			err = restoreVerified(client, e.Target, backup, e.OriginalSHA256, e.InstalledSHA256)
		}
		if err != nil {
			return res, fmt.Errorf("还原 %s：%w", e.Target, err)
		}
		res.Applied++
		res.line("已还原：%s（%s）", e.Target, e.Kind)
		appendAudit(client, modID, "uninstall."+e.Kind, e.Target, "")
	}
	// 从注册表移除并清理备份/工作目录（还原完成后它们不再需要）。
	kept := reg.Mods[:0]
	for _, other := range reg.Mods {
		if !strings.EqualFold(other.ID, modID) {
			kept = append(kept, other)
		}
	}
	reg.Mods = kept
	if err := saveRegistry(client, reg); err != nil {
		return res, err
	}
	_ = os.RemoveAll(backupRoot(client, modID))
	_ = os.RemoveAll(workRoot(client, modID))
	appendAudit(client, modID, "uninstall.done", "", fmt.Sprintf("restored=%d", res.Applied))
	return res, nil
}

// findDependent 扫描已安装 mod 的清单依赖，返回第一个依赖 blocker 的 id。
// 依赖从注册表记录的清单来源重新读取；清单文件已消失时不阻塞卸载。
func findDependent(reg *Registry, modID string) string {
	for _, other := range reg.Mods {
		if strings.EqualFold(other.ID, modID) {
			continue
		}
		for _, dep := range depsOf(other) {
			if strings.EqualFold(dep, modID) {
				return other.ID
			}
		}
	}
	return ""
}

// depsOf 取安装时快照的依赖列表（注册表自包含，卸载不依赖清单文件存活）。
func depsOf(rec ModRecord) []string { return rec.RequiresSnapshot }

func forceRestore(client, target, backup, originalSHA string) error {
	if backup == "" {
		return fmt.Errorf("安装中断且无备份，无法自动还原：%s", target)
	}
	bh, _, err := FileSHA256(backup)
	if err != nil {
		return err
	}
	if bh == "" || !strings.EqualFold(bh, originalSHA) {
		return fmt.Errorf("备份损坏，拒绝还原：%s", backup)
	}
	return copyFileVerified(backup, filepath.Join(client, filepath.FromSlash(target)), 0, originalSHA)
}
