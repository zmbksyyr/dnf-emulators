package dnfbridge

// 方向顺图：`//tp up|down|left|right`。
//
// 房间网格与门坐标来自 `re/offsets/dungeon_doors.json`（按 PVF `dungeon/*.dgn` 的
// `[pathgate pos]` 4 组 (x,y) + `[map specification]` 房间坐标生成；部署时复制到
// 服务端运行目录 `configs/dungeon_doors.json`，可用 DNFBRIDGE_GM_DUNGEON_DOORS_PATH 覆盖）。
//
// 判定规则（与用户口径一致）：
//   - 目标方向相邻房间存在 = 网格 (x, y-1)/(x, y+1)/(x-1, y)/(x+1, y) 在 rooms 里有记录；
//   - 且当前房间的 doors 里有该 side 的坐标；
//   - 目标房间存在时，op45 请求体的 PositionX/PositionY 用**当前房间该方向门**的坐标
//     （客户端 op45 语义 = 玩家此刻站在门口的位置），NextX/NextY 用目标网格坐标；
//   - 目标方向没有房间：不移动、不消耗、不弹窗，只写一条服务端日志
//     `reason=no_adjacent_room direction=up`。
//
// 黑名单与旧版 `//tp`（无方向）逻辑保持不变：无方向仍走"服务端 topo 选下一个房间"
// 的兼容路径，并写一条 WARN 日志提示应改用方向参数。

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"strings"
	"sync"
	"time"

	"longheng.io/server/internal/modules/dnf/dungeoncmd"
	"longheng.io/server/internal/modules/dnf/worldmap"
)

const (
	gmDoorsEnv              = "DNFBRIDGE_GM_DUNGEON_DOORS_PATH"
	gmDoorsDefaultPath      = "configs/dungeon_doors.json"
	gmTeleportDirectionUp   = "up"
	gmTeleportDirectionDown = "down"
	gmTeleportDirectionLeft = "left"
	gmTeleportDirectionRght = "right"
)

type gmDoorCoord struct {
	X int64 `json:"x"`
	Y int64 `json:"y"`
}

type gmDoorRoom struct {
	RoomX    *int64            `json:"room_x"`
	RoomY    *int64            `json:"room_y"`
	MapID    int64             `json:"map_id"`
	MapPath  string            `json:"map_path"`
	RoomType string            `json:"room_type"`
	Doors    []gmDoorCoordSide `json:"doors"`
}

type gmDoorCoordSide struct {
	Side string `json:"side"`
	X    int64  `json:"x"`
	Y    int64  `json:"y"`
}

type gmDoorDungeon struct {
	DungeonID int64        `json:"dungeon_id"`
	Name      string       `json:"name"`
	DGNPath   string       `json:"dgn_path"`
	Rooms     []gmDoorRoom `json:"rooms"`
}

type gmDoorFile struct {
	Dungeons []gmDoorDungeon `json:"dungeons"`
}

type gmDoorGrid struct {
	byCoord map[[2]int64]*gmDoorRoom
	byMapID map[int64]*gmDoorRoom
}

type gmDoorIndex struct {
	byDungeon map[int64]*gmDoorGrid
}

var (
	gmDoorsMu     sync.Mutex
	gmDoorsLoaded bool
	gmDoorsIndex  *gmDoorIndex
	gmDoorsErr    error
	gmDoorsPath   string
)

func gmDoorsFilePath() string {
	if value := strings.TrimSpace(envString(gmDoorsEnv, "")); value != "" {
		return value
	}
	return gmDoorsDefaultPath
}

