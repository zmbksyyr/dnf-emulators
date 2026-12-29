package main

import (
	"context"
	"crypto/rand"
	"database/sql"
	"dnflocal/internal/adminweb"
	"dnflocal/internal/characters"
	"encoding/hex"
	"encoding/json"
	"flag"
	"fmt"
	"net"
	"net/http"
	"os"
	"path/filepath"
	"time"
)

func main() {
	database := flag.String("database", "", "explicit save database")
	index := flag.String("index", "", "PVF item index")
	out := flag.String("out", "", "runtime directory")
	addr := flag.String("addr", "127.0.0.1:18088", "loopback only")
	flag.Parse()
	check := func(e error) {
		if e != nil {
			panic(e)
		}
	}
	if *database == "" || *index == "" || *out == "" {
		panic("database/index/out required")
	}
	host, _, e := net.SplitHostPort(*addr)
	check(e)
	if host != "127.0.0.1" {
		panic("only127.0.0.1 is allowed")
	}
	abs, e := filepath.Abs(*index)
	check(e)
	db, e := sql.Open("sqlite", "file:"+filepath.ToSlash(abs)+"?mode=ro")
	check(e)
	defer db.Close()
	db.SetMaxOpenConns(2)
	var hash string
	check(db.QueryRow(`SELECT value FROM meta WHERE key='source'`).Scan(&hash))
	if hash != "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07" {
		panic("PVF build mismatch")
	}
	s, e := characters.Open(*database)
	check(e)
	defer s.Close()
	ctx := context.Background()
	for _, open := range []func(context.Context) error{s.OpenGameplay, s.OpenQuests, s.OpenMail, s.OpenAccountCera, s.OpenAdmin} {
		check(open(ctx))
	}
	b := make([]byte, 32)
	_, e = rand.Read(b)
	check(e)
	token := hex.EncodeToString(b)
	listener, e := net.Listen("tcp4", *addr)
	check(e)
	bound := listener.Addr().String()
	check(os.MkdirAll(*out, 0700))
	run := map[string]any{"pid": os.Getpid(), "url": "http://" + bound + "/#" + token, "database": *database, "index": *index}
	raw, e := json.Marshal(run)
	check(e)
	check(os.WriteFile(filepath.Join(*out, "run.json"), raw, 0600))
	fmt.Println("ADMIN_READY http://" + bound)
	web := &adminweb.Server{Store: s, Index: db, Token: token, Host: bound}
	server := http.Server{Handler: web, ReadHeaderTimeout: 5 * time.Second, ReadTimeout: 10 * time.Second, WriteTimeout: 15 * time.Second, IdleTimeout: 30 * time.Second, MaxHeaderBytes: 16384}
	check(server.Serve(listener))
}
