package modtool

import (
	"bytes"
	"encoding/binary"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"path/filepath"

	"golang.org/x/sys/windows"
)

const inventoryImageHash = "0fd7071e4c03cf8a51dffa1110705183581468c7664a02465081bd8a4fe9a524"

// 只保留约 224 KB 图集的前后字节，用于升级、还原和中断恢复；不备份整个 NPK。
type inventoryImageState struct {
	Offset    int64  `json:"offset"`
	Index     int64  `json:"index"`
	Original  []byte `json:"original"`
	Installed []byte `json:"installed"`
}

func inventoryImageStatePath(client string) string {
	return filepath.Join(runtimeDir(client), "inventory-images-state.json")
}

func validInventoryImages(original, installed []byte) bool {
	hash, err := digest(bytes.NewReader(original))
	return err == nil && hash == inventoryImageHash && len(installed) >= 32 &&
		len(installed) <= len(original) && bytes.Equal(installed[:32], original[:32])
}

func readInventoryImageState(client string) (*inventoryImageState, error) {
	b, err := os.ReadFile(inventoryImageStatePath(client))
	if os.IsNotExist(err) {
		return nil, nil
	}
	if err != nil {
		return nil, err
	}
	var state inventoryImageState
	if json.Unmarshal(b, &state) != nil || !validInventoryImages(state.Original, state.Installed) {
		return nil, fmt.Errorf("装备栏图片恢复记录无效")
	}
	return &state, nil
}

// 排他打开原版归档；只定位唯一的 windowcommon.img，不依赖补丁包加载顺序。
func openInventoryArchive(client string) (*os.File, int64, int64, error) {
	path := filepath.Join(client, "ImagePacks2", "sprite_interface.NPK")
	name, err := windows.UTF16PtrFromString(path)
	if err != nil {
		return nil, 0, 0, err
	}
	h, err := windows.CreateFile(name, windows.GENERIC_READ|windows.GENERIC_WRITE, 0,
		nil, windows.OPEN_EXISTING, windows.FILE_ATTRIBUTE_NORMAL, 0)
	if err != nil {
		return nil, 0, 0, fmt.Errorf("打开装备栏图片包失败，请确认游戏已退出：%w", err)
	}
	f := os.NewFile(uintptr(h), path)
	fail := func() (*os.File, int64, int64, error) {
		f.Close()
		return nil, 0, 0, fmt.Errorf("装备栏图片包索引不匹配")
	}
	var header [20]byte
	if _, err = io.ReadFull(f, header[:]); err != nil || !bytes.HasPrefix(header[:], []byte("NeoplePack_Bill\x00")) {
		return fail()
	}
	count := binary.LittleEndian.Uint32(header[16:])
	if count == 0 || count > 1<<20 {
		return fail()
	}
	const prefix = "puchikon@neople dungeon and fighter "
	key := [256]byte{}
	copy(key[:], prefix)
	for i := len(prefix); i < 255; i++ {
		key[i] = "DNF"[(i-len(prefix))%3]
	}
	var entry [264]byte
	offset, index := int64(0), int64(0)
	for i := uint32(0); i < count; i++ {
		if _, err = io.ReadFull(f, entry[:]); err != nil {
			return fail()
		}
		var decoded [256]byte
		for j := range decoded {
			decoded[j] = entry[8+j] ^ key[j]
		}
		end := bytes.IndexByte(decoded[:], 0)
		if end >= 0 && string(decoded[:end]) == "sprite/interface/windowcommon.img" {
			if offset != 0 {
				return fail()
			}
			offset = int64(binary.LittleEndian.Uint32(entry[:]))
			index = 20 + int64(i)*264 + 4
		}
	}
	info, err := f.Stat()
	if err != nil || offset < 20+int64(count)*264 || offset+223634 > info.Size() {
		return fail()
	}
	return f, offset, index, nil
}

func inventoryImageSize(size int) []byte {
	b := make([]byte, 4)
	binary.LittleEndian.PutUint32(b, uint32(size))
	return b
}

func inventoryImageExtent(state *inventoryImageState) []byte {
	b := make([]byte, len(state.Original))
	copy(b, state.Installed)
	return b
}

// 恢复记录已原子落盘时，允许修复上次中断留下的前后字节混合；其它改动拒绝覆盖。
func inventoryImageCompatible(current, before, after []byte) bool {
	if len(current) != len(before) || len(current) != len(after) {
		return false
	}
	for i, value := range current {
		if value != before[i] && value != after[i] {
			return false
		}
	}
	return true
}

