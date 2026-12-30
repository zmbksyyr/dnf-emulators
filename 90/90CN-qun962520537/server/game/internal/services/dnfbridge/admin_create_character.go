package dnfbridge

// Admin (GM backend) character creation.
//
// This re-uses the same repository creation workflow as the in-game
// handleGameCreateCharacter path: one dnfcharacterdata.Creator transaction
// writes account/character/stats/roster/inventory/equipment/skill/settings
// rows, and any failure rolls the whole creation back.
//
// It never touches the client protocol: the account simply logs in later and
// sees the new role in the character-select list.

import (
	"context"
	"fmt"
	"strconv"
	"strings"
	"time"

	"longheng.io/server/internal/modules/dnf/jobmap"
	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

// gmAdminJobByName maps the job aliases accepted by the backend to EXE job ids.
var gmAdminJobByName = map[string]int{
	"swordman":         0,
	"ghost_knight":     0,
	"fighter":          1,
	"gunner":           2,
	"mage":             3,
	"priest":           4,
	"thief":            5,
	"demonic_swordman": 6,
	"knight":           12,
	"guardian":         12,
}

type gmCreatedCharacter struct {
	CharacterID string `json:"characterId"`
	RoleName    string `json:"roleName"`
	Job         int    `json:"job"`
	Slot        int    `json:"slot"`
	AccountID   string `json:"accountId"`
}

// gmResolveAccountID accepts either "dnf:示例账号1" or the web account name and
// returns the game account_id.
func (s *Service) gmResolveAccountID(ctx context.Context, ref string) (string, error) {
	ref = strings.TrimSpace(ref)
	if ref == "" {
		return "", fmt.Errorf("账号不能为空")
	}
	if strings.HasPrefix(ref, "dnf:") {
		return ref, nil
	}
	db, err := s.gmLoadoutDatabase()
	if err != nil {
		return "", fmt.Errorf("账号库不可用: %w", err)
	}
	var accountID string
	if err := db.QueryRowContext(ctx, "SELECT account_id FROM dnf90_web_accounts WHERE account = ?", ref).Scan(&accountID); err != nil {
		return "", fmt.Errorf("账号不存在: %s", ref)
	}
	return accountID, nil
}

// gmAdminCreateCharacter creates a character for an account from the GM backend.
func (s *Service) gmAdminCreateCharacter(ctx context.Context, accountRef, roleName, jobRef string) (gmCreatedCharacter, error) {
	var result gmCreatedCharacter
	roleName = strings.TrimSpace(roleName)
	if roleName == "" {
		return result, fmt.Errorf("角色名不能为空")
	}
	job, err := gmAdminJobID(jobRef)
	if err != nil {
		return result, err
	}
	if !jobmap.Valid(job) {
		return result, fmt.Errorf("职业无效: %s", jobRef)
	}
	repos, ok := s.repositoryGroup()
	if !ok || repos.Character == nil {
		return result, fmt.Errorf("角色仓储不可用")
	}
	accountID, err := s.gmResolveAccountID(ctx, accountRef)
	if err != nil {
		return result, err
	}
	existing, err := s.listCharacters(ctx, repos, accountID)
	if err != nil {
		return result, fmt.Errorf("读取角色列表失败: %w", err)
	}
	if len(existing) >= defaultCharacterSlots {
		return result, fmt.Errorf("账号角色栏已满（%d 个）", defaultCharacterSlots)
	}
	nameRaw := gmEncodeClientText(roleName)
	name, err := decodeCharacterName(nameRaw)
	if err != nil || strings.TrimSpace(name) == "" {
		return result, fmt.Errorf("角色名编码无效: %s", roleName)
	}
	if duplicated, checkErr := s.characterNameExists(ctx, repos, existing, name); checkErr != nil {
		return result, fmt.Errorf("角色名查重失败: %w", checkErr)
	} else if duplicated {
		return result, fmt.Errorf("角色名已存在: %s", name)
	}
	characterID, err := s.nextCharacterID(ctx, repos, existing)
	if err != nil {
		return result, fmt.Errorf("分配角色ID失败: %w", err)
	}
	slot := nextCharacterSlot(existing)
	now := time.Now().UTC()
	level := newCharacterInitialLevel
	request := createCharacterRequest{job: byte(job), nameRaw: nameRaw}
	record := dnfrepo.CharacterRecord{
		CharacterID: strconv.Itoa(characterID),
		AccountID:   accountID,
		Slot:        slot,
		Name:        name,
		Job:         strconv.Itoa(job),
		Level:       level,
		Stats:       defaultCreatedCharacterStatsFromRequest(request),
		CreatedAt:   now,
		UpdatedAt:   now,
	}
	if err := s.saveNewCharacter(ctx, repos, record, nil); err != nil {
		return result, fmt.Errorf("创建角色失败: %w", err)
	}
	s.logInfo("dnfbridge admin create character",
		"account_id", accountID, "character_id", characterID, "slot", slot, "job", job, "name", name)
	result = gmCreatedCharacter{
		CharacterID: strconv.Itoa(characterID),
		RoleName:    name,
		Job:         job,
		Slot:        slot,
		AccountID:   accountID,
	}
	return result, nil
}

func gmAdminJobID(ref string) (int, error) {
	ref = strings.TrimSpace(strings.ToLower(ref))
	if ref == "" {
		return 0, fmt.Errorf("职业不能为空")
	}
	if value, err := strconv.Atoi(ref); err == nil {
		return value, nil
	}
	if value, ok := gmAdminJobByName[ref]; ok {
		return value, nil
	}
	return 0, fmt.Errorf("未知职业: %s", ref)
}
