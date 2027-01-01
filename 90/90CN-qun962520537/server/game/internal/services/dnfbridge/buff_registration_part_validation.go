package dnfbridge

import (
	"strings"

	"longheng.io/server/internal/modules/dnf/buffswap"
)

// Resolve the catalog once per request, before taking the owned transaction.
// A configured but unreadable archive must not admit a guessed equipment part.
func (s *Service) currentBuffPartValidator() buffswap.PartValidator {
	catalog, loaded, err := s.currentPVFItemCatalogIfLoaded()
	if !loaded || err != nil {
		s.initialEquipmentMu.Lock()
		configured := s.initialEquipmentArchive != nil || strings.TrimSpace(s.options.pvfPath) != ""
		s.initialEquipmentMu.Unlock()
		if !configured {
			// An isolated in-memory service has no archive or item catalog.
			return nil
		}
		catalog, err = s.currentPVFItemCatalog()
	}
	return func(slot, list byte, itemID int64) bool {
		if err != nil || catalog == nil || slot >= buffswap.SlotCount || itemID <= 0 || itemID > 1<<32-1 {
			return false
		}
		definition, resolveErr := catalog.ResolveItem(uint32(itemID))
		if resolveErr != nil || definition.Kind != dungeonDropItemEquipment {
			return false
		}
		rule, ok := currentEquipmentPlacementRuleForPVFType(definition.EquipmentType)
		if !ok && normalizeEquipmentPlacementPVFType(definition.EquipmentType) == "[creature]" {
			// The free placement path excludes pets. Native Buff uses actor slot 26.
			rule.targetSlot, rule.class, ok = 26, currentEquipmentPlacementClassCreature, true
		}
		if !ok || rule.targetSlot != int16(slot) {
			return false
		}
		if list == currentEquipmentPlacementListEquipment {
			// The worn resolver has already mapped the native index to storage.
			return true
		}
		class, classErr := currentEquipmentPlacementClassForSource(list, 0)
		return classErr == nil && class == rule.class
	}
}
