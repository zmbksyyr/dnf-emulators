package inventory

import (
	"dfolauncher/gm/internal/servercompat/catalog"
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"path"
	"strings"
)

// FullEquipmentCatalogFromArchive 沿用全量目录接口，装备和装扮按需解析。
// 归档由运行时共享，有界解压缓存与现有 2048 条装备缓存共同控制常驻内存。
func FullEquipmentCatalogFromArchive(a *pvf.Archive) (*FullEquipmentCatalog, error) {
	s, err := catalog.ResolveScript(a, "list/equipment.lst")
	if err != nil {
		return nil, err
	}
	rows, err := catalog.ParseIndex(s.Cells)
	if err != nil {
		return nil, err
	}
	c := &FullEquipmentCatalog{
		Source: a.Snapshot(), IndexSHA256: s.SHA256, archive: a,
		Records: make(map[uint32]equipmentLocation, len(rows)),
		paths:   make(map[uint32]string, len(rows)), cache: map[uint32]EquipmentDefinition{},
	}
	for _, row := range rows {
		name := strings.ToLower(row.Path)
		if !strings.HasPrefix(name, "equipment/") {
			name = path.Join("equipment", name)
		}
		c.paths[row.ID] = name
		c.Records[row.ID] = equipmentLocation{}
	}
	return c, nil
}
