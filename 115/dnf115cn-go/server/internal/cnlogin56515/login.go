package cnlogin56515

import (
	"crypto/sha256"
	"errors"
	"fmt"
)

const (
	ExpectedProvider = 254
	// ReconnectProvider is the provider byte the official 56.5.15.0 client sends
	// on CMD1 when it reconnects after choosing another channel from the
	// channel-select screen. Observed 2026-12-24 (channels5 run): first login
	// sent 254; a channel-switch reconnect sent 255 with account, flag, version,
	// context and final flag all identical to the accepted first login.
	ReconnectProvider     = 255
	DevelopmentServerCode = 3
	OfficialVersionMajor  = 56005
	OfficialVersionMinor  = 15000
)

// acceptedProvider reports whether p is a CMD1 provider byte the official
// client is known to send: 254 on first login, 255 on a channel-switch reconnect.
func acceptedProvider(p byte) bool {
	return p == ExpectedProvider || p == ReconnectProvider
}

// LoginContext controls the optional 16-byte native context block. The
// official default gate reply omits it, so Context zero value is the normal
// development-login path.
type LoginContext struct {
	HasOptionalBlock bool
}

// Login1Request is the decoded third message (CMD1).
type Login1Request struct {
	Account       []byte
	Provider      byte
	Ticket        []byte
	Flag          byte
	Features      []byte
	Opaque        [loginOpaqueBytes]byte
	VersionWords  [2]uint32
	OptionalBlock []byte
	ContextCode   uint16
	AddressWords  []uint32
	FinalFlag     byte
}

func (Login1Request) String() string { return "CN CMD1 login [redacted]" }

// DecodeLogin1 parses the bounded official CMD1 body.
func DecodeLogin1(p []byte, ctx LoginContext) (Login1Request, error) {
	var v Login1Request
	r := newPayloadReader(p)
	v.Account = r.counted("account", gate2459MaxString, true)
	v.Provider = r.u8("provider")
	v.Ticket = r.counted("ticket", gate2459MaxString, true)
	v.Flag = r.u8("account flag")
	v.Features = r.counted("feature blob", 128, false)
	copy(v.Opaque[:], r.take(loginOpaqueBytes, "opaque blob"))
	for i := range v.VersionWords {
		v.VersionWords[i] = r.u32("version word")
	}
	if ctx.HasOptionalBlock {
		v.OptionalBlock = append([]byte(nil), r.take(16, "optional context")...)
	}
	v.ContextCode = r.u16("context code")
	n := r.u8("address count")
	if r.err == nil && int(n) > maxAddressRows {
		r.err = fmt.Errorf("%w: address count exceeds %d", ErrDecode, maxAddressRows)
	}
	if r.err == nil {
		v.AddressWords = make([]uint32, int(n))
		for i := range v.AddressWords {
			v.AddressWords[i] = r.u32("address word")
		}
	}
	v.FinalFlag = r.u8("final flag")
	if err := r.finish(8); err != nil {
		return Login1Request{}, err
	}
	if v.FinalFlag > 1 {
		return Login1Request{}, fmt.Errorf("%w: unsupported final flag %d", ErrDecode, v.FinalFlag)
	}
	return v, nil
}

// LoginReplyPlain returns the 4096-byte neutral official-version development
// reply. p[0] is success, p[3] is the server listener's raw channel type, and
// p[4] is the PvP discriminator for CN 56.5.15.0.
func LoginReplyPlain(channelType byte) []byte {
	p := make([]byte, 4096)
	p[0] = 1
	p[3] = channelType
	if channelType == 8 {
		p[4] = 1
	}
	return p
}

// EncodeLoginReply encrypts the CMD1 reply with slot1 (CAST5), zero-padded by
// the cipher wrapper; 4096 is already aligned, so the ciphertext stays 4096
// bytes and the complete server frame is 4112 bytes.
func EncodeLoginReply(keys []byte, channelType byte) ([]byte, error) {
	return SealServer(keys, 1, CommandLogin1, LoginReplyPlain(channelType))
}

var ErrPolicy = errors.New("CN 56.5.15.0 development login rejected")

// OfficialSession is the server side of the three-request official version
// login sequence. It never selects an account from client bytes and does not
// read databases. It accepts provider/ticket structurally and binds CMD1 to
// the account seen in CMD1554, matching the reviewed official development
// policy with no real credential authority.
type OfficialSession struct {
	keys        []byte
	channelType byte
	step        int
	accountSum  [32]byte
	haveAccount bool
}

// NewOfficialSession copies the 334-byte session keys. channelType is the
// channel row's declared type (script type: 22 ordinary town, 8 PvP, 76 ozma
// raid, ...), never a client-supplied field. The CN 56.5.15.0 reference edge
// writes that row type into login reply payload[3]
// (cmd/wireprobe/channel_identity.go channelLoginResponse); payload[4] stays
// the PvP discriminator for type 8.
func NewOfficialSession(keys []byte, channelType byte) (*OfficialSession, error) {
	if len(keys) != SessionKeyBytes {
		return nil, fmt.Errorf("session keys: got %d bytes, want %d", len(keys), SessionKeyBytes)
	}
	if channelType == 0 {
		return nil, fmt.Errorf("channel type missing (0)")
	}
	return &OfficialSession{keys: append([]byte(nil), keys...), channelType: channelType}, nil
}