// gmLoadDoorIndex 惰性加载并缓存 dungeon_doors.json（首次约 4MB，解析一次）。
func (s *Service) gmLoadDoorIndex() (*gmDoorIndex, error) {
	gmDoorsMu.Lock()
	defer gmDoorsMu.Unlock()
	path := gmDoorsFilePath()
	if gmDoorsLoaded && gmDoorsPath == path {
		return gmDoorsIndex, gmDoorsErr
	}
	gmDoorsLoaded = true
	gmDoorsPath = path
	gmDoorsIndex = nil
	gmDoorsErr = nil
	started := time.Now()
	data, err := os.ReadFile(path)
	if err != nil {
		gmDoorsErr = fmt.Errorf("read dungeon doors %q: %w", path, err)
		return nil, gmDoorsErr
	}
	var file gmDoorFile
	if err := json.Unmarshal(data, &file); err != nil {
		gmDoorsErr = fmt.Errorf("parse dungeon doors %q: %w", path, err)
		return nil, gmDoorsErr
	}
	index := &gmDoorIndex{byDungeon: make(map[int64]*gmDoorGrid, len(file.Dungeons))}
	for dungeonIndex := range file.Dungeons {
		dungeon := &file.Dungeons[dungeonIndex]
		grid := &gmDoorGrid{
			byCoord: make(map[[2]int64]*gmDoorRoom, len(dungeon.Rooms)),
			byMapID: make(map[int64]*gmDoorRoom, len(dungeon.Rooms)),
		}
		for roomIndex := range dungeon.Rooms {
			room := &dungeon.Rooms[roomIndex]
			if room.MapID != 0 {
				if _, exists := grid.byMapID[room.MapID]; !exists {
					grid.byMapID[room.MapID] = room
				}
			}
			if room.RoomX == nil || room.RoomY == nil {
				continue
			}
			key := [2]int64{*room.RoomX, *room.RoomY}
			if _, exists := grid.byCoord[key]; !exists {
				grid.byCoord[key] = room
			}
		}
		index.byDungeon[dungeon.DungeonID] = grid
	}
	gmDoorsIndex = index
	s.logInfo("dnfbridge gm dungeon doors loaded",
		"path", path,
		"dungeons", len(file.Dungeons),
		"elapsed_ms", time.Since(started).Milliseconds())
	return index, nil
}

func gmDirectionDelta(direction string) (int64, int64, bool) {
	switch direction {
	case gmTeleportDirectionUp:
		return 0, -1, true
	case gmTeleportDirectionDown:
		return 0, 1, true
	case gmTeleportDirectionLeft:
		return -1, 0, true
	case gmTeleportDirectionRght:
		return 1, 0, true
	default:
		return 0, 0, false
	}
}

func gmOppositeDirection(direction string) string {
	switch direction {
	case gmTeleportDirectionUp:
		return gmTeleportDirectionDown
	case gmTeleportDirectionDown:
		return gmTeleportDirectionUp
	case gmTeleportDirectionLeft:
		return gmTeleportDirectionRght
	case gmTeleportDirectionRght:
		return gmTeleportDirectionLeft
	default:
		return ""
	}
}

func gmRoomDoor(room *gmDoorRoom, side string) (gmDoorCoordSide, bool) {
	if room == nil {
		return gmDoorCoordSide{}, false
	}
	for _, door := range room.Doors {
		if strings.EqualFold(strings.TrimSpace(door.Side), side) {
			return door, true
		}
	}
	return gmDoorCoordSide{}, false
}

// gmTeleport 是 `//tp` 入口：带方向走方向顺图，不带方向走旧版"下一个房间"兼容路径。
//
// 所有内辅顺图（含 GM 后台 gm_command 触发的 tp/move/next）都从这里进：组队/攻坚队
// 状态检查必须先做，见 gm_shuntu_party_guard.go；被拒绝时不产生任何移动/清房副作用。
func (s *Service) gmTeleport(session *gameSession, args []string, privileged bool) string {
	if reply, blocked := s.gmShuntuPartyGuard(session); blocked {
		return reply
	}
	if len(args) == 0 {
		s.gmEvent(session, "game-gm-teleport-no-direction-legacy",
			"reason", "direction_missing_use_legacy_next_room",
			"hint", "use //tp up|down|left|right")
		return s.gmTeleportNextRoom(session, privileged)
	}
	direction := strings.ToLower(strings.TrimSpace(args[0]))
	if _, _, ok := gmDirectionDelta(direction); !ok {
		return "[GM] 用法：//tp up|down|left|right（不带方向=旧版下一房间）"
	}
	return s.gmTeleportDirection(session, direction, privileged)
}

