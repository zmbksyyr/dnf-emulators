package database

import (
	"context"
	"encoding/json"
	"fmt"
	"strconv"
	"time"
)

type WardrobeRank struct {
	Cutoff    int64  `json:"cutoff"`
	Board     string `json:"board"`
	Rank      int    `json:"rank"`
	AccountID int64  `json:"account_id"`
	ShareID   int64  `json:"share_id"`
	Title     string `json:"title"`
	Votes     int    `json:"votes"`
	Reward    int64  `json:"reward"`
	Paid      bool   `json:"paid"`
	Error     string `json:"error,omitempty"`
}

func (r WardrobeRank) GrantID() string {
	return fmt.Sprintf("wardrobe-rank:%d:%s:%d", r.Cutoff, r.Board, r.AccountID)
}

// SnapshotWardrobeDay advances one persisted cutoff in the same transaction as
// all rankings. History predicates reconstruct votes at 06:00 after downtime.
// An immutable config revision is selected as of that cutoff, never today's
// edited reward schedule. Currency payout is a separately retriable outbox.
func (l *LauncherStore) SnapshotWardrobeDay(ctx context.Context, now time.Time) (bool, error) {
	tx, err := l.db.BeginTx(ctx, nil)
	if err != nil {
		return false, err
	}
	defer tx.Rollback()
	var cutoff int64
	if err = tx.QueryRowContext(ctx, `SELECT next_cutoff FROM wardrobe_clock WHERE id=1`).Scan(&cutoff); err != nil {
		return false, err
	}
	if cutoff > now.Unix() {
		return false, nil
	}
	var raw string
	if err = tx.QueryRowContext(ctx, `SELECT data FROM wardrobe_config WHERE effective<=? ORDER BY revision DESC LIMIT 1`, cutoff*1000).Scan(&raw); err != nil {
		return false, err
	}
	var cfg WardrobeConfig
	if err = json.Unmarshal([]byte(raw), &cfg); err != nil {
		return false, err
	}
	rows, err := tx.QueryContext(ctx, `SELECT s.id,s.account_id,s.title,s.profession,s.look,COUNT(f.id) AS votes FROM wardrobe_shares s LEFT JOIN wardrobe_favorites f ON f.share_id=s.id AND f.created<=? AND (f.removed IS NULL OR f.removed>?) WHERE s.created<=? AND (s.deleted IS NULL OR s.deleted>?) GROUP BY s.id HAVING COUNT(f.id)>0 ORDER BY votes DESC,s.created,s.id`, cutoff*1000, cutoff*1000, cutoff*1000, cutoff*1000)
	if err != nil {
		return false, err
	}
	type candidate struct {
		id, account       int64
		title             string
		profession, votes int
		look              WardrobeLook
	}
	var candidates []candidate
	for rows.Next() {
		var c candidate
		var look string
		if err = rows.Scan(&c.id, &c.account, &c.title, &c.profession, &look, &c.votes); err != nil {
			rows.Close()
			return false, err
		}
		if err = json.Unmarshal([]byte(look), &c.look); err != nil {
			rows.Close()
			return false, err
		}
		if cfg.Policy.Allows(c.look) {
			candidates = append(candidates, c)
		}
	}
	err = rows.Err()
	rows.Close()
	if err != nil {
		return false, err
	}
	seen := map[string]map[int64]bool{}
	places := map[string]int{}
	for _, c := range candidates {
		for _, board := range []string{"total", "job:" + strconv.Itoa(c.profession)} {
			if seen[board] == nil {
				seen[board] = map[int64]bool{}
			}
			if seen[board][c.account] {
				continue
			}
			seen[board][c.account] = true
			places[board]++
			rank := places[board]
			// Keep the top 100 as the daily public snapshot; reward configuration is
			// constrained to those positions, with no payout for zero-vote entries.
			if rank > 100 {
				continue
			}
			rewards := cfg.JobRewards
			if board == "total" {
				rewards = cfg.TotalRewards
			}
			var reward int64
			if rank <= len(rewards) {
				reward = rewards[rank-1]
			}
			if _, err = tx.ExecContext(ctx, `INSERT INTO wardrobe_rankings(cutoff,board,rank,account_id,share_id,title,votes,reward,paid) VALUES(?,?,?,?,?,?,?,?,?)`, cutoff, board, rank, c.account, c.id, c.title, c.votes, reward, reward == 0); err != nil {
				return false, err
			}
		}
	}
	if _, err = tx.ExecContext(ctx, `UPDATE wardrobe_clock SET next_cutoff=? WHERE id=1`, cutoff+86400); err != nil {
		return false, err
	}
	return true, tx.Commit()
}
func (l *LauncherStore) WardrobeRanks(ctx context.Context, pending bool) ([]WardrobeRank, error) {
	q := `SELECT cutoff,board,rank,account_id,share_id,title,votes,reward,paid,error FROM wardrobe_rankings WHERE cutoff=(SELECT next_cutoff-86400 FROM wardrobe_clock WHERE id=1) ORDER BY board,rank`
	if pending {
		q = `SELECT cutoff,board,rank,account_id,share_id,title,votes,reward,paid,error FROM wardrobe_rankings WHERE paid=0 AND reward>0 ORDER BY attempted,cutoff,board,rank LIMIT 200`
	}
	rows, err := l.db.QueryContext(ctx, q)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	out := []WardrobeRank{}
	for rows.Next() {
		var r WardrobeRank
		if err = rows.Scan(&r.Cutoff, &r.Board, &r.Rank, &r.AccountID, &r.ShareID, &r.Title, &r.Votes, &r.Reward, &r.Paid, &r.Error); err != nil {
			return nil, err
		}
		out = append(out, r)
	}
	return out, rows.Err()
}
func (l *LauncherStore) MarkWardrobeReward(ctx context.Context, r WardrobeRank, payoutErr error) error {
	message := ""
	if payoutErr != nil {
		message = payoutErr.Error()
		if len(message) > 1000 {
			message = message[:1000]
		}
	}
	_, err := l.db.ExecContext(ctx, `UPDATE wardrobe_rankings SET paid=?,error=?,attempted=? WHERE cutoff=? AND board=? AND rank=? AND paid=0`, payoutErr == nil, message, time.Now().UnixMilli(), r.Cutoff, r.Board, r.Rank)
	return err
}
