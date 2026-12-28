package gamedata

import (
	"dfolan/internal/catalog"
	"fmt"
	"log"
)

// Guild uses the same read-only archive as the other catalogs, with no JSON or
// legacy (r)guild.etc fallback. The gateway must bind this before accepting fees.
func (s *Source) Guild() (catalog.GuildRules, error) {
	if s.mode != PVF || s.archive == nil {
		return catalog.GuildRules{}, fmt.Errorf("guild rules require PVF")
	}
	return catalog.ImportGuildRules(s.archive)
}

func preparePVFGuild(c *Catalogs, s *Source) {
	rules, err := s.Guild()
	if err != nil {
		log.Printf("warning: guild rules unavailable: %v", err)
		return
	}
	c.Guild = &rules
	log.Printf("PVF guild rules prepared: create_gold=%d script=%s source=%s", rules.CreateGold, catalog.GuildScriptPath, rules.SourceChecksum)
}
