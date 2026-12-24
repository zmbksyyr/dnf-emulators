//go:build windows

package mempatch

import (
	"encoding/binary"
	"math"
	"os"
	"runtime"
	"syscall"
	"testing"
	"unsafe"
)

func TestMonsterProcessOwnership(t *testing.T) {
	h, e := claimMonsterProcess(uint32(os.Getpid()))
	if e != nil {
		t.Fatal(e)
	}
	defer syscall.CloseHandle(h)
	if other, e := claimMonsterProcess(uint32(os.Getpid())); e == nil {
		syscall.CloseHandle(other)
		t.Fatal("second runtime accepted")
	}
}

func TestMonsterHPScalingBounds(t *testing.T) {
	if v, e := scaleHP(143, 10000); e != nil || v != 14300 {
		t.Fatalf("100倍: %d %v", v, e)
	}
	if _, e := scaleHP(math.MaxInt64, 10000); e == nil {
		t.Fatal("overflow accepted")
	}
	if v, e := rescaleEffectiveHP(141, 14300, 7150); e != nil || v != 70 {
		t.Fatalf("保持受伤比例: %d %v", v, e)
	}
	if _, e := rescaleEffectiveHP(10, 0, 100); e == nil {
		t.Fatal("zero previous factor accepted")
	}
}
func TestMonsterRuntimeNoCompoundingAndRestore(t *testing.T) {
	actor := make([]byte, 0xb000)
	vt := make([]byte, 0x1320)
	node := make([]byte, 0x40)
	control := make([]byte, 16)
	addr := func(b []byte) uint64 { return uint64(uintptr(unsafe.Pointer(&b[0]))) }
	id := MonsterIdentity{Scene: 1, Manager: 2, Node: addr(node), Control: addr(control), Actor: addr(actor), VTable: addr(vt), Key: 0x31001}
	binary.LittleEndian.PutUint64(actor, id.VTable)
	binary.LittleEndian.PutUint64(vt[0x12c8:], 0x145c14140)
	binary.LittleEndian.PutUint32(node[0x10:], id.Key)
	binary.LittleEndian.PutUint64(node[0x20:], id.Control)
	binary.LittleEndian.PutUint64(node[0x28:], id.Actor+0x30)
	binary.LittleEndian.PutUint32(control[8:], 1)
	bases := [4]uint64{143, 143, 143, 143}
	for i := 0; i < 4; i++ {
		binary.LittleEndian.PutUint64(actor[0x2368+i*0xc38:], EncryptAttr64(143))
		for j := 0; j < 4; j++ {
			copy(actor[0x2368+i*0xc38+0x10+j*8:], nativeIntPair(math.Float32bits(1)))
		}
		copy(actor[0x2368+i*0xc38+0x30:], nativeIntPair(0))
		copy(actor[0x2368+i*0xc38+0x60:], nativeIntPair(0))
		binary.LittleEndian.PutUint64(actor[0x2368+i*0xc38+0x48:], EncryptAttr64(0))
	}
	binary.LittleEndian.PutUint64(actor[0x5448:], EncryptAttr64(2))
	r := &MonsterRuntime{session: &Session{handle: currentProcess(), base: expectedImageBase}, entries: map[MonsterIdentity]*monsterHPState{}}
	scene := MonsterScene{Scene: 1, DungeonID: 3, Monsters: []MonsterSnapshot{{Identity: id, Bases: bases, Current: 2}}}
	if result, e := r.Reconcile(scene, 10000); e != nil || result.Applied != 1 {
		t.Fatalf("apply: %+v %v", result, e)
	}
	for i := range bases {
		bases[i] = 14300
	}
	scene.Monsters[0].Bases = bases
	scene.Monsters[0].Current = 200
	if result, e := r.Reconcile(scene, 10000); e != nil || result.Applied != 0 {
		t.Fatalf("same rate reapplied: %+v %v", result, e)
	}
	if got := DecryptAttr64(binary.LittleEndian.Uint64(actor[0x5448:])); got != 200 {
		t.Fatalf("compounded current %d", got)
	}
	binary.LittleEndian.PutUint64(actor[0x5448:], EncryptAttr64(141))
	scene.Monsters[0].Current = 141
	if result, e := r.Reconcile(scene, 5000); e != nil || result.Applied != 1 {
		t.Fatalf("update: %+v %v", result, e)
	}
	for i := range bases {
		bases[i] = 7150
	}
	scene.Monsters[0].Bases = bases
	scene.Monsters[0].Current = 70
	if got := DecryptAttr64(binary.LittleEndian.Uint64(actor[0x5448:])); got != 70 {
		t.Fatalf("healed injured actor: %d", got)
	}
	if result, e := r.Reconcile(scene, 100); e != nil || result.Applied != 1 {
		t.Fatalf("restore: %+v %v", result, e)
	}
	for i := 0; i < 4; i++ {
		if got := DecryptAttr64(binary.LittleEndian.Uint64(actor[0x2368+i*0xc38:])); got != 143 {
			t.Fatalf("layer%d=%d", i, got)
		}
	}
	for layer := 0; layer < 4; layer++ {
		copy(actor[0x2368+layer*0xc38+0x2e0:], nativeIntPair(500))
	}
	for _, percent := range []uint32{300, 300, 200, 100} {
		if e := r.ReconcileMovement(scene, percent); e != nil {
			t.Fatal(e)
		}
		for layer := 0; layer < 4; layer++ {
			got, e := decodeNativeInt(actor[0x2368+layer*0xc38+0x2e0:])
			if e != nil || got != 500*percent/100 {
				t.Fatalf("movement layer%d=%d %v", layer, got, e)
			}
		}
	}
	// Shared combat fields: both damage types, independent factors, no
	// compounding, and returning to 100 must restore every base layer.
	for _, off := range []int{0x398, 0x3b8, 0x300, 0x3a8, 0x3c8} {
		for layer := 0; layer < 4; layer++ {
			copy(actor[0x2368+layer*0xc38+off:], nativeIntPair(uint32(10+layer)))
		}
	}
	for _, factors := range []MonsterCombatFactors{{10000, 10000, 10000}, {10000, 10000, 10000}, {100, 10000, 100}, {100, 100, 100}} {
		if e := r.ReconcileCombat(scene, factors); e != nil {
			t.Fatal(e)
		}
		for _, field := range []struct {
			off  int
			rate uint32
		}{{0x398, factors.Attack}, {0x3b8, factors.Attack}, {0x300, factors.AttackSpeed}, {0x3a8, factors.Defense}, {0x3c8, factors.Defense}} {
			for layer := 0; layer < 4; layer++ {
				got, e := decodeNativeInt(actor[0x2368+layer*0xc38+field.off:])
				if e != nil || got != uint32(10+layer)*field.rate/100 {
					t.Fatalf("combat %#x layer%d=%d %v", field.off, layer, got, e)
				}
			}
		}
	}
	if e := r.ReconcileCombat(scene, MonsterCombatFactors{10000, 0, 10000}); e == nil {
		t.Fatal("missing factor accepted")
	}
	if got, e := decodeNativeInt(actor[0x2368+0x398:]); e != nil || got != 10 {
		t.Fatal("invalid request partially applied")
	}
	resistanceState := make([]byte, 0x48)
	binary.LittleEndian.PutUint64(actor[0x1978:], addr(resistanceState))
	binary.LittleEndian.PutUint32(actor[0x1970:], 20)
	binary.LittleEndian.PutUint32(resistanceState[0x38:], 10)
	binary.LittleEndian.PutUint32(resistanceState[0x3c:], 20)
	binary.LittleEndian.PutUint32(resistanceState[0x40:], math.Float32bits(37.5))
	binary.LittleEndian.PutUint32(resistanceState[0x44:], 12345)
	neutralResistance := MonsterResistanceFactors{100, 100, 100}
	for _, rate := range []MonsterResistanceFactors{{10000, 10000, 10000}, {10000, 10000, 10000}, {0, 1, 1}, neutralResistance} {
		if e := r.ReconcileHitResistance(scene, rate, neutralResistance); e != nil {
			t.Fatal(e)
		}
		want, e := resistanceTarget([3]int32{20, 10, 20}, rate)
		if e != nil {
			t.Fatal(e)
		}
		got := [3]int32{int32(binary.LittleEndian.Uint32(actor[0x1970:])), int32(binary.LittleEndian.Uint32(resistanceState[0x38:])), int32(binary.LittleEndian.Uint32(resistanceState[0x3c:]))}
		if got != want {
			t.Fatalf("resistance %v want %v", got, want)
		}
		if binary.LittleEndian.Uint32(resistanceState[0x40:]) != math.Float32bits(37.5) || binary.LittleEndian.Uint32(resistanceState[0x44:]) != 12345 {
			t.Fatal("live resistance progress overwritten")
		}
	}
	binary.LittleEndian.PutUint32(actor[0x66c0:], 3)
	if e := r.ReconcileHitResistance(scene, neutralResistance, MonsterResistanceFactors{200, 300, 400}); e != nil {
		t.Fatal(e)
	}
	if binary.LittleEndian.Uint32(actor[0x1970:]) != 40 || binary.LittleEndian.Uint32(resistanceState[0x38:]) != 30 || binary.LittleEndian.Uint32(resistanceState[0x3c:]) != 80 {
		t.Fatal("boss resistance classification failed")
	}
	if e := r.ReconcileHitResistance(scene, neutralResistance, neutralResistance); e != nil {
		t.Fatal(e)
	}
	otherResistance := make([]byte, 0x48)
	binary.LittleEndian.PutUint64(actor[0x1978:], addr(otherResistance))
	if e := r.ReconcileHitResistance(scene, MonsterResistanceFactors{10000, 100, 100}, neutralResistance); e == nil {
		t.Fatal("changed state pointer accepted")
	}
	binary.LittleEndian.PutUint64(actor[0x1978:], addr(resistanceState))
	binary.LittleEndian.PutUint32(actor[0x66c0:], 0)
	runtime.KeepAlive(resistanceState)
	runtime.KeepAlive(otherResistance)
	binary.LittleEndian.PutUint32(actor[0x15c:], 0x211)
	binary.LittleEndian.PutUint32(actor[0x8dcc:], 500)
	binary.LittleEndian.PutUint32(actor[0x8dd0:], 75)
	for _, test := range []struct{ rank, small, boss, want uint32 }{{0, 10000, 200, 50000}, {0, 10000, 200, 50000}, {0, 1, 200, 5}, {3, 1, 200, 1000}, {4, 1, 200, 500}, {0, 100, 100, 500}} {
		binary.LittleEndian.PutUint32(actor[0x66c0:], test.rank)
		if e := r.ReconcileSight(scene, test.small, test.boss); e != nil {
			t.Fatal(e)
		}
		if got := binary.LittleEndian.Uint32(actor[0x8dcc:]); got != test.want {
			t.Fatalf("sight rank%d=%d want%d", test.rank, got, test.want)
		}
		if binary.LittleEndian.Uint32(actor[0x8dd0:]) != 75 {
			t.Fatal("back vision changed")
		}
	}
	binary.LittleEndian.PutUint32(actor[0x8dcc:], 501)
	if e := r.ReconcileSight(scene, 200, 100); e == nil {
		t.Fatal("native sight change overwritten")
	}
	binary.LittleEndian.PutUint32(actor[0x8dcc:], 500)
	binary.LittleEndian.PutUint32(actor[0x15c:], 0)
	if e := r.ReconcileSight(scene, 200, 100); e == nil {
		t.Fatal("invalid native type accepted")
	}
	binary.LittleEndian.PutUint32(actor[0x15c:], 0x211)
	binary.LittleEndian.PutUint32(actor[0x8dc0:], 100)
	binary.LittleEndian.PutUint32(actor[0x8dc4:], 77)
	binary.LittleEndian.PutUint32(actor[0x543c:], 9)
	for _, test := range []struct{ rank, small, boss, want uint32 }{{0, 1, 200, 1}, {0, 1, 200, 1}, {3, 1, 200, 200}, {8, 1, 300, 300}, {4, 1, 300, 100}, {0, 10000, 100, 10000}, {0, 100, 100, 100}} {
		binary.LittleEndian.PutUint32(actor[0x66c0:], test.rank)
		if e := r.ReconcileWarlike(scene, test.small, test.boss); e != nil {
			t.Fatal(e)
		}
		if got := binary.LittleEndian.Uint32(actor[0x8dc0:]); got != test.want {
			t.Fatalf("warlike rank%d=%d want%d", test.rank, got, test.want)
		}
		if binary.LittleEndian.Uint32(actor[0x8dc4:]) != 77 || binary.LittleEndian.Uint32(actor[0x543c:]) != 9 {
			t.Fatal("warlike bonus or secondary control changed")
		}
	}
	binary.LittleEndian.PutUint32(actor[0x8dc0:], 101)
	if e := r.ReconcileWarlike(scene, 1, 100); e == nil {
		t.Fatal("native warlike change overwritten")
	}
	binary.LittleEndian.PutUint32(actor[0x8dc0:], 100)
	// Verified attack wait and native cooldown vectors.
	binary.LittleEndian.PutUint32(actor[0x75ac:], 1000)
	binary.LittleEndian.PutUint32(actor[0x5438:], uint32(0))
	binary.LittleEndian.PutUint32(actor[0x7614:], 1234)
	for _, test := range []struct{ rank, small, boss, want uint32 }{{0, 10000, 200, 10}, {0, 10000, 200, 10}, {0, 10000000, 200, 5}, {3, 10000, 200, 500}, {4, 10000, 200, 1000}, {0, 100, 100, 1000}} {
		binary.LittleEndian.PutUint32(actor[0x66c0:], test.rank)
		if e := r.ReconcileAttackWait(scene, test.small, test.boss); e != nil {
			t.Fatal(e)
		}
		if got := binary.LittleEndian.Uint32(actor[0x75ac:]); got != test.want {
			t.Fatalf("wait rank%d=%d want%d", test.rank, got, test.want)
		}
		if binary.LittleEndian.Uint32(actor[0x7614:]) != 1234 {
			t.Fatal("think term changed")
		}
	}
	nativeCooldown := make([]byte, 12)
	nativeActions := make([]byte, 3*0x68)
	for i, v := range []int32{1000, 0, -1} {
		binary.LittleEndian.PutUint32(nativeCooldown[i*4:], uint32(v))
	}
	binary.LittleEndian.PutUint64(actor[0x8670:], addr(nativeCooldown))
	binary.LittleEndian.PutUint64(actor[0x8678:], addr(nativeCooldown)+12)
	binary.LittleEndian.PutUint64(actor[0x7658:], addr(nativeActions))
	binary.LittleEndian.PutUint64(actor[0x7660:], addr(nativeActions)+uint64(len(nativeActions)))
	binary.LittleEndian.PutUint32(actor[0x87c8:], 0x12345678)
	for _, test := range []struct{ rank, small, boss, want uint32 }{{0, 10000, 200, 10}, {0, 10000, 200, 10}, {0, 10000000, 200, 1}, {3, 10000, 200, 500}, {4, 10000, 200, 1000}, {0, 100, 100, 1000}} {
		binary.LittleEndian.PutUint32(actor[0x66c0:], test.rank)
		if e := r.ReconcileSkillCooldown(scene, test.small, test.boss); e != nil {
			t.Fatal(e)
		}
		if got := binary.LittleEndian.Uint32(nativeCooldown); got != test.want {
			t.Fatalf("cooldown rank%d=%d want%d", test.rank, got, test.want)
		}
		if binary.LittleEndian.Uint32(nativeCooldown[4:]) != 0 || int32(binary.LittleEndian.Uint32(nativeCooldown[8:])) != -1 {
			t.Fatal("zero or disabled cooldown changed")
		}
		if binary.LittleEndian.Uint32(actor[0x87c8:]) != 0x12345678 {
			t.Fatal("forced deadline pointer changed")
		}
	}
	binary.LittleEndian.PutUint32(nativeCooldown, 1001)
	if e := r.ReconcileSkillCooldown(scene, 200, 100); e == nil {
		t.Fatal("changed cooldown config overwritten")
	}
	binary.LittleEndian.PutUint32(nativeCooldown, 1000)
	binary.LittleEndian.PutUint64(actor[0x8678:], addr(nativeCooldown)+16)
	if e := r.ReconcileSkillCooldown(scene, 200, 100); e == nil {
		t.Fatal("changed cooldown vector accepted")
	}
	binary.LittleEndian.PutUint64(actor[0x8678:], addr(nativeCooldown)+12)
	runtime.KeepAlive(nativeCooldown)
	runtime.KeepAlive(nativeActions)
	// Native changes must not be overwritten or restored from an old baseline.
	if e := r.ReconcileMovement(scene, 300); e != nil {
		t.Fatal(e)
	}
	copy(actor[0x2368+0x2e0:], nativeIntPair(501))
	if e := r.ReconcileMovement(scene, 100); e == nil {
		t.Fatal("native movement change overwritten")
	}
	for layer := 0; layer < 4; layer++ {
		copy(actor[0x2368+layer*0xc38+0x348:], nativeIntPair(1004))
	}
	for _, test := range []struct{ rank, want uint32 }{{0, 10}, {3, 2008}, {8, 2008}, {4, 1004}, {1, 10}} {
		binary.LittleEndian.PutUint32(actor[0x66c0:], test.rank)
		if e := r.ReconcileHitRecovery(scene, 1, 200); e != nil {
			t.Fatal(e)
		}
		for layer := 0; layer < 4; layer++ {
			got, e := decodeNativeInt(actor[0x2368+layer*0xc38+0x348:])
			if e != nil || got != test.want {
				t.Fatalf("rank%d recovery layer%d=%d %v", test.rank, layer, got, e)
			}
		}
	}
	for _, rate := range []uint32{0, 0, 100} {
		if e := r.ReconcileHitRecovery(scene, rate, 100); e != nil {
			t.Fatal(e)
		}
		for layer := 0; layer < 4; layer++ {
			got, e := decodeNativeInt(actor[0x2368+layer*0xc38+0x348:])
			if e != nil || got != 1004*rate/100 {
				t.Fatalf("zero recovery/restore layer%d=%d %v", layer, got, e)
			}
		}
	}
	if e := r.ReconcileNativeStat(scene, 200, 0x200); e == nil {
		t.Fatal("unverified field accepted")
	}
	// A bad guard in the final source layer must prevent any partial write.
	if e := r.ReconcileHitRecovery(scene, 100, 100); e != nil {
		t.Fatal(e)
	}
	binary.LittleEndian.PutUint32(actor[0x2368+3*0xc38+0x348+4:], 1)
	if e := r.ReconcileHitRecovery(scene, 1, 100); e == nil {
		t.Fatal("invalid protected field accepted")
	}
	if got, e := decodeNativeInt(actor[0x2368+0x348:]); e != nil || got != 1004 {
		t.Fatalf("partial recovery write=%d %v", got, e)
	}
	runtime.KeepAlive(actor)
	runtime.KeepAlive(vt)
	runtime.KeepAlive(node)
	runtime.KeepAlive(control)
}

