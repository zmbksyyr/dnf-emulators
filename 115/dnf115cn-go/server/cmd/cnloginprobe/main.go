// Command cnloginprobe is an isolated, bounded loopback probe for the
// official CN 56.5.15.0 game-login sequence. It starts with fresh official
// bootstrap material, never replays old-server frames, and does not write
// accounts, gameplay state, or databases.
package main

import (
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"net"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"time"

	"dnflocal/internal/cnlogin56515"
)

type options struct {
	listen        string
	out           string
	seconds       int
	maxConn       int
	maxReplies    int
	channelType   uint
	label         string
	observeMillis int
	testAccount   string
	testRole      string
}

func parseOptions(args []string, stderr io.Writer) (options, error) {
	var o options
	fs := flag.NewFlagSet("cnloginprobe", flag.ContinueOnError)
	fs.SetOutput(stderr)
	fs.StringVar(&o.listen, "listen", "127.0.0.1:39401", "literal 127.0.0.1:port loopback listener")
	fs.StringVar(&o.out, "out", "", "fresh evidence directory (required)")
	fs.IntVar(&o.seconds, "seconds", 60, "total probe lifetime, 1..900")
	fs.IntVar(&o.maxConn, "max-connections", 1, "connections to accept, 1..16")
	fs.IntVar(&o.maxReplies, "max-replies", 1, "official login replies to send: 1=2496, 2=2496+1554, 3=full login")
	fs.UintVar(&o.channelType, "channel-type", 22, "local listener channel type: 22 ordinary or 8 PvP")
	fs.StringVar(&o.label, "label", "dnflocal-cn56515", "optional bootstrap label, at most 128 bytes; empty omits field34")
	fs.IntVar(&o.observeMillis, "observe-ms", 3000, "after the last planned reply, wait this long to log an arriving next frame; 0 disables")
	fs.StringVar(&o.testAccount, "test-account", "local_test01", "isolated in-memory local development account name (ASCII)")
	fs.StringVar(&o.testRole, "test-role", "LocalTest", "isolated in-memory local development role name (ASCII)")
	if err := fs.Parse(args); err != nil {
		return o, err
	}
	if fs.NArg() != 0 {
		return o, fmt.Errorf("unexpected arguments: %v", fs.Args())
	}
	if _, err := parseLoopback(o.listen); err != nil {
		return o, err
	}
	if strings.TrimSpace(o.out) == "" {
		return o, errors.New("out directory is required")
	}
	if o.seconds < 1 || o.seconds > 900 {
		return o, fmt.Errorf("seconds must be 1..900, got %d", o.seconds)
	}
	if o.maxConn < 1 || o.maxConn > 16 {
		return o, fmt.Errorf("max-connections must be 1..16, got %d", o.maxConn)
	}
	if o.maxReplies < 1 || o.maxReplies > 3 {
		return o, fmt.Errorf("max-replies must be 1..3, got %d", o.maxReplies)
	}
	if o.channelType != 22 && o.channelType != 8 {
		return o, fmt.Errorf("channel-type must be 22 or 8, got %d", o.channelType)
	}
	if len([]byte(o.label)) > cnlogin56515.MaxBootstrapLabel {
		return o, fmt.Errorf("label exceeds %d bytes", cnlogin56515.MaxBootstrapLabel)
	}
	if o.observeMillis < 0 || o.observeMillis > 300000 {
		return o, fmt.Errorf("observe-ms must be 0..300000, got %d", o.observeMillis)
	}
	if _, err := cnlogin56515.RegisterLocalTestAccount(o.testAccount, o.testRole); err != nil {
		return o, err
	}
	return o, nil
}

func parseLoopback(raw string) (*net.TCPAddr, error) {
	host, portText, err := net.SplitHostPort(raw)
	if err != nil {
		return nil, fmt.Errorf("listen address: %w", err)
	}
	if host != "127.0.0.1" {
		return nil, fmt.Errorf("host must be literal 127.0.0.1, got %q", host)
	}
	port, err := strconv.Atoi(portText)
	if err != nil || port < 1 || port > 65535 {
		return nil, fmt.Errorf("port must be 1..65535, got %q", portText)
	}
	return &net.TCPAddr{IP: net.IPv4(127, 0, 0, 1), Port: port}, nil
}

func emit(w io.Writer, event map[string]any) {
	event["time"] = time.Now().UTC().Format(time.RFC3339Nano)
	raw, err := json.Marshal(event)
	if err != nil {
		return
	}
	_, _ = w.Write(append(raw, '\n'))
}

