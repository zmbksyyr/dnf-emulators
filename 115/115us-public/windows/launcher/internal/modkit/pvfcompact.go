package modkit

import (
	"bytes"
	"crypto/sha256"
	"encoding/binary"
	"encoding/hex"
	"fmt"
	"io"
	"os"
	"sort"
)

// PVFCompactResult describes a physical repack. Every file record and its
// referenced payload remain present, including duplicate and empty records.
type PVFCompactResult struct {
	Files, Groups     int
	OldSize, NewSize  int64
	RemovedPlainBytes int64
	PayloadSHA256     string
}

// CompactPVF removes unreachable bytes left by append-only entry replacement.
// It preserves string pools and the native path index byte for byte, so cells
// retain their original string magic. The destination must not already exist.
// The result is verified by reading back every record's payload before success.
func CompactPVF(src, dst string) (res PVFCompactResult, retErr error) {
	v, closeSrc, err := openPVFView(src)
	if err != nil {
		return res, err
	}
	defer closeSrc()
	in, err := os.Open(src)
	if err != nil {
		return res, err
	}
	defer in.Close()
	st, err := in.Stat()
	if err != nil {
		return res, err
	}
	res.OldSize = st.Size()
	res.Files, res.Groups = v.fileCount, v.groupCount
	records := make([][]int, v.groupCount)
	for i := 0; i < v.fileCount; i++ {
		r := v.table[i*pvfFileItemSize:]
		g := int(int32(binary.LittleEndian.Uint32(r[8:])))
		if g < 0 || g >= v.groupCount {
			return res, fmt.Errorf("record %d has invalid group %d", i, g)
		}
		records[g] = append(records[g], i)
	}
	out, err := os.OpenFile(dst, os.O_CREATE|os.O_EXCL|os.O_RDWR, 0600)
	if err != nil {
		return res, err
	}
	defer func() {
		out.Close()
		if retErr != nil {
			os.Remove(dst)
		}
	}()
	// Reserve the unchanged-size metadata area, then emit groups as a stream.
	if _, err = out.Seek(v.bodyOff, io.SeekStart); err != nil {
		return res, err
	}
	table := append([]byte(nil), v.table...)
	groups := append([]byte(nil), v.groups...)
	digest := sha256.New()
	bodySize := 0
	for g, rows := range records {
		old, err := pvfCompactReadGroup(in, v, g)
		if err != nil {
			return res, err
		}
		sort.SliceStable(rows, func(a, b int) bool {
			x := v.table[rows[a]*pvfFileItemSize:]
			y := v.table[rows[b]*pvfFileItemSize:]
			return binary.LittleEndian.Uint32(x[12:]) < binary.LittleEndian.Uint32(y[12:])
		})
		// Identical ranges may be shared by records; preserve that sharing. Overlap
		// is valid too: each distinct range is copied without interpreting its type.
		type span struct{ off, size uint32 }
		copied := make(map[span]uint32)
		data := make([]byte, 0, len(old))
		for _, i := range rows {
			r := v.table[i*pvfFileItemSize:]
			s := span{binary.LittleEndian.Uint32(r[12:]), binary.LittleEndian.Uint32(r[16:])}
			if uint64(s.off)+uint64(s.size) > uint64(len(old)) {
				return res, fmt.Errorf("record %d exceeds group", i)
			}
			payload := old[int(s.off) : int(s.off)+int(s.size)]
			var id [8]byte
			binary.LittleEndian.PutUint32(id[:4], uint32(i))
			binary.LittleEndian.PutUint32(id[4:], s.size)
			digest.Write(id[:])
			digest.Write(payload)
			off, ok := copied[s]
			if !ok {
				off = uint32(len(data))
				data = append(data, payload...)
				copied[s] = off
			}
			binary.LittleEndian.PutUint32(table[i*pvfFileItemSize+12:], off)
		}
		res.RemovedPlainBytes += int64(len(old) - len(data))
		var packed []byte
		if bytes.Equal(data, old) {
			start, end := v.groupStart(g), v.groupEnd(g)
			packed = make([]byte, end-start)
			if _, err = in.ReadAt(packed, v.bodyOff+int64(start)); err != nil {
				return res, err
			}
		} else {
			packed, err = pvfDeflate(data)
			if err != nil {
				return res, err
			}
			pvfDecryptProtected("mAIn", packed)
		}
		if _, err = out.Write(packed); err != nil {
			return res, err
		}
		bodySize += len(packed)
		if uint64(bodySize) > uint64(1<<31-1) {
			return res, fmt.Errorf("compacted body exceeds format limit")
		}
		binary.LittleEndian.PutUint32(groups[g*8:], uint32(bodySize))
		binary.LittleEndian.PutUint32(groups[g*8+4:], uint32(len(data)))
	}
	header := v.header
	binary.LittleEndian.PutUint32(header[32:], uint32(bodySize))
	pvfDecryptProtected("iNfO", header[:])
	if _, err = out.Seek(0, io.SeekStart); err != nil {
		return res, err
	}
	if _, err = out.Write(header[:]); err != nil {
		return res, err
	}
	if _, err = out.Write(table); err != nil {
		return res, err
	}
	if _, err = in.Seek(v.hashOff, io.SeekStart); err != nil {
		return res, err
	}
	if _, err = io.CopyN(out, in, int64(v.hashSize+v.nameSize)); err != nil {
		return res, err
	}
	pvfDecryptProtected("Gidx", groups)
	if _, err = out.Write(groups); err != nil {
		return res, err
	}
	if err = out.Sync(); err != nil {
		return res, err
	}
	res.NewSize = v.bodyOff + int64(bodySize)
	// Independent file reopen validates the new offsets, types, and all payloads.
	nv, closeNew, err := openPVFView(dst)
	if err != nil {
		return res, err
	}
	defer closeNew()
	if !bytes.Equal(v.strA, nv.strA) || !bytes.Equal(v.strW, nv.strW) {
		return res, fmt.Errorf("string pool changed")
	}
	nd := sha256.New()
	for g, rows := range records {
		data, err := pvfCompactReadGroup(out, nv, g)
		if err != nil {
			return res, err
		}
		for _, i := range rows {
			r := nv.table[i*pvfFileItemSize:]
			original := v.table[i*pvfFileItemSize:]
			if !bytes.Equal(r[:12], original[:12]) || !bytes.Equal(r[16:24], original[16:24]) {
				return res, fmt.Errorf("record metadata changed: %d", i)
			}
			off, size := int(binary.LittleEndian.Uint32(r[12:])), int(binary.LittleEndian.Uint32(r[16:]))
			if off < 0 || size < 0 || off > len(data)-size {
				return res, fmt.Errorf("new record out of bounds: %d", i)
			}
			var id [8]byte
			binary.LittleEndian.PutUint32(id[:4], uint32(i))
			binary.LittleEndian.PutUint32(id[4:], uint32(size))
			nd.Write(id[:])
			nd.Write(data[off : off+size])
		}
	}
	if !bytes.Equal(digest.Sum(nil), nd.Sum(nil)) {
		return res, fmt.Errorf("payload verification failed")
	}
	res.PayloadSHA256 = hex.EncodeToString(nd.Sum(nil))
	return res, nil
}

func pvfCompactReadGroup(in *os.File, v *pvfView, g int) ([]byte, error) {
	start, end := v.groupStart(g), v.groupEnd(g)
	if start < 0 || end < start || end > v.bodySize {
		return nil, fmt.Errorf("invalid group %d", g)
	}
	packed := make([]byte, end-start)
	if _, err := in.ReadAt(packed, v.bodyOff+int64(start)); err != nil {
		return nil, err
	}
	pvfDecryptProtected("mAIn", packed)
	data, err := pvfInflate(packed)
	if err != nil {
		return nil, fmt.Errorf("group %d: %w", g, err)
	}
	if len(data) != int(binary.LittleEndian.Uint32(v.groups[g*8+4:])) {
		return nil, fmt.Errorf("group %d size mismatch", g)
	}
	return data, nil
}
