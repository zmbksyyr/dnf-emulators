package main

import (
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strings"

	"dfolauncher/internal/modkit"
)

// cmdNPKDiff 是 `modkit npkdiff` 的实现：算出两个 NPK 的**条目级**差异。
//
// # 它解决什么
//
// 资源层整份替换（npk.replace）要求 mod 包里带整份 NPK。第四次更新整合版里
// `sprite_interface.NPK` 531 MB —— 整份替换不现实（mod 包 + modkit 给原件留的
// 整份备份，磁盘代价是原件的好几倍）。条目级覆盖（npk.entries）只要"变了的那几个
// img 条目的原始压缩载荷"，但清单得先说清"哪些条目变了"。这个子命令就是算那份清单的工具。
//
// # 为什么是子命令而不是新工具目录
//
// 它属于 modkit 的能力（与 npk.entries 的写回口径同源，见 internal/modkit/npkdiff.go），
// 放进现有 CLI 比新增一个顶层 `cmd/<工具>` 目录更合适，也不触碰仓库的顶层目录约定。
func cmdNPKDiff(args []string) error {
	fs := newNPKDiffFlags()
	if err := fs.Parse(args); err != nil {
		return err
	}
	if *npkDiffOld == "" || *npkDiffNew == "" {
		return fmt.Errorf("npkdiff 需要 --old 与 --new（两个 NPK 文件）")
	}
	for _, p := range []string{*npkDiffOld, *npkDiffNew} {
		if _, err := os.Stat(p); err != nil {
			return fmt.Errorf("读不到 %s：%w", p, err)
		}
	}

	res, err := modkit.DiffNPKArchives(*npkDiffOld, *npkDiffNew)
	if err != nil {
		return err
	}
	added, removed, changed := res.Counts()

	if *npkDiffJSON {
		enc := json.NewEncoder(os.Stdout)
		enc.SetIndent("", "  ")
		return enc.Encode(res)
	}

	fmt.Printf("旧：%s（%d 条目）\n", res.OldPath, res.OldEntries)
	fmt.Printf("新：%s（%d 条目）\n", res.NewPath, res.NewEntries)
	fmt.Printf("逐字节相同：%d；新增：%d；删除：%d；变化：%d\n", res.Identical, added, removed, changed)
	fmt.Printf("条目级覆盖需要放进包里的数据量：%d 字节（%.2f MB）\n",
		res.ChangedBytes(), float64(res.ChangedBytes())/(1024*1024))
	if oldInfo, err := os.Stat(res.OldPath); err == nil {
		fmt.Printf("整份替换的代价：%d 字节（%.2f MB）\n",
			oldInfo.Size(), float64(oldInfo.Size())/(1024*1024))
		fmt.Printf("倍数：%.1f×\n",
			float64(oldInfo.Size())/float64(max64(res.ChangedBytes(), 1)))
	}
	for _, d := range res.Diffs {
		switch d.Status {
		case modkit.NPKDiffAdded:
			fmt.Printf("  + %-70s %d 字节\n", d.Name, d.NewSize)
		case modkit.NPKDiffRemoved:
			fmt.Printf("  - %-70s %d 字节\n", d.Name, d.OldSize)
		default:
			fmt.Printf("  ~ %-70s %d → %d 字节\n", d.Name, d.OldSize, d.NewSize)
		}
	}

	if *npkDiffOut == "" {
		return nil
	}
	return writeNPKDiffPackage(res, *npkDiffOut, *npkDiffArchive)
}

func max64(a, b int64) int64 {
	if a > b {
		return a
	}
	return b
}

// npkDiffOp 是 `--out` 时生成的、可直接粘进 mod.json 资源层的 npk.entries 动作。
type npkDiffOp struct {
	Kind    string            `json:"kind"`
	Entries []modkit.ResEntry `json:"entries"`
}

// writeNPKDiffPackage 把变化条目的原始压缩载荷落成文件，并生成可直接粘进 mod.json 的
// `npk.entries` 动作。
//
// **只落 added / changed**：资源层没有"删除条目"这个 op（见 modkit 的已知边界），
// 所以 removed 的条目如实列出来、不假装能删。
func writeNPKDiffPackage(res *modkit.NPKDiffResult, outDir, archive string) error {
	if err := os.MkdirAll(outDir, 0o755); err != nil {
		return err
	}
	op := npkDiffOp{Kind: modkit.ResKindEntries, Entries: []modkit.ResEntry{}}
	var removed []string
	for _, d := range res.Diffs {
		if d.Status == modkit.NPKDiffRemoved {
			removed = append(removed, d.Name)
			continue
		}
		payload, err := modkit.ReadNPKEntryPayload(res.NewPath, d.Name)
		if err != nil {
			return err
		}
		name := safeEntryFileName(d.Name)
		if err := os.WriteFile(filepath.Join(outDir, name), payload, 0o644); err != nil {
			return err
		}
		sum := sha256.Sum256(payload)
		op.Entries = append(op.Entries, modkit.ResEntry{
			Archive: archive,
			Entry:   d.Name,
			Source:  "resource/" + name,
			Size:    int64(len(payload)),
			SHA256:  hex.EncodeToString(sum[:]),
		})
	}
	blob, err := json.MarshalIndent(op, "", "  ")
	if err != nil {
		return err
	}
	if err := os.WriteFile(filepath.Join(outDir, "entries.json"), append(blob, '\n'), 0o644); err != nil {
		return err
	}
	fmt.Printf("\n已写出 %d 个条目载荷 + entries.json → %s\n", len(op.Entries), outDir)
	if archive == "" {
		fmt.Println("提示：未传 --archive，entries.json 里的 archive 字段是空的，粘进 mod.json 前要填客户端根相对路径。")
	}
	if len(removed) > 0 {
		fmt.Printf("注意：%d 个条目只在新归档里消失，资源层不支持删除条目，已跳过：\n", len(removed))
		for _, n := range removed {
			fmt.Printf("  - %s\n", n)
		}
	}
	return nil
}

// safeEntryFileName 把 NPK 内条目名（形如 sprite/avatar/xxx.img）压成安全的文件名。
func safeEntryFileName(entry string) string {
	r := strings.NewReplacer("/", "__", "\\", "__", ":", "_")
	return r.Replace(entry)
}
