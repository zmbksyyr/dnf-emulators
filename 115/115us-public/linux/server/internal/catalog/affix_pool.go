package catalog

import (
	"bytes"
	"encoding/json"
	"fmt"
	"os"
	"strings"
)

// AffixPositions 是 4 槽词缀池的部位枚举，对应 etc/newrandomoption 的 modifycollection 分区。
// 旧 customability 前缀/后缀/特殊池（16/252/125）已作废，configs/affix_pool.json 只保留文件、
// 不再被加载；下一批删除。
var AffixPositions = []string{
	"weapon", "jacket", "pants", "shoulder", "belt", "shoes",
	"wrist", "amulet", "ring", "support", "magicstone", "earring",
}

const (
	// affixPoolWeightTotal 是每个部位内全部 key 权重之和的硬口径。
	affixPoolWeightTotal = 10000
	// affixFamilyMaxKeys 是非 element 族允许的最大代表 key 数（C2 族内三档压缩）。
	affixFamilyMaxKeys = 3
	// affixElementFamilyMaxKeys 是 D-41 对元素族单独放开的 key 上限：
	// 40015 火 / 40016 水(冰) / 40017 光 / 40018 暗 / 40026 全属，最多 5 个。
	affixElementFamilyMaxKeys = 5
	// affixWeaponElementFamilyMaxKeys 是 weapon 的 element 单独上限：
	// 在 D-41 的 5 个元素 key 之外，武器还保留 581 复合键，所以允许 6 个。
	affixWeaponElementFamilyMaxKeys = 6
)

// affixFamilyKeyLimit 返回族允许的最大 key 数。元素族按 D-41 单列，其余维持 C2 的 3；
// weapon 的 element 因 581 复合键再单列到 6。
func affixFamilyKeyLimit(position, family string) (limit int, message string) {
	if family == "element" {
		if position == "weapon" {
			return affixWeaponElementFamilyMaxKeys, "weapon 的 element 族最多 %d 个 key（581 复合键与元素 key 并存）"
		}
		return affixElementFamilyMaxKeys, "element 族最多 %d 个 key（D-41 元素族单列）"
	}
	return affixFamilyMaxKeys, "每族最多 %d 个 key"
}

// AffixKeyWeight 是池内一个真实 key 及其整数权重。
type AffixKeyWeight struct {
	Key    uint16
	Weight int64
}

// AffixFamilyPool 是一个族及其代表 key。Weight 为族内 key 权重之和。
type AffixFamilyPool struct {
	Family string
	Keys   []AffixKeyWeight
	Weight int64
}

// AffixPositionPool 是一个部位的完整池。KeyWeight 只收 weight>0 的 key，roll 不得命中 0 权重 key。
type AffixPositionPool struct {
	Position  string
	Families  []AffixFamilyPool
	KeyWeight map[uint16]int64
	Total     int64
}

// Rollable 返回按配置顺序排列的可参与 roll 的 key（weight>0），供第 2 步抽样使用。
func (p *AffixPositionPool) Rollable() []AffixKeyWeight {
	out := make([]AffixKeyWeight, 0, len(p.KeyWeight))
	for _, family := range p.Families {
		for _, key := range family.Keys {
			if key.Weight > 0 {
				out = append(out, key)
			}
		}
	}
	return out
}

// AffixPool 是 configs/affix_pool_by_position.json 的运行时形态。
// NotReadyReason 非空表示结构合法但数据尚未落齐，启动方必须据此失败。
type AffixPool struct {
	Version        int
	Source         string
	Positions      map[string]*AffixPositionPool
	NotReadyReason string
}

// Ready 表示 12 个部位的池数据全部落齐并通过校验。
func (p *AffixPool) Ready() bool {
	return p != nil && p.NotReadyReason == "" && len(p.Positions) > 0
}

// Pool 按部位枚举名取池。
func (p *AffixPool) Pool(position string) (*AffixPositionPool, bool) {
	if p == nil {
		return nil, false
	}
	pool, ok := p.Positions[position]
	return pool, ok
}

type affixKeyDoc struct {
	Key    uint16 `json:"key"`
	Weight int64  `json:"weight"`
}

type affixFamilyDoc struct {
	Family string        `json:"family"`
	Keys   []affixKeyDoc `json:"keys"`
}

type affixPositionDoc struct {
	Families []affixFamilyDoc `json:"families"`
}

type affixPoolDoc struct {
	Version   int                         `json:"version"`
	Source    string                      `json:"source"`
	Note      string                      `json:"note"`
	Positions map[string]affixPositionDoc `json:"positions"`
}

// LoadAffixPool 读取并严格校验按部位划分的 4 槽词缀池。
//
// 两类情况必须分开：
//   - 配置结构/数据非法（JSON 坏了、族重复、权重合计不对、CDR 出现在非法部位等）
//     一律返回 error，启动方必须失败，防止带着坏配置上生产；
//   - 部署问题（文件缺失、文件为空、positions 尚未落数据）返回带 NotReadyReason
//     的池且 error 为 nil，由启动方降级继续，但必须打 ERROR 日志并在 GM 面板可见。
func LoadAffixPool(path string) (*AffixPool, error) {
	raw, err := os.ReadFile(path)
	if err != nil {
		if os.IsNotExist(err) {
			return &AffixPool{NotReadyReason: fmt.Sprintf("池文件缺失：%s", path)}, nil
		}
		return nil, fmt.Errorf("read affix pool config: %w", err)
	}
	raw = bytes.TrimPrefix(raw, []byte{0xEF, 0xBB, 0xBF})
	if len(bytes.TrimSpace(raw)) == 0 {
		return &AffixPool{NotReadyReason: fmt.Sprintf("池文件为空：%s", path)}, nil
	}
	var doc affixPoolDoc
	if err := json.Unmarshal(raw, &doc); err != nil {
		return nil, fmt.Errorf("decode affix pool config %s: %w", path, err)
	}
	pool, err := doc.build()
	if err != nil {
		return nil, fmt.Errorf("affix pool config %s: %w", path, err)
	}
	return pool, nil
}

