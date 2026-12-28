package modkit

import (
	"fmt"
	"path/filepath"
	"strings"
)

// Status 逐条核对注册表与现场，输出每个 mod 的健康状态。
// 现场被第三方改动、文件缺失都会如实标出——这是"装了但没生效"的排查入口。
func Status(client string) ([]string, error) {
	reg, err := LoadRegistry(client)
	if err != nil {
		return nil, err
	}
	if len(reg.Mods) == 0 {
		return []string{"modkit：没有已安装的 mod"}, nil
	}
	var lines []string
	for _, rec := range reg.Mods {
		ok, warn := 0, 0
		var detail []string
		for _, e := range rec.Entries {
			if e.Target == "" {
				continue
			}
			live, _, err := FileSHA256(filepath.Join(client, filepath.FromSlash(e.Target)))
			state := "一致"
			switch {
			case err != nil:
				state = "读取失败"
				warn++
			case e.OriginalSHA256 == "" && live == "":
				state = "缺失"
				warn++
			case e.InstalledSHA256 != "" && strings.EqualFold(live, e.InstalledSHA256):
				ok++
			case e.OriginalSHA256 != "" && strings.EqualFold(live, e.OriginalSHA256):
				state = "原状"
				warn++
			default:
				state = "被改动"
				warn++
			}
			detail = append(detail, fmt.Sprintf("  [%s] %s %s", state, e.Kind, e.Target))
		}
		head := fmt.Sprintf("MOD %s（%s v%s，%s 安装）：%d 项一致 / %d 项异常",
			rec.ID, rec.Name, rec.Version, rec.InstalledAt, ok, warn)
		lines = append(lines, head)
		lines = append(lines, detail...)
	}
	return lines, nil
}
