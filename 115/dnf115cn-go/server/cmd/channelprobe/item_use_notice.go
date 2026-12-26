package main

import (
	"context"
	"database/sql"
	"dnflocal/internal/characters"
	"errors"
	"fmt"
	"strings"
	"time"
)

func itemUseRefusal(err error, names *sql.DB) string {
	var missing *characters.MissingMaterialError
	if errors.As(err, &missing) {
		name := fmt.Sprintf("物品#%d", missing.Template)
		if names != nil {
			ctx, cancel := context.WithTimeout(context.Background(), time.Second)
			defer cancel()
			var text string
			if e := names.QueryRowContext(ctx, "SELECT name FROM items WHERE id=?", missing.Template).Scan(&text); e == nil && text != "" {
				name = text
			}
		}
		if len([]rune(name)) > 40 {
			name = string([]rune(name)[:40])
		}
		return fmt.Sprintf("无法开启：缺少【%s】。需要%d个，现有%d个，还差%d个。未消耗礼盒。", name, missing.Need, missing.Have, missing.Need-missing.Have)
	}
	switch {
	case strings.Contains(err.Error(), "insufficient gold"):
		return "金币不足，操作未完成，未消耗材料。"
	case strings.Contains(err.Error(), "shop exchange not supported"):
		return "该商品的特殊兑换条件尚未适配，未消耗材料或金币。"
	case strings.Contains(err.Error(), "bag full"):
		return "无法开启：对应背包栏空间不足，请整理背包后重试。未消耗礼盒。"
	case strings.Contains(err.Error(), "empty booster stack"):
		return "无法开启：礼盒数量不足，请检查选择的开启数量。未消耗道具。"
	case strings.Contains(err.Error(), "expired"):
		return "无法开启：道具已过期或有效期数据无法确认。未消耗道具。"
	case strings.Contains(err.Error(), "minimum level"):
		return "无法开启：角色等级未达到该道具的使用要求。未消耗道具。"
	case strings.Contains(err.Error(), "batch count"):
		return "无法开启：请选择1至100个进行批量开启。未消耗道具。"
	case strings.Contains(err.Error(), "absent from the catalog"), strings.Contains(err.Error(), "plain weighted-box"), strings.Contains(err.Error(), "no sourced booster"):
		return "暂时无法开启：此类道具的使用流程尚未适配，并非材料不足。未消耗道具。"
	default:
		return "此次开启未完成，请稍后重试；如持续失败，请保留道具并反馈。"
	}
}