func writeInventoryImages(f *os.File, state *inventoryImageState, enabled, recovering bool) error {
	beforeSize, afterSize := inventoryImageSize(len(state.Original)), inventoryImageSize(len(state.Installed))
	after := inventoryImageExtent(state)
	current, size := make([]byte, len(state.Original)), make([]byte, 4)
	if _, err := f.ReadAt(current, state.Offset); err != nil {
		return err
	}
	if _, err := f.ReadAt(size, state.Index); err != nil {
		return err
	}
	original := bytes.Equal(current, state.Original) && bytes.Equal(size, beforeSize)
	installed := bytes.Equal(current, after) && bytes.Equal(size, afterSize)
	if !original && !installed && !(recovering && inventoryImageCompatible(current, state.Original, after) &&
		inventoryImageCompatible(size, beforeSize, afterSize)) {
		return fmt.Errorf("装备栏图集已被其他补丁修改，未覆盖")
	}
	if (enabled && installed) || (!enabled && original) {
		return nil
	}
	data, length := state.Original, beforeSize
	if enabled {
		data, length = after, afterSize
	}
	if _, err := f.WriteAt(data, state.Offset); err != nil {
		return err
	}
	if _, err := f.WriteAt(length, state.Index); err != nil {
		return err
	}
	if err := f.Sync(); err != nil {
		return err
	}
	if _, err := f.ReadAt(current, state.Offset); err != nil {
		return err
	}
	if _, err := f.ReadAt(size, state.Index); err != nil {
		return err
	}
	if !bytes.Equal(current, data) || !bytes.Equal(size, length) {
		return fmt.Errorf("装备栏图集写入校验失败，恢复记录已保留")
	}
	return nil
}

func applyInventoryImages(client string) error {
	dir := filepath.Join(runtimeDir(client), "images")
	original, err := os.ReadFile(filepath.Join(dir, "inventory-original.img"))
	if err != nil {
		return err
	}
	installed, err := os.ReadFile(filepath.Join(dir, "inventory-zh.img"))
	if err != nil {
		return err
	}
	if !validInventoryImages(original, installed) {
		return fmt.Errorf("内置装备栏图集不匹配")
	}
	previous, err := readInventoryImageState(client)
	if err != nil {
		return err
	}
	f, offset, index, err := openInventoryArchive(client)
	if err != nil {
		return err
	}
	defer f.Close()
	if previous != nil {
		if previous.Offset != offset || previous.Index != index {
			return fmt.Errorf("图片包索引已变化，保留原恢复记录")
		}
		if bytes.Equal(previous.Installed, installed) {
			return writeInventoryImages(f, previous, true, true)
		}
		if err = writeInventoryImages(f, previous, false, true); err != nil {
			return err
		}
	}
	state := &inventoryImageState{offset, index, original, installed}
	// 校验现场但不写入；同版本已安装且恢复记录丢失时也可重建记录。
	current, size := make([]byte, len(original)), make([]byte, 4)
	if _, err = f.ReadAt(current, offset); err != nil {
		return err
	}
	if _, err = f.ReadAt(size, index); err != nil {
		return err
	}
	if !(bytes.Equal(current, original) && bytes.Equal(size, inventoryImageSize(len(original)))) &&
		!(bytes.Equal(current, inventoryImageExtent(state)) && bytes.Equal(size, inventoryImageSize(len(installed)))) {
		return fmt.Errorf("装备栏图集与适配原版不符，未安装图片汉化")
	}
	if err = writeLocalizationFile(inventoryImageStatePath(client), func(w io.Writer) error {
		return json.NewEncoder(w).Encode(state)
	}); err != nil {
		return err
	}
	return writeInventoryImages(f, state, true, true)
}

func restoreInventoryImages(client string) error {
	state, err := readInventoryImageState(client)
	if err != nil || state == nil {
		return err
	}
	f, offset, index, err := openInventoryArchive(client)
	if err != nil {
		return err
	}
	defer f.Close()
	if state.Offset != offset || state.Index != index {
		return fmt.Errorf("图片包索引已变化，停止还原装备栏图片")
	}
	if err = writeInventoryImages(f, state, false, true); err != nil {
		return err
	}
	return os.Remove(inventoryImageStatePath(client))
}
