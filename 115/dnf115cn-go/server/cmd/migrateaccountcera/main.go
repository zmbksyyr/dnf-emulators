// Explicit one-time migration. Run only after an offline backup and a
// confirmed legacy balance choice. Replays never restore spent balance.
package main

import (
	"context"
	"dnflocal/internal/characters"
	"flag"
	"fmt"
)

func main() {
	db := flag.String("database", "", "database")
	role := flag.Int64("source-role", 0, "confirmed source role")
	balance := flag.Uint64("expected-balance", 0, "exact inspected balance")
	flag.Parse()
	if *db == "" || *role <= 0 || *balance > 2147483647 {
		panic("explicit valid database/source/balance required")
	}
	s, e := characters.Open(*db)
	if e != nil {
		panic(e)
	}
	defer s.Close()
	ctx := context.Background()
	if e = s.OpenAccountCera(ctx); e != nil {
		panic(e)
	}
	if e = s.MigrateAccountCera(ctx, *role, uint32(*balance)); e != nil {
		panic(e)
	}
	fmt.Println("account Cera migration recorded; legacy wallets preserved")
}
