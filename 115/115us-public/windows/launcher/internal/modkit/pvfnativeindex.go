package modkit

import (
	"encoding/binary"
	"fmt"
	"os"
	"sort"
	"unicode/utf16"
)

// The client loads HSrm into a path-pair set and a sorted pool-ID vector
// (147CD06C0). 147CCFCD0 binary-searches that vector before 147CCFF40
// checks the pair. A file-table-only insertion is invisible to this reader.
func pvfNativeIndex(src string, v *pvfView, table []byte, added [][]byte, strA, strW *[]byte) ([]byte, error) {
	f, err := os.Open(src)
	if err != nil {
		return nil, err
	}
	defer f.Close()
	h := make([]byte, v.hashSize)
	if _, err = f.ReadAt(h, v.hashOff); err != nil {
		return nil, err
	}
	pvfDecryptProtected("HSrm", h)
	if len(h) < 8 {
		return nil, fmt.Errorf("short native path index")
	}
	n := int(binary.LittleEndian.Uint32(h))
	if n > (len(h)-8)/8 {
		return nil, fmt.Errorf("invalid native pair count")
	}
	at := 4 + 8*n
	m := int(binary.LittleEndian.Uint32(h[at:]))
	if m != (len(h)-at-4)/4 || (len(h)-at-4)%4 != 0 {
		return nil, fmt.Errorf("invalid native string index")
	}
	pairs := make([]uint64, n)
	for i := range pairs {
		pairs[i] = binary.LittleEndian.Uint64(h[4+i*8:])
	}
	sort.Slice(pairs, func(i, j int) bool { return pairs[i] < pairs[j] })
	contains := func(k uint64) bool {
		i := sort.Search(len(pairs), func(i int) bool { return pairs[i] >= k })
		return i < len(pairs) && pairs[i] == k
	}
	ids := make([]uint32, m)
	for i := range ids {
		ids[i] = binary.LittleEndian.Uint32(h[at+4+i*4:])
	}
	pending := make(map[string]uint32)
	extra := make([]uint32, 0)
	intern := func(s string) uint32 {
		if x, ok := pending[s]; ok {
			return x
		}
		i := sort.Search(len(ids), func(i int) bool { return pvfUTF16Compare(v.resolve(int(int32(ids[i]))), s) >= 0 })
		if i < len(ids) && v.resolve(int(int32(ids[i]))) == s {
			return ids[i]
		}
		x := uint32(pvfAppendString(strA, strW, s))
		pending[s] = x
		extra = append(extra, x)
		return x
	}
	appended := make([]uint64, 0)
	newPairs := make(map[uint64]bool)
	fix := func(rec []byte) {
		key := binary.LittleEndian.Uint64(rec)
		if contains(key) {
			return
		}
		dirID := uint32(key >> 32)
		dir := ""
		// Newly woven records already refer to the growing pools.
		resolve := func(id uint32) string {
			if id&1 != 0 {
				return pvfReadUTF16String(*strW, int(id>>1)*2)
			}
			return pvfReadNULString(*strA, int(id>>1))
		}
		name := resolve(uint32(key))
		if dirID != 0xffffffff {
			dir = resolve(dirID)
		}
		if dir == "" {
			dirID = 0xffffffff
		}
		nameID := intern(name)
		if dirID != 0xffffffff {
			dirID = intern(dir)
		}
		key = uint64(dirID)<<32 | uint64(nameID)
		binary.LittleEndian.PutUint64(rec, key)
		if !contains(key) && !newPairs[key] {
			newPairs[key] = true
			appended = append(appended, key)
		}
	}
	for i := 0; i < len(table); i += pvfFileItemSize {
		fix(table[i : i+pvfFileItemSize])
	}
	for _, rec := range added {
		fix(rec)
	}
	if len(appended) == 0 && len(extra) == 0 {
		pvfDecryptProtected("HSrm", h)
		return h, nil
	}
	allIDs := append(ids, extra...)
	resolve := func(id uint32) string {
		if id&1 != 0 {
			return pvfReadUTF16String(*strW, int(id>>1)*2)
		}
		return pvfReadNULString(*strA, int(id>>1))
	}
	sort.SliceStable(allIDs, func(i, j int) bool { return pvfUTF16Compare(resolve(allIDs[i]), resolve(allIDs[j])) < 0 })
	out := make([]byte, 8+8*(n+len(appended))+4*len(allIDs))
	binary.LittleEndian.PutUint32(out, uint32(n+len(appended)))
	copy(out[4:], h[4:at])
	p := at
	for _, k := range appended {
		binary.LittleEndian.PutUint64(out[p:], k)
		p += 8
	}
	binary.LittleEndian.PutUint32(out[p:], uint32(len(allIDs)))
	p += 4
	for _, id := range allIDs {
		binary.LittleEndian.PutUint32(out[p:], id)
		p += 4
	}
	pvfDecryptProtected("HSrm", out)
	return out, nil
}

func pvfUTF16Compare(a, b string) int {
	if a == b {
		return 0
	}
	x, y := utf16.Encode([]rune(a)), utf16.Encode([]rune(b))
	n := len(x)
	if len(y) < n {
		n = len(y)
	}
	for i := 0; i < n; i++ {
		if x[i] < y[i] {
			return -1
		}
		if x[i] > y[i] {
			return 1
		}
	}
	if len(x) < len(y) {
		return -1
	}
	return 1
}
