package main

import (
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/x509"
	"crypto/x509/pkix"
	"dnf100remote/internal/accounts"
	"dnf100remote/internal/gateway"
	"encoding/pem"
	"errors"
	"flag"
	"log"
	"math/big"
	"net"
	"net/http"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"time"
)

func main() {
	data := flag.String("data", "data", "Private account and TLS directory")
	listen := flag.String("listen", "127.0.0.1:18443", "HTTPS listener")
	certOnly := flag.Bool("init-cert", false, "Generate TLS identity, then exit")
	gameChannel := flag.Int("game-channel-port", 0, "Authenticated channel-1011 endpoint (0, 10011, 27122, or opt-in 27127)")
	raidRecruitment := flag.Bool("authenticated-raid-recruitment", false, "Allow ordinary 27127 sessions to opt in to authenticated raid recruitment")
	gamePilot := flag.String("game-pilot-mids", "", "Comma-separated MIDs allowed to use the pilot game route")
	pilotOnly := flag.Bool("pilot-accounts-only", false, "Allow only the preprovisioned pilot accounts and disable registrations")
	sessionListen := flag.String("session-listen", "", "Optional loopback-only HTTPS session lookup listener")
	names := flag.String("cert-hosts", "82.157.201.19,10.2.0.9,127.0.0.1", "Certificate IPs or DNS names")
	certificate := flag.String("tls-certificate", "", "Absolute path to an existing server certificate")
	privateKey := flag.String("tls-key", "", "Absolute path to the matching server key")
	flag.Parse()
	pilotMIDs, err := validateSessionRouting(*gameChannel, *gamePilot, *pilotOnly, *sessionListen, *certOnly, *raidRecruitment)
	if err != nil {
		log.Fatal(err)
	}
	if e := os.MkdirAll(*data, 0700); e != nil {
		log.Fatal(e)
	}
	cert, key := filepath.Join(*data, "server.crt"), filepath.Join(*data, "server.key")
	if *certificate != "" || *privateKey != "" {
		if !filepath.IsAbs(*certificate) || !filepath.IsAbs(*privateKey) || *certOnly {
			log.Fatal("Using an existing TLS identity requires both absolute file paths")
		}
		cert, key = *certificate, *privateKey
	} else if e := ensureCertificate(cert, key, strings.Split(*names, ",")); e != nil {
		log.Fatal(e)
	}
	if *certOnly {
		log.Print("TLS_IDENTITY_READY")
		return
	}
	store, e := accounts.Open(filepath.Join(*data, "accounts.json"))
	if e != nil {
		log.Fatal(e)
	}
	if *pilotOnly {
		if e := store.ValidatePilotMIDs(pilotMIDs); e != nil {
			log.Fatal(e)
		}
	}
	api := gateway.New(store)
	api.GameChannelPort = *gameChannel
	api.AuthenticatedRaidRecruitment = *raidRecruitment
	api.GamePilotMIDs = pilotMIDs
	api.PilotOnly = *pilotOnly
	srv := &http.Server{Addr: *listen, Handler: api, ReadHeaderTimeout: 5 * time.Second, ReadTimeout: 10 * time.Second, WriteTimeout: 20 * time.Second, IdleTimeout: 30 * time.Second, MaxHeaderBytes: 8192}
	if *sessionListen != "" {
		listener, err := net.Listen("tcp", *sessionListen)
		if err != nil {
			log.Fatal(err)
		}
		lookup := &http.Server{Handler: http.HandlerFunc(api.SessionLookup), ReadHeaderTimeout: 5 * time.Second, ReadTimeout: 10 * time.Second, WriteTimeout: 10 * time.Second, IdleTimeout: 15 * time.Second, MaxHeaderBytes: 8192}
		go func() { log.Fatal(lookup.ServeTLS(listener, cert, key)) }()
	}
	log.Printf("ACCOUNT_API_START listen=%s gameReady=false nativeAccountProvisioning=false", *listen)
	log.Fatal(srv.ListenAndServeTLS(cert, key))
}