// State reports the next expected login request for local diagnostics.
func (s *OfficialSession) State() string {
	switch s.step {
	case 0:
		return "expect-2496"
	case 1:
		return "expect-1554"
	case 2:
		return "expect-1"
	case 3:
		return "login-reply-sent"
	default:
		return "invalid"
	}
}

// StepSummary contains only structural metadata suitable for local logs.
type StepSummary struct {
	Command      uint16
	PlainBytes   int
	StringBytes  []int
	FeatureBytes int
	OpaqueBytes  int
	AddressCount int
	ChannelType  byte
	GateFlag     byte
	GateCapacity byte
	GateEnv      byte
	Provider     byte
	LoginFlag    byte
	VersionWords [2]uint32
	ContextCode  uint16
	FinalFlag    byte
}

// Process decrypts and validates one client request, advances exactly one
// step, and returns the encrypted canonical reply. A failure clears keys and
// closes the session logically (State becomes invalid).
func (s *OfficialSession) Process(raw []byte) ([]byte, StepSummary, error) {
	fail := func(cmd uint16, err error) ([]byte, StepSummary, error) {
		s.Cancel()
		return nil, StepSummary{Command: cmd}, err
	}
	if s == nil || s.keys == nil || s.step < 0 || s.step > 2 {
		return nil, StepSummary{}, fmt.Errorf("%w: session not awaiting request", ErrPolicy)
	}
	frame, plain, err := OpenClient(s.keys, raw)
	if err != nil {
		return fail(0, err)
	}
	expected := [3]uint16{CommandGate2496, CommandGate1554, CommandLogin1}[s.step]
	if frame.Type != 1 || frame.ID != expected {
		return fail(frame.ID, fmt.Errorf("%w: got id=%d type=%d, state=%s", ErrUnexpected, frame.ID, frame.Type, s.State()))
	}
	sum := StepSummary{Command: frame.ID, PlainBytes: len(plain)}
	var reply []byte
	switch frame.ID {
	case CommandGate2496:
		v, err := DecodeGate2496(plain)
		if err != nil {
			return fail(frame.ID, err)
		}
		for _, f := range v.Fields {
			sum.StringBytes = append(sum.StringBytes, len(f))
		}
		reply, err = EncodeGateReply(s.keys, CommandGate2496, true, 0)
		if err != nil {
			return fail(frame.ID, err)
		}
	case CommandGate1554:
		v, err := DecodeGate1554(plain)
		if err != nil {
			return fail(frame.ID, err)
		}
		if v.Flag != 0 || v.Capacity != 64 {
			return fail(frame.ID, fmt.Errorf("%w: 1554 flag=%d capacity=%d", ErrPolicy, v.Flag, v.Capacity))
		}
		// DecodeGate1554 admits the official legacy values 9 and11; the
		// 56.5.15.0 development path here accepts both DX9 and DX11.
		s.accountSum = sha256Sum(v.Account)
		s.haveAccount = true
		sum.StringBytes = []int{len(v.Account)}
		sum.GateFlag = v.Flag
		sum.GateCapacity = v.Capacity
		sum.GateEnv = v.Environment
		reply, err = EncodeGateReply(s.keys, CommandGate1554, true, 0)
		if err != nil {
			return fail(frame.ID, err)
		}
	case CommandLogin1:
		v, err := DecodeLogin1(plain, LoginContext{})
		if err != nil {
			return fail(frame.ID, fmt.Errorf("%w: CMD1 shape: %v", ErrPolicy, err))
		}
		accountMatches := s.haveAccount && sha256Sum(v.Account) == s.accountSum
		if !acceptedProvider(v.Provider) || v.Flag != 0 ||
			v.VersionWords != [2]uint32{OfficialVersionMajor, OfficialVersionMinor} ||
			v.ContextCode != DevelopmentServerCode || !accountMatches {
			return fail(frame.ID, fmt.Errorf("%w: CMD1 provider=%d flag=%d version=%v context=%d account_matches=%t", ErrPolicy, v.Provider, v.Flag, v.VersionWords, v.ContextCode, accountMatches))
		}
		sum.StringBytes = []int{len(v.Account), len(v.Ticket)}
		sum.FeatureBytes = len(v.Features)
		sum.OpaqueBytes = len(v.Opaque)
		sum.AddressCount = len(v.AddressWords)
		sum.ChannelType = s.channelType
		sum.Provider = v.Provider
		sum.LoginFlag = v.Flag
		sum.VersionWords = v.VersionWords
		sum.ContextCode = v.ContextCode
		sum.FinalFlag = v.FinalFlag
		reply, err = EncodeLoginReply(s.keys, s.channelType)
		if err != nil {
			return fail(frame.ID, err)
		}
	}
	s.step++
	return reply, sum, nil
}

// Cancel clears the private key copy and makes the session unusable.
func (s *OfficialSession) Cancel() {
	if s == nil {
		return
	}
	clear(s.keys)
	s.keys = nil
	s.haveAccount = false
	s.accountSum = [32]byte{}
	s.step = -1
}

// SessionKeys returns a copy only for offline diagnostics/tests. Normal
// callers should use OpenClient/Process.
func (s *OfficialSession) SessionKeys() []byte {
	if s == nil || s.keys == nil {
		return nil
	}
	return append([]byte(nil), s.keys...)
}

// sha256Sum is kept local to avoid exposing credentials in metadata.
func sha256Sum(b []byte) [32]byte {
	return sha256.Sum256(b)
}