// gmShuntuDoorClosedReply 是普通内辅在当前房间未清房/门未开时顺图的统一提示。
func gmShuntuDoorClosedReply() string {
	return "[GM] 顺图失败：当前房间还没清完，门还没开，无法顺图"
}

// gmTeleportDirection 按方向把角色传到相邻房间；该方向没有房间时静默不动作。
// 所有账号（含 GM 白名单与管理员通道）统一执行严格连通与清房前置。
func (s *Service) gmTeleportDirection(session *gameSession, direction string, _ bool) string {
	deltaX, deltaY, ok := gmDirectionDelta(direction)
	if !ok {
		return "[GM] 用法：//tp up|down|left|right"
	}
	blacklist, listErr := s.gmDungeonBlacklist()
	if listErr != nil {
		s.gmEvent(session, "game-gm-teleport-blocked",
			"direction", direction,
			"reason", "dungeon_blacklist_read_failed",
			"error", listErr)
		return fmt.Sprintf("[GM] 顺图失败：黑名单读取错误 %v", listErr)
	}
	index, indexErr := s.gmLoadDoorIndex()
	if indexErr != nil {
		s.gmEvent(session, "game-gm-teleport-blocked",
			"direction", direction,
			"reason", "dungeon_door_grid_unavailable",
			"error", indexErr)
		return fmt.Sprintf("[GM] 顺图失败：门坐标表不可用 %v", indexErr)
	}
	session.dungeon.mu.Lock()
	runtime := session.dungeon.runtime
	if runtime == nil || runtime.Session == nil || runtime.Room == nil {
		session.dungeon.mu.Unlock()
		s.gmEvent(session, "game-gm-teleport-blocked", "direction", direction, "reason", "not_in_dungeon")
		return ""
	}
	dungeonID := runtime.Dungeon.ID
	if _, blocked := blacklist[dungeonID]; blocked {
		session.dungeon.mu.Unlock()
		s.gmEvent(session, "game-gm-teleport-blocked",
			"direction", direction,
			"dungeon_id", dungeonID,
			"reason", "dungeon_in_blacklist",
			"blacklist_source", gmBlacklistPathForLog())
		return fmt.Sprintf("[GM] 该副本(%d)在黑名单中，禁止顺图", dungeonID)
	}
	scene, sceneOK := runtime.Session.Scene()
	if !sceneOK {
		session.dungeon.mu.Unlock()
		s.gmEvent(session, "game-gm-teleport-blocked", "direction", direction, "dungeon_id", dungeonID, "reason", "scene_missing")
		return ""
	}
	current := scene.Coordinate
	grid := index.byDungeon[dungeonID]
	currentRoom := gmFindDoorRoom(grid, current.X, current.Y, int64(scene.Map.Map.ID))
	if currentRoom == nil {
		session.dungeon.mu.Unlock()
		s.gmEvent(session, "game-gm-teleport-blocked",
			"direction", direction,
			"dungeon_id", dungeonID,
			"room", current.String(),
			"map_id", scene.Map.Map.ID,
			"reason", "current_room_not_in_dungeon_doors")
		return ""
	}
	if _, doorOK := gmRoomDoor(currentRoom, direction); !doorOK {
		session.dungeon.mu.Unlock()
		s.gmEvent(session, "game-gm-teleport-noop",
			"direction", direction,
			"dungeon_id", dungeonID,
			"room", current.String(),
			"reason", "no_door_in_direction")
		return ""
	}
	targetX, targetY := current.X+deltaX, current.Y+deltaY
	if targetX < 0 || targetY < 0 || targetX > 255 || targetY > 255 {
		session.dungeon.mu.Unlock()
		s.gmEvent(session, "game-gm-teleport-noop",
			"direction", direction,
			"dungeon_id", dungeonID,
			"room", current.String(),
			"target", fmt.Sprintf("%d:%d", targetX, targetY),
			"reason", "no_adjacent_room_out_of_range")
		return ""
	}
	var targetRoom *gmDoorRoom
	if grid != nil {
		targetRoom = grid.byCoord[[2]int64{targetX, targetY}]
	}
	if targetRoom == nil {
		session.dungeon.mu.Unlock()
		s.gmEvent(session, "game-gm-teleport-noop",
			"direction", direction,
			"dungeon_id", dungeonID,
			"room", current.String(),
			"target", fmt.Sprintf("%d:%d", targetX, targetY),
			"reason", "no_adjacent_room")
		return ""
	}
	// 连通性预检：目标必须是服务端迷宫数据声明的直接出口（PVF `[greed]` 门位表 /
	// `[warp map condition]`）。网格相邻但没有门连通的房间（必须绕路、门禁未开、
	// 剧情房）一律拒绝并给中文提示。
	//
	// 所有账号（含 GM 白名单与管理员通道）统一走 PreviewMoveByteTransition，与玩家
	// op45 过图一致校验静态连通性；随后再单独检查 scene.Cleared，确保所有副本
	// （包括带 AllowMoveBeforeClear 的副本）都必须真正清完当前房间后才能顺图，
	// 且绝不替玩家把未清房间标记为已清或绕过门连通关系。
	_, previewErr := runtime.Session.PreviewMoveByteTransition(byte(targetX), byte(targetY))
	if previewErr != nil {
		session.dungeon.mu.Unlock()
		topologyReason := "server_topology_rejects_adjacent_room"
		if errors.Is(previewErr, worldmap.ErrRoomNotConnected) {
			topologyReason = "room_not_directly_connected"
		} else if errors.Is(previewErr, worldmap.ErrRunCurrentRoomNotCleared) {
			topologyReason = "current_room_not_cleared"
		}
		s.gmEvent(session, "game-gm-teleport-blocked",
			"direction", direction,
			"dungeon_id", dungeonID,
			"room", current.String(),
			"target", fmt.Sprintf("%d:%d", targetX, targetY),
			"target_map_id", targetRoom.MapID,
			"reason", topologyReason,
			"error", previewErr)
		s.gmEvent(session, "game-shuntu-blocked",
			"char_id", selectedCharacterID(session),
			"account_id", strings.TrimSpace(s.accountIDForSession(session)),
			"dungeon_id", dungeonID,
			"maze_index", runtime.MazeIndex,
			"direction", direction,
			"source", current.String(),
			"target", fmt.Sprintf("%d:%d", targetX, targetY),
			"reason", topologyReason,
			"error", previewErr)
		if errors.Is(previewErr, worldmap.ErrRunCurrentRoomNotCleared) {
			return gmShuntuDoorClosedReply()
		}
		if errors.Is(previewErr, worldmap.ErrRoomNotConnected) {
			return fmt.Sprintf("[GM] 该房间暂时无法到达：%s 与 %d:%d 之间没有可通行的出口（不可绕门顺图）",
				current.String(), targetX, targetY)
		}
		return ""
	}
	// 所有副本、所有账号统一禁止未清房过图：即使副本带有
	// "move map even enemy"/AllowMoveBeforeClear，也必须先真正清完当前房间。
	if !scene.Cleared {
		session.dungeon.mu.Unlock()
		s.gmEvent(session, "game-gm-teleport-blocked",
			"direction", direction,
			"dungeon_id", dungeonID,
			"room", current.String(),
			"target", fmt.Sprintf("%d:%d", targetX, targetY),
			"target_map_id", targetRoom.MapID,
			"reason", "current_room_not_cleared",
			"error", "scene_cleared=false")
		s.gmEvent(session, "game-shuntu-blocked",
			"char_id", selectedCharacterID(session),
			"account_id", strings.TrimSpace(s.accountIDForSession(session)),
			"dungeon_id", dungeonID,
			"maze_index", runtime.MazeIndex,
			"direction", direction,
			"source", current.String(),
			"target", fmt.Sprintf("%d:%d", targetX, targetY),
			"reason", "current_room_not_cleared",
			"error", "scene_cleared=false")
		return gmShuntuDoorClosedReply()
	}
	// 落地坐标：优先目标房间反向门的坐标（从那一侧进入目标房间），
	// 目标缺该门时退回当前房间本方向门坐标。
	exitDoor, exitOK := gmRoomDoor(currentRoom, direction)
	landing, landingOK := gmRoomDoor(targetRoom, gmOppositeDirection(direction))
	if !landingOK {
		landing = exitDoor
		landingOK = exitOK
	}
	// 上面已强制校验 scene.Cleared，此处绝不再替任何账号补记清房。
	session.dungeon.mu.Unlock()

	body := make([]byte, dungeoncmd.MoveMapRequestSize)
	body[0] = byte(targetX)
	body[1] = byte(targetY)
	if landingOK {
		// op45 PositionX/PositionY 无符号；负坐标（部分 map 门外区域）按 0 处理。
		positionX := landing.X
		positionY := landing.Y
		if positionX < 0 {
			positionX = 0
		}
		if positionY < 0 {
			positionY = 0
		}
		writeUint32LE(body[2:6], uint32(positionX))
		writeUint32LE(body[6:10], uint32(positionY))
	}
	if err := s.handleDungeonMoveMapPlanned(session, body, nil, false); err != nil {
		s.gmEvent(session, "game-gm-teleport-blocked",
			"direction", direction,
			"dungeon_id", dungeonID,
			"room", current.String(),
			"reason", "move_commit_failed",
			"error", err)
		return fmt.Sprintf("[GM] 顺图失败：%v", err)
	}
	session.dungeon.mu.Lock()
	after := ""
	mazeIndex := 0
	if session.dungeon.runtime != nil {
		mazeIndex = session.dungeon.runtime.MazeIndex
		if session.dungeon.runtime.Session != nil {
			if movedScene, ok := session.dungeon.runtime.Session.Scene(); ok {
				after = movedScene.Coordinate.String()
			}
		}
	}
	session.dungeon.mu.Unlock()
	if after == "" || after == current.String() {
		s.gmEvent(session, "game-gm-teleport-blocked",
			"direction", direction,
			"dungeon_id", dungeonID,
			"room", current.String(),
			"reason", "move_not_committed")
		return ""
	}
	s.gmEvent(session, "game-gm-teleport-direction",
		"direction", direction,
		"dungeon_id", dungeonID,
		"maze_index", mazeIndex,
		"source", current.String(),
		"target", after,
		"door_x", landing.X,
		"door_y", landing.Y)
	s.gmEvent(session, "game-shuntu-allowed",
		"char_id", selectedCharacterID(session),
		"account_id", strings.TrimSpace(s.accountIDForSession(session)),
		"dungeon_id", dungeonID,
		"maze_index", mazeIndex,
		"direction", direction,
		"source", current.String(),
		"target", after,
		"mode", "direction",
		"gm_bypass", false,
		"reason", "connected_door")
	return fmt.Sprintf("[GM] 顺图成功(%s)：%s -> %s", direction, current.String(), after)
}