func validateSessionRouting(gameChannel int, gamePilot string, pilotOnly bool, sessionListen string, certOnly, raidRecruitment bool) (map[uint32]struct{}, error) {
	if raidRecruitment && gameChannel != gateway.AuthenticatedChannelPort {
		return nil, errors.New("Authenticated raid recruitment requires the ordinary 27127 route")
	}
	switch gameChannel {
	case 0, 10011, 27122:
	case gateway.AuthenticatedChannelPort:
		if pilotOnly || gamePilot != "" {
			return nil, errors.New("Opt-in 27127 routing does not support pilot account settings")
		}
		if sessionListen == "" || certOnly {
			return nil, errors.New("Opt-in 27127 routing requires its loopback session endpoint")
		}
	default:
		return nil, errors.New("Invalid authenticated game channel")
	}
	var pilotMIDs map[uint32]struct{}
	if gamePilot != "" {
		if gameChannel != 27122 {
			return nil, errors.New("A game pilot requires the isolated 27122 route")
		}
		pilotMIDs = make(map[uint32]struct{})
		for _, field := range strings.Split(gamePilot, ",") {
			value, err := strconv.ParseUint(strings.TrimSpace(field), 10, 32)
			mid := uint32(value)
			if _, duplicate := pilotMIDs[mid]; err != nil || mid == 0 || duplicate || len(pilotMIDs) == 4 {
				return nil, errors.New("Invalid game pilot MID list")
			}
			pilotMIDs[mid] = struct{}{}
		}
	}
	if sessionListen != "" {
		host, port, err := net.SplitHostPort(sessionListen)
		if ip := net.ParseIP(host); err != nil || !ip.IsLoopback() {
			return nil, errors.New("The session lookup listener must use a loopback address")
		}
		if gameChannel == gateway.AuthenticatedChannelPort {
			portNumber, err := strconv.ParseUint(port, 10, 16)
			if err != nil || portNumber == 0 {
				return nil, errors.New("Opt-in 27127 routing requires an explicit nonzero session lookup port")
			}
		}
	}
	if pilotOnly && (len(pilotMIDs) == 0 || sessionListen == "" || certOnly) {
		return nil, errors.New("Pilot-only account service requires its allowlist and loopback session endpoint")
	}
	return pilotMIDs, nil
}

func ensureCertificate(certPath, keyPath string, names []string) error {
	_, ce := os.Stat(certPath)
	_, ke := os.Stat(keyPath)
	if ce == nil && ke == nil {
		return nil
	}
	if !errors.Is(ce, os.ErrNotExist) || !errors.Is(ke, os.ErrNotExist) {
		return errors.New("TLS identity incomplete; refusing automatic replacement")
	}
	key, e := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if e != nil {
		return e
	}
	serial, e := rand.Int(rand.Reader, new(big.Int).Lsh(big.NewInt(1), 128))
	if e != nil {
		return e
	}
	t := &x509.Certificate{SerialNumber: serial, Subject: pkix.Name{CommonName: "DNF100 Remote Account Service"}, NotBefore: time.Now().Add(-5 * time.Minute), NotAfter: time.Now().AddDate(2, 0, 0), KeyUsage: x509.KeyUsageDigitalSignature | x509.KeyUsageCertSign, ExtKeyUsage: []x509.ExtKeyUsage{x509.ExtKeyUsageServerAuth}, BasicConstraintsValid: true, IsCA: true}
	for _, name := range names {
		if ip := net.ParseIP(name); ip != nil {
			t.IPAddresses = append(t.IPAddresses, ip)
		} else if name != "" {
			t.DNSNames = append(t.DNSNames, name)
		}
	}
	der, e := x509.CreateCertificate(rand.Reader, t, t, &key.PublicKey, key)
	if e != nil {
		return e
	}
	keyDER, e := x509.MarshalPKCS8PrivateKey(key)
	if e != nil {
		return e
	}
	if e = writeNew(keyPath, pem.EncodeToMemory(&pem.Block{Type: "PRIVATE KEY", Bytes: keyDER})); e != nil {
		return e
	}
	return writeNew(certPath, pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: der}))
}
func writeNew(path string, b []byte) error {
	f, e := os.OpenFile(path, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0600)
	if e != nil {
		return e
	}
	if _, e = f.Write(b); e != nil {
		f.Close()
		return e
	}
	return f.Close()
}
