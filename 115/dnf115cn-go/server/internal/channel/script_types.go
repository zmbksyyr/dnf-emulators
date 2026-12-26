package channel

import (
	"strconv"
	"strings"
)

// scriptChannelRowTypes parses the msg10 channel script and returns the type
// declared on every channel row, keyed by (server section number, channel row
// number). The CN format written by this package and the historical fixtures
// both look like:
//
//	[server] 2
//	   11 `奥兹玛攻坚战` 76 `[ozma_raid]` 0 ... 0 ``
//	   33 `千海天` 22 `[sky_of_1k_seas]` 0 ... 0 ``
//	[/server]
//
// Only the numeric row number and the type field are read; the name is GBK
// text and is left untouched. Rows outside a [server] section are ignored.
func scriptChannelRowTypes(script []byte) map[[2]uint32]uint32 {
	types := map[[2]uint32]uint32{}
	if len(script) == 0 {
		return types
	}
	var gid uint32
	inServer := false
	for _, raw := range strings.Split(string(script), "\n") {
		line := strings.TrimSpace(strings.TrimRight(raw, "\r"))
		if line == "" {
			continue
		}
		if strings.HasPrefix(line, "[server]") {
			rest := strings.TrimSpace(strings.TrimPrefix(line, "[server]"))
			n, err := strconv.ParseUint(rest, 10, 32)
			if err != nil || n == 0 {
				inServer = false
				continue
			}
			gid, inServer = uint32(n), true
			continue
		}
		if strings.HasPrefix(line, "[/server]") {
			inServer, gid = false, 0
			continue
		}
		if !inServer {
			continue
		}
		parts := strings.Split(line, "`")
		if len(parts) < 4 {
			continue
		}
		no, err := strconv.ParseUint(strings.TrimSpace(parts[0]), 10, 32)
		if err != nil || no == 0 {
			continue
		}
		typ, err := strconv.ParseUint(strings.TrimSpace(parts[2]), 10, 32)
		if err != nil || typ > 0xff {
			continue
		}
		types[[2]uint32{gid, uint32(no)}] = uint32(typ)
	}
	return types
}