func gmFindDoorRoom(grid *gmDoorGrid, x, y, mapID int64) *gmDoorRoom {
	if grid == nil {
		return nil
	}
	if room := grid.byCoord[[2]int64{x, y}]; room != nil {
		return room
	}
	if mapID != 0 {
		if room := grid.byMapID[mapID]; room != nil {
			return room
		}
	}
	return nil
}

func writeUint32LE(dst []byte, value uint32) {
	dst[0] = byte(value)
	dst[1] = byte(value >> 8)
	dst[2] = byte(value >> 16)
	dst[3] = byte(value >> 24)
}

// gmCurrentRoomDoorSummary 供 whoami 排查：当前房间在门表里的坐标与门位。
func (s *Service) gmCurrentRoomDoorSummary(dungeonID int64, room worldmap.RoomCoordinate, mapID int64) string {
	index, err := s.gmLoadDoorIndex()
	if err != nil {
		return ""
	}
	grid := index.byDungeon[dungeonID]
	roomInfo := gmFindDoorRoom(grid, room.X, room.Y, mapID)
	if roomInfo == nil {
		return ""
	}
	parts := make([]string, 0, 4)
	for _, door := range roomInfo.Doors {
		parts = append(parts, fmt.Sprintf("%s(%d,%d)", door.Side, door.X, door.Y))
	}
	if len(parts) == 0 {
		return ""
	}
	return strings.Join(parts, " ")
}