func writeAll(w io.Writer, data []byte) error {
	for len(data) > 0 {
		n, err := w.Write(data)
		if err != nil {
			return err
		}
		if n <= 0 {
			return io.ErrShortWrite
		}
		data = data[n:]
	}
	return nil
}

func hexSHA(data []byte) string {
	sum := sha256.Sum256(data)
	return hex.EncodeToString(sum[:])
}

func run(o options, stdout io.Writer) error {
	addr, err := parseLoopback(o.listen)
	if err != nil {
		return err
	}
	out, err := filepath.Abs(o.out)
	if err != nil {
		return err
	}
	if err := os.MkdirAll(out, 0755); err != nil {
		return err
	}
	runPath := filepath.Join(out, "run.json")
	eventsPath := filepath.Join(out, "events.jsonl")
	for _, path := range []string{runPath, eventsPath} {
		if _, err := os.Stat(path); err == nil {
			return fmt.Errorf("evidence file already exists: %s", path)
		} else if !errors.Is(err, os.ErrNotExist) {
			return err
		}
	}
	ln, err := net.ListenTCP("tcp4", addr)
	if err != nil {
		return fmt.Errorf("listen %s: %w", addr, err)
	}
	defer ln.Close()
	eventsFile, err := os.OpenFile(eventsPath, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0600)
	if err != nil {
		return err
	}
	defer eventsFile.Close()
	events := io.MultiWriter(eventsFile, stdout)
	started := time.Now()
	deadline := started.Add(time.Duration(o.seconds) * time.Second)
	meta := map[string]any{
		"started_utc": started.UTC().Format(time.RFC3339Nano), "pid": os.Getpid(),
		"mode": "official_cn56515_loopback_probe", "listen": ln.Addr().String(),
		"seconds": o.seconds, "max_connections": o.maxConn, "max_replies": o.maxReplies,
		"channel_type": o.channelType, "bootstrap_label": o.label,
		"bootstrap_material_bytes": cnlogin56515.MaterialBytes, "session_key_bytes": cnlogin56515.SessionKeyBytes,
		"old_server_replay": false, "source": "fresh crypto/rand 1024-byte official bootstrap",
		"local_test_account": o.testAccount, "local_test_role": o.testRole, "local_account_persistent": false,
	}
	rawMeta, _ := json.MarshalIndent(meta, "", "  ")
	if err := os.WriteFile(runPath, append(rawMeta, '\n'), 0600); err != nil {
		return err
	}
	emit(events, map[string]any{"event": "listening", "listen": ln.Addr().String()})
	_ = ln.SetDeadline(deadline)
	accepted := 0
	reason := "completed"
	for accepted < o.maxConn {
		conn, err := ln.AcceptTCP()
		if err != nil {
			var ne net.Error
			if errors.As(err, &ne) && ne.Timeout() {
				reason = "timeout"
				break
			}
			emit(events, map[string]any{"event": "accept_error", "error": err.Error()})
			reason = "accept_error"
			break
		}
		accepted++
		handle(events, conn, o, deadline, accepted)
	}
	_ = ln.Close()
	emit(events, map[string]any{"event": "finished", "reason": reason, "accepted": accepted})
	return nil
}

