// Package adminapi defines the private game-runtime management contract.
// It contains no web panel, database connection, scheduler or game transport.
package adminapi

import (
	"longheng.io/server/internal/modules/dnf/moderation"
	"longheng.io/server/internal/modules/dnf/onlineevent"
	"longheng.io/server/internal/modules/dnf/qqbinding"
	"longheng.io/server/internal/modules/dnf/repository"
)

const Version = 1
const Path = "/api/game/admin"

// ActionNotifyMailbox projects a mailbox already committed by another process.
// Offline recipients are covered by the selected-town bootstrap.
const ActionNotifyMailbox = "notify_mailbox"

// ActionNotifyWallet projects the authoritative account wallet (cera / token cera /
// happy token cera) to an online character as class0/0x0035. Wallet writes stay in
// the GM process; this action only refreshes the client display.
// Offline recipients receive the same projection when they next select a character.
const ActionNotifyWallet = "notify_wallet"

// ActionNotifyPremium projects an already-committed account premium contract
// (currently the black diamond membership written by the GM process during a
// CDK redemption) to an online character: class0/NOTI 0x42 activation notice,
// fatigue refresh and the full premium-service state. It never writes
// persistence; offline recipients are projected on their next login instead.
const ActionNotifyPremium = "notify_premium"

type Request struct {
	HotMutation     string                      `json:"hotMutation,omitempty"`
	HotSection      string                      `json:"hotSection,omitempty"`
	Hot             *HotSettings                `json:"hot,omitempty"`
	QQChange        *qqbinding.Change           `json:"qqChange,omitempty"`
	QQCheck         *qqbinding.CheckResult      `json:"qqCheck,omitempty"`
	PasswordReset   *PasswordReset              `json:"passwordReset,omitempty"`
	QQAck           *moderation.QQAck           `json:"qqAck,omitempty"`
	QQ              string                      `json:"qq,omitempty"`
	QQSettings      *qqbinding.Settings         `json:"qqSettings,omitempty"`
	QQComplete      *qqbinding.Complete         `json:"qqComplete,omitempty"`
	QQQuery         *qqbinding.Query            `json:"qqQuery,omitempty"`
	ModerationQuery *moderation.Query           `json:"moderationQuery,omitempty"`
	BanChange       *moderation.BanChange       `json:"banChange,omitempty"`
	AccountID       string                      `json:"accountId,omitempty"`
	Version         int                         `json:"version"`
	Action          string                      `json:"action"`
	CharacterID     uint16                      `json:"characterId,omitempty"`
	Revision        uint64                      `json:"revision,omitempty"`
	Changes         []onlineevent.ControlChange `json:"changes,omitempty"`
	ListType        byte                        `json:"listType,omitempty"`
	Slot            int16                       `json:"slot,omitempty"`
	Stack           *repository.ItemStack       `json:"stack,omitempty"`
}

type Response struct {
	Hot                *HotSettings                 `json:"hot,omitempty"`
	QQChecks           []qqbinding.Check            `json:"qqChecks,omitempty"`
	QQChanged          bool                         `json:"qqChanged,omitempty"`
	PasswordReset      *PasswordResetResult         `json:"passwordReset,omitempty"`
	ErrorCode          string                       `json:"errorCode,omitempty"`
	BanTargets         *moderation.BanTargets       `json:"banTargets,omitempty"`
	QQActions          []moderation.QQAction        `json:"qqActions,omitempty"`
	QQBlocked          bool                         `json:"qqBlocked,omitempty"`
	QQSettings         *qqbinding.Settings          `json:"qqSettings,omitempty"`
	QQBinding          *qqbinding.Binding           `json:"qqBinding,omitempty"`
	QQBindings         *qqbinding.Page              `json:"qqBindings,omitempty"`
	Clears             *moderation.ClearPage        `json:"clears,omitempty"`
	Bans               *moderation.BanPage          `json:"bans,omitempty"`
	Ban                *moderation.Ban              `json:"ban,omitempty"`
	ModerationAccounts *moderation.AccountPage      `json:"moderationAccounts,omitempty"`
	CharacterEdit      *CharacterEditStatus         `json:"characterEdit,omitempty"`
	AccountEdit        *AccountEditStatus           `json:"accountEdit,omitempty"`
	OnlineSnapshot     *OnlineSnapshot              `json:"onlineSnapshot,omitempty"`
	Version            int                          `json:"version"`
	OK                 bool                         `json:"ok"`
	Error              string                       `json:"error,omitempty"`
	Online             bool                         `json:"online"`
	Activities         *onlineevent.ControlSnapshot `json:"activities,omitempty"`
	PremiumTypes       []int64                      `json:"premiumTypes,omitempty"`
	CrystalCubeItemIDs [6]int64                     `json:"crystalCubeItemIds,omitempty"`
	StackRow           []byte                       `json:"stackRow,omitempty"`
}