func TestMonsterHPNativeMaximumWriteAndRestore(t *testing.T) {
	actor, vt, node, control := make([]byte, 0xb000), make([]byte, 0x1320), make([]byte, 0x40), make([]byte, 16)
	addr := func(b []byte) uint64 { return uint64(uintptr(unsafe.Pointer(&b[0]))) }
	id := MonsterIdentity{Actor: addr(actor), VTable: addr(vt), Node: addr(node), Control: addr(control), Key: 0x31001}
	binary.LittleEndian.PutUint64(actor, id.VTable)
	binary.LittleEndian.PutUint64(vt[0x12c8:], 0x145c14140)
	binary.LittleEndian.PutUint32(node[0x10:], id.Key)
	binary.LittleEndian.PutUint64(node[0x20:], id.Control)
	binary.LittleEndian.PutUint64(node[0x28:], id.Actor+0x30)
	binary.LittleEndian.PutUint32(control[8:], 1)
	for i := 0; i < 4; i++ {
		d := actor[0x2368+i*0xc38:]
		binary.LittleEndian.PutUint64(d, EncryptAttr64(143))
		for j := 0; j < 4; j++ {
			copy(d[0x10+j*8:], nativeIntPair(math.Float32bits(1)))
		}
		copy(d[0x30:], nativeIntPair(math.Float32bits(0.014300001)))
		binary.LittleEndian.PutUint64(d[0x48:], EncryptAttr64(0))
		copy(d[0x60:], nativeIntPair(0))
	}
	binary.LittleEndian.PutUint64(actor[0x5448:], EncryptAttr64(1))
	r := &MonsterRuntime{session: &Session{handle: currentProcess(), base: expectedImageBase}, entries: map[MonsterIdentity]*monsterHPState{}}
	snap := MonsterSnapshot{Identity: id, Bases: [4]uint64{143, 143, 143, 143}, Current: 1}
	for _, c := range []struct {
		percent       uint32
		base, current uint64
	}{{10000, 14300, 102}, {5000, 7150, 51}, {100, 143, 1}} {
		result, e := r.Reconcile(MonsterScene{Monsters: []MonsterSnapshot{snap}}, c.percent)
		if e != nil || result.Applied != 1 || len(result.Warnings) != 0 {
			t.Fatalf("reconcile %+v: %+v %v", c, result, e)
		}
		for i := range snap.Bases {
			snap.Bases[i] = DecryptAttr64(binary.LittleEndian.Uint64(actor[0x2368+i*0xc38:]))
			if snap.Bases[i] != c.base {
				t.Fatal("base mismatch")
			}
		}
		snap.Current = DecryptAttr64(binary.LittleEndian.Uint64(actor[0x5448:]))
		if snap.Current != c.current {
			t.Fatalf("current %d expected %d", snap.Current, c.current)
		}
	}
	// A mismatched current must reject every write, including all four bases.
	binary.LittleEndian.PutUint64(actor[0x5448:], EncryptAttr64(3))
	snap.Current = 3
	result, e := r.Reconcile(MonsterScene{Monsters: []MonsterSnapshot{snap}}, 10000)
	if e != nil || result.Applied != 0 || len(result.Warnings) == 0 {
		t.Fatalf("inconsistent actor accepted %+v %v", result, e)
	}
	if DecryptAttr64(binary.LittleEndian.Uint64(actor[0x2368:])) != 143 {
		t.Fatal("partial write on invalid maximum")
	}
	runtime.KeepAlive(actor)
	runtime.KeepAlive(vt)
	runtime.KeepAlive(node)
	runtime.KeepAlive(control)
}

func TestTimingTargetsNativeLimits(t *testing.T) {
	if got, e := attackWaitTarget(1000, -10, 10000000); e != nil || got != 15 {
		t.Fatalf("negative correction cap=%d %v", got, e)
	}
	if _, e := attackWaitTarget(1000, 0, 0); e == nil {
		t.Fatal("zero acceleration accepted")
	}
	if _, e := attackWaitTarget(math.MaxInt32, 0, 1); e == nil {
		t.Fatal("wait overflow accepted")
	}
	if _, e := attackWaitTarget(1, 0, 10000); e == nil {
		t.Fatal("unsafe effective wait accepted")
	}
	if got, e := attackWaitTarget(-1, 0, 10000); e != nil || got != -1 {
		t.Fatalf("disabled wait=%d %v", got, e)
	}
	if _, e := acceleratedDuration(math.MaxInt32, 1); e == nil {
		t.Fatal("cooldown overflow accepted")
	}
}