func handle(events io.Writer, conn *net.TCPConn, o options, deadline time.Time, id int) {
	defer conn.Close()
	emit(events, map[string]any{"event": "accepted", "connection": id, "remote": conn.RemoteAddr().String()})
	localAccount, err := cnlogin56515.RegisterLocalTestAccount(o.testAccount, o.testRole)
	if err != nil {
		emit(events, map[string]any{"event": "local_account_error", "connection": id, "error": err.Error()})
		return
	}
	emit(events, map[string]any{"event": "local_test_account_registered", "connection": id,
		"account": localAccount.AccountName, "actor_id": localAccount.ActorID, "slot": localAccount.Slot,
		"role": localAccount.RoleName, "level": 1, "persistent": false})
	bootstrap, keys, err := cnlogin56515.GenerateBootstrap([]byte(o.label))
	if err != nil {
		emit(events, map[string]any{"event": "bootstrap_generate_error", "connection": id, "error": err.Error()})
		return
	}
	session, err := cnlogin56515.NewOfficialSession(keys, byte(o.channelType))
	if err != nil {
		emit(events, map[string]any{"event": "session_create_error", "connection": id, "error": err.Error()})
		return
	}
	defer session.Cancel()
	_ = conn.SetDeadline(deadline)
	if err := writeAll(conn, bootstrap); err != nil {
		emit(events, map[string]any{"event": "bootstrap_send_error", "connection": id, "error": err.Error()})
		return
	}
	emit(events, map[string]any{"event": "bootstrap_sent", "connection": id, "direction": "server->client",
		"bytes": len(bootstrap), "sha256": hexSHA(bootstrap), "frame_hex": hex.EncodeToString(bootstrap),
		"official_dynamic": true, "compressed": false, "session_state": session.State()})
	replies := 0
	for replies < o.maxReplies && replies < 3 {
		frame, err := cnlogin56515.ReadFrame(conn)
		if err != nil {
			emit(events, map[string]any{"event": "recv_error", "connection": id, "after_replies": replies, "error": err.Error()})
			return
		}
		emit(events, map[string]any{"event": "client_frame", "connection": id, "direction": "client->server",
			"type": frame.Type, "opcode": frame.ID, "bytes": len(frame.Raw), "frame_hex": hex.EncodeToString(frame.Raw)})
		reply, summary, err := session.Process(frame.Raw)
		if err != nil {
			emit(events, map[string]any{"event": "protocol_error", "connection": id, "opcode": frame.ID, "state": session.State(), "error": err.Error()})
			return
		}
		emit(events, map[string]any{"event": "verified_request", "connection": id, "command": summary.Command,
			"plain_bytes": summary.PlainBytes, "string_lengths": summary.StringBytes, "feature_bytes": summary.FeatureBytes,
			"opaque_bytes": summary.OpaqueBytes, "address_count": summary.AddressCount, "gate_flag": summary.GateFlag,
			"gate_capacity": summary.GateCapacity, "gate_environment": summary.GateEnv, "provider": summary.Provider,
			"login_flag": summary.LoginFlag, "version_words": summary.VersionWords, "context_code": summary.ContextCode,
			"final_flag": summary.FinalFlag, "next_state": session.State()})
		if err := writeAll(conn, reply); err != nil {
			emit(events, map[string]any{"event": "reply_send_error", "connection": id, "command": summary.Command, "error": err.Error()})
			return
		}
		replies++
		emit(events, map[string]any{"event": "server_reply", "connection": id, "direction": "server->client",
			"command": summary.Command, "bytes": len(reply), "sha256": hexSHA(reply), "frame_hex": hex.EncodeToString(reply),
			"replies_this_connection": replies, "next_state": session.State()})
	}
	if replies == o.maxReplies && o.observeMillis > 0 {
		wait := time.Duration(o.observeMillis) * time.Millisecond
		if remain := time.Until(deadline); remain < wait {
			wait = remain
		}
		if wait > 0 {
			_ = conn.SetReadDeadline(time.Now().Add(wait))
			rosterSent := false
			selectionAcked := false
			for {
				frame, err := cnlogin56515.ReadFrame(conn)
				if err != nil {
					emit(events, map[string]any{"event": "next_frame_wait_result", "connection": id,
						"error": err.Error(), "state": session.State()})
					break
				}
				out := map[string]any{"event": "next_frame_observed", "connection": id, "direction": "client->server",
					"type": frame.Type, "opcode": frame.ID, "bytes": len(frame.Raw), "frame_hex": hex.EncodeToString(frame.Raw),
					"state": session.State()}
				_, plain, decErr := cnlogin56515.OpenClient(session.SessionKeys(), frame.Raw)
				if decErr != nil {
					out["decrypt_error"] = decErr.Error()
				} else {
					out["decrypt_ok"] = true
					out["plain_bytes"] = len(plain)
					if len(plain) <= 1024 {
						out["plain_hex"] = hex.EncodeToString(plain)
					}
					// Existing dnflocal gamewire handling: all-slots request in
					// mode 2 is answered by a kind=0 id=2 roster notice. Now
					// use the provisioned isolated local account's one role.
					if frame.ID == 8 && len(plain) >= 3 && plain[2] == 2 {
						roster := localAccount.Roster()
						rosterReply, sealErr := cnlogin56515.SealServer(session.SessionKeys(), 0, 2, roster)
						if sealErr != nil {
							out["roster_reply_error"] = sealErr.Error()
						} else if sendErr := writeAll(conn, rosterReply); sendErr != nil {
							out["roster_send_error"] = sendErr.Error()
						} else {
							out["roster_reply_sent"] = true
							emit(events, map[string]any{"event": "post_login_reply", "connection": id,
								"command": 8, "reply_kind": 0, "reply_opcode": 2, "bytes": len(rosterReply),
								"plain_bytes": len(roster), "role_count": 1, "role_name": localAccount.RoleName,
								"sha256": hexSHA(rosterReply), "frame_hex": hex.EncodeToString(rosterReply)})
							rosterSent = true
						}
					}
					// Existing dnflocal characters.Select shape: opcode 4 carries
					// slot+12 zero option bytes. Acknowledge only our local slot.
					if frame.ID == 4 && rosterSent && !selectionAcked {
						ok, selectErr := localAccount.HandleSelectRequest(plain)
						if selectErr != nil || ok {
							out["select_shape_ok"] = selectErr == nil
						}
						if selectErr == nil && ok {
							selectPlain := localAccount.SelectAckExpanded(512)
							ack, sealErr := cnlogin56515.SealServer(session.SessionKeys(), 1, 4, selectPlain)
							if sealErr != nil {
								out["select_reply_error"] = sealErr.Error()
							} else if sendErr := writeAll(conn, ack); sendErr != nil {
								out["select_send_error"] = sendErr.Error()
							} else {
								selectionAcked = true
								out["select_reply_sent"] = true
								emit(events, map[string]any{"event": "post_login_reply", "connection": id,
									"command": 4, "reply_kind": 1, "reply_opcode": 4, "bytes": len(ack),
									"plain_bytes": len(selectPlain), "actor_id": localAccount.ActorID,
									"slot": localAccount.Slot, "role_name": localAccount.RoleName,
									"sha256": hexSHA(ack), "frame_hex": hex.EncodeToString(ack)})
								// Existing dnflocal entry plan: immediately after the
								// selection-success command, push the actor's basic NOTI2.
								// Only the PVF-independent basic shape is wired first.
								basic := localAccount.ActorBasic()
								basicReply, basicErr := cnlogin56515.SealServer(session.SessionKeys(), 0, 2, basic)
								if basicErr == nil {
									basicErr = writeAll(conn, basicReply)
								}
								if basicErr != nil {
									out["actor_basic_error"] = basicErr.Error()
								} else {
									out["actor_basic_sent"] = true
									emit(events, map[string]any{"event": "post_login_reply", "connection": id,
										"command": 4, "reply_kind": 0, "reply_opcode": 2, "bytes": len(basicReply),
										"plain_bytes": len(basic), "actor_id": localAccount.ActorID,
										"role_name": localAccount.RoleName, "name": "actor_basic",
										"sha256": hexSHA(basicReply), "frame_hex": hex.EncodeToString(basicReply)})
								}
							}
						}
					}
					// Existing cn gamewire responses: CMD63 asks for CERA balance,
					// answered by NOTI53 kind=0; CMD707 asks purchase counts,
					// answered directly by kind=1 id707. Values are the sourced
					// empty-wallet/empty-count shapes, not invented balances.
					if frame.ID == 63 && len(plain) == 0 {
						body := cnlogin56515.CeraBalanceZero()
						reply, sealErr := cnlogin56515.SealServer(session.SessionKeys(), 0, 53, body)
						if sealErr == nil {
							sealErr = writeAll(conn, reply)
						}
						if sealErr == nil {
							emit(events, map[string]any{"event": "post_login_reply", "connection": id,
								"command": 63, "reply_kind": 0, "reply_opcode": 53, "bytes": len(reply),
								"plain_bytes": len(body), "balances": []uint32{0, 0, 0},
								"sha256": hexSHA(reply), "frame_hex": hex.EncodeToString(reply)})
						} else {
							out["cera_reply_error"] = sealErr.Error()
						}
					}
					if frame.ID == 707 && len(plain) == 8 {
						body := cnlogin56515.ShopPurchaseCountsEmpty()
						reply, sealErr := cnlogin56515.SealServer(session.SessionKeys(), 1, 707, body)
						if sealErr == nil {
							sealErr = writeAll(conn, reply)
						}
						if sealErr == nil {
							emit(events, map[string]any{"event": "post_login_reply", "connection": id,
								"command": 707, "reply_kind": 1, "reply_opcode": 707, "bytes": len(reply),
								"plain_bytes": len(body), "records": 0,
								"sha256": hexSHA(reply), "frame_hex": hex.EncodeToString(reply)})
						} else {
							out["shop_count_reply_error"] = sealErr.Error()
						}
					}
				}
				emit(events, out)
			}
		}
	}
	emit(events, map[string]any{"event": "connection_done", "connection": id, "replies": replies, "state": session.State()})
}

func main() {
	o, err := parseOptions(os.Args[1:], os.Stderr)
	if err != nil {
		fmt.Fprintln(os.Stderr, "cnloginprobe:", err)
		os.Exit(2)
	}
	if err := run(o, os.Stdout); err != nil {
		fmt.Fprintln(os.Stderr, "cnloginprobe:", err)
		os.Exit(1)
	}
}
