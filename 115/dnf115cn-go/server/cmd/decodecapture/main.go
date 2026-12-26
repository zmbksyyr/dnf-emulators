package main

import (
	"dnflocal/internal/cryptoref"
	"encoding/binary"
	"encoding/hex"
	"flag"
	"fmt"
	"os"
	"path/filepath"
	"strings"
)

func main() {
	dir := flag.String("dir", "", "run directory")
	reference := flag.String("reference", "", "synthetic DFO fixture using its documented deterministic test keys")
	flag.Parse()
	if *reference != "" {
		b, e := os.ReadFile(*reference)
		if e != nil {
			panic(e)
		}
		k := make([]byte, 334)
		for i := range k {
			k[i] = byte(i%127 + 1)
		}
		p, e := cryptoref.DecryptPayload(k, binary.LittleEndian.Uint16(b[1:]), b[16:])
		if e != nil {
			panic(e)
		}
		fmt.Println(hex.EncodeToString(p))
		return
	}
	files, e := filepath.Glob(filepath.Join(*dir, "game-*-request-*-id-*.bin"))
	if e != nil {
		panic(e)
	}
	for _, p := range files {
		raw, e := os.ReadFile(p)
		if e != nil || len(raw) < 13 {
			panic("bad capture")
		}
		base := strings.Split(filepath.Base(p), "-request-")[0]
		keys, e := os.ReadFile(filepath.Join(*dir, base+"-local-session-keys.bin"))
		if e != nil {
			panic(e)
		}
		id := binary.LittleEndian.Uint16(raw[1:])
		plain, e := cryptoref.DecryptPayload(keys[:334], id, raw[13:])
		if e != nil {
			fmt.Println(id, e)
			continue
		}
		if e = os.WriteFile(p+".decrypted", plain, 0600); e != nil {
			panic(e)
		}
		n := len(plain)
		if n > 40 {
			n = 40
		}
		fmt.Printf("COMMAND %d LENGTH %d PREFIX %s\n", id, len(plain), hex.EncodeToString(plain[:n]))
	}
}