// affixErr 统一按「部位/族/差值」格式报错，便于直接对照数值文档定位。
func affixErr(position, family, diff, format string, args ...any) error {
	return fmt.Errorf("部位=%s 族=%s 差值=%s: %s", position, family, diff, fmt.Sprintf(format, args...))
}

func (d *affixPoolDoc) build() (*AffixPool, error) {
	if d.Version != 1 {
		return nil, fmt.Errorf("version must be 1, got %d", d.Version)
	}
	pool := &AffixPool{
		Version:   d.Version,
		Source:    d.Source,
		Positions: make(map[string]*AffixPositionPool, len(AffixPositions)),
	}
	if len(d.Positions) == 0 {
		pool.NotReadyReason = "池未就绪：configs/affix_pool_by_position.json 尚无部位池数据，" +
			"需先定稿 数值平衡/02_装备词缀池.md §11 的 C2 代表 key 分配"
		return pool, nil
	}
	known := make(map[string]bool, len(AffixPositions))
	for _, position := range AffixPositions {
		known[position] = true
	}
	for position, doc := range d.Positions {
		if !known[position] {
			return nil, affixErr(position, "-", "-", "未知部位，必须在部位枚举内（%s）", strings.Join(AffixPositions, "/"))
		}
		built, err := buildAffixPosition(position, doc)
		if err != nil {
			return nil, err
		}
		pool.Positions[position] = built
	}
	// 数据一旦开始落，就必须 12 个部位齐全；缺哪个直接点名，避免半套池上线。
	for _, position := range AffixPositions {
		if _, ok := pool.Positions[position]; !ok {
			return nil, affixErr(position, "-", fmt.Sprintf("%d", -affixPoolWeightTotal), "部位缺失，12 个部位必须全部声明")
		}
	}
	return pool, nil
}

func buildAffixPosition(position string, doc affixPositionDoc) (*AffixPositionPool, error) {
	out := &AffixPositionPool{Position: position, KeyWeight: make(map[uint16]int64)}
	if len(doc.Families) == 0 {
		return nil, affixErr(position, "-", fmt.Sprintf("%d", -affixPoolWeightTotal), "部位没有任何族")
	}
	seenFamily := make(map[string]bool, len(doc.Families))
	seenKey := make(map[uint16]string)
	for _, family := range doc.Families {
		name := family.Family
		if name == "" {
			return nil, affixErr(position, "-", "-", "族名不能为空")
		}
		if seenFamily[name] {
			return nil, affixErr(position, name, "-", "族重复")
		}
		seenFamily[name] = true
		// C2 裁决：CDR 只允许出现在 weapon/pants，其它部位出现即配置错误。
		if name == "cdr" && position != "weapon" && position != "pants" {
			return nil, affixErr(position, name, "-", "cdr 族只允许出现在 weapon/pants")
		}
		if len(family.Keys) == 0 {
			return nil, affixErr(position, name, "-", "族内没有 key")
		}
		limit, limitMessage := affixFamilyKeyLimit(position, name)
		if len(family.Keys) > limit {
			return nil, affixErr(position, name, fmt.Sprintf("+%d", len(family.Keys)-limit),
				limitMessage+"，实际 %d", limit, len(family.Keys))
		}
		built := AffixFamilyPool{Family: name}
		for _, key := range family.Keys {
			if key.Key == 0 {
				return nil, affixErr(position, name, "-", "key 不能为 0")
			}
			if prev, dup := seenKey[key.Key]; dup {
				return nil, affixErr(position, name, "-", "key %d 已在族 %s 中出现", key.Key, prev)
			}
			if key.Weight < 0 {
				return nil, affixErr(position, name, fmt.Sprintf("%d", key.Weight),
					"key %d 权重必须非负", key.Key)
			}
			seenKey[key.Key] = name
			built.Keys = append(built.Keys, AffixKeyWeight{Key: key.Key, Weight: key.Weight})
			built.Weight += key.Weight
			if key.Weight > 0 {
				out.KeyWeight[key.Key] = key.Weight
			}
		}
		out.Families = append(out.Families, built)
		out.Total += built.Weight
	}
	if out.Total != affixPoolWeightTotal {
		parts := make([]string, 0, len(out.Families))
		for _, family := range out.Families {
			parts = append(parts, fmt.Sprintf("%s=%d", family.Family, family.Weight))
		}
		sums := strings.Join(parts, ",")
		return nil, affixErr(position, sums, fmt.Sprintf("%+d", out.Total-affixPoolWeightTotal),
			"族内合计 %s，部位合计 %d，要求 %d", sums, out.Total, affixPoolWeightTotal)
	}
	return out, nil
}
