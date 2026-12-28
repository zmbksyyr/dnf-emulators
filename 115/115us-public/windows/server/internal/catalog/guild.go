package catalog

import (
	"crypto/sha256"
	"encoding/hex"
	"fmt"
	"strconv"
	"strings"

	"dfolan/internal/catalog/pvf"
)

// GuildScriptPath is the native filename at DFO.exe 0x14a911c80.
const GuildScriptPath = "etc/guild.etc"

// GuildRules contains only fields whose creation semantics have been verified.
// Warehouse, contribution and secession fields need their own native consumers.
type GuildRules struct {
	CreateGold     uint32
	SourceChecksum string
	ScriptSHA256   string
}

func ImportGuildRules(a *pvf.Archive) (GuildRules, error) {
	if a == nil {
		return GuildRules{}, fmt.Errorf("guild rules require PVF")
	}
	raw, err := a.ReadRaw(GuildScriptPath)
	if err != nil {
		return GuildRules{}, err
	}
	text, err := a.ReadText(GuildScriptPath)
	if err != nil {
		return GuildRules{}, err
	}
	rules, err := ParseGuildRules(text)
	if err != nil {
		return GuildRules{}, err
	}
	sum := sha256.Sum256(raw)
	rules.ScriptSHA256 = hex.EncodeToString(sum[:])
	rules.SourceChecksum = a.Snapshot().Checksum
	return rules, nil
}

func ParseGuildRules(text string) (GuildRules, error) {
	var out GuildRules
	seen, reading := false, false
	var values []string
	for _, line := range strings.Split(text, "\n") {
		line = strings.TrimSpace(line)
		if line == "" || strings.HasPrefix(line, "#") || strings.HasPrefix(line, "//") {
			continue
		}
		if strings.HasPrefix(line, "[") {
			reading = line == "[guild create cost]"
			if reading {
				if seen {
					return out, fmt.Errorf("guild: duplicate [guild create cost]")
				}
				seen = true
			}
			continue
		}
		if reading {
			values = append(values, strings.Fields(line)...)
		}
	}
	if !seen || len(values) != 1 {
		return out, fmt.Errorf("guild: expected one [guild create cost] value")
	}
	v, err := strconv.ParseUint(values[0], 10, 32)
	if err != nil || v == 0 {
		return out, fmt.Errorf("guild: invalid create cost %q", values[0])
	}
	out.CreateGold = uint32(v)
	return out, nil
}
