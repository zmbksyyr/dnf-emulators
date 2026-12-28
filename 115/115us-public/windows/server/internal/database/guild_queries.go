package database

import (
	"context"
	"database/sql"
)

type guildQueries interface {
	GuildNameExists(context.Context, string) (bool, error)
	GuildForCharacter(context.Context, int64) (Guild, error)
	GuildMembers(context.Context, int64) ([]GuildMember, error)
	GuildParticipantBusy(context.Context, int64) (bool, error)
	GuildInsertRequest(context.Context, GuildCreationRequest) error
	GuildRequest(context.Context, string) (GuildCreationRequest, error)
	GuildRequestStatus(context.Context, string, string, *int64) error
	GuildReleaseParticipants(context.Context, string) error
	GuildInsert(context.Context, Guild) (int64, error)
	GuildAddMember(context.Context, int64, int64, int64) error
	GuildExpireRequests(context.Context, int64) error
	GuildSessionRequests(context.Context, int64, string) ([]GuildCreationRequest, error)
	GuildOtherSessionRequests(context.Context, int64, string) ([]GuildCreationRequest, error)
}

func (q *sqliteQueries) GuildNameExists(ctx context.Context, name string) (bool, error) {
	var exists bool
	err := q.queryRow(ctx, `SELECT EXISTS(SELECT 1 FROM guilds WHERE name=?)`, name).Scan(&exists)
	return exists, storageError(err)
}

func (q *sqliteQueries) GuildForCharacter(ctx context.Context, character int64) (Guild, error) {
	var g Guild
	err := q.queryRow(ctx, `SELECT g.id,g.name,g.introduction,g.leader_id,g.source_checksum,g.create_gold,g.created_at
 FROM guilds g JOIN guild_members m ON m.guild_id=g.id WHERE m.character_id=?`, character).
		Scan(&g.ID, &g.Name, &g.Introduction, &g.LeaderID, &g.SourceChecksum, &g.CreateGold, &g.CreatedAt)
	return g, storageError(err)
}

func (q *sqliteQueries) GuildMembers(ctx context.Context, guild int64) ([]GuildMember, error) {
	rows, err := q.friendQueryRows(ctx, `SELECT m.character_id,c.account_id,c.name,m.joined_at
 FROM guild_members m JOIN characters c ON c.id=m.character_id WHERE m.guild_id=? ORDER BY m.character_id`, guild)
	if err != nil {
		return nil, storageError(err)
	}
	defer rows.Close()
	var out []GuildMember
	for rows.Next() {
		var m GuildMember
		if err := rows.Scan(&m.CharacterID, &m.AccountID, &m.Name, &m.JoinedAt); err != nil {
			return nil, storageError(err)
		}
		out = append(out, m)
	}
	return out, storageError(rows.Err())
}

func (q *sqliteQueries) GuildParticipantBusy(ctx context.Context, character int64) (bool, error) {
	var busy bool
	err := q.queryRow(ctx, `SELECT EXISTS(SELECT 1 FROM guild_creation_participants WHERE character_id=?)`, character).Scan(&busy)
	return busy, storageError(err)
}

const guildRequestColumns = `token,founder_id,founder_account,approver_id,approver_account,founder_session,approver_session,name,introduction,source_checksum,status,guild_id,created_at,expires_at`

func scanGuildRequest(scan func(...any) error) (GuildCreationRequest, error) {
	var r GuildCreationRequest
	var guild sql.NullInt64
	err := scan(&r.Token, &r.Founder.CharacterID, &r.Founder.AccountID, &r.Approver.CharacterID, &r.Approver.AccountID,
		&r.Founder.Session, &r.Approver.Session, &r.Name, &r.Introduction, &r.SourceChecksum, &r.Status, &guild, &r.CreatedAt, &r.ExpiresAt)
	r.GuildID = guild.Int64
	return r, storageError(err)
}

func (q *sqliteQueries) GuildInsertRequest(ctx context.Context, r GuildCreationRequest) error {
	_, err := q.exec(ctx, `INSERT INTO guild_creation_requests (`+guildRequestColumns+`) VALUES(?,?,?,?,?,?,?,?,?,?,?,NULL,?,?)`,
		r.Token, r.Founder.CharacterID, r.Founder.AccountID, r.Approver.CharacterID, r.Approver.AccountID,
		r.Founder.Session, r.Approver.Session, r.Name, r.Introduction, r.SourceChecksum, r.Status, r.CreatedAt, r.ExpiresAt)
	if err != nil {
		return storageError(err)
	}
	_, err = q.exec(ctx, `INSERT INTO guild_creation_participants(character_id,token) VALUES(?,?),(?,?)`,
		r.Founder.CharacterID, r.Token, r.Approver.CharacterID, r.Token)
	return storageError(err)
}

func (q *sqliteQueries) GuildRequest(ctx context.Context, token string) (GuildCreationRequest, error) {
	return scanGuildRequest(q.queryRow(ctx, `SELECT `+guildRequestColumns+` FROM guild_creation_requests WHERE token=?`, token).Scan)
}

func (q *sqliteQueries) GuildRequestStatus(ctx context.Context, token, status string, guild *int64) error {
	_, err := q.exec(ctx, `UPDATE guild_creation_requests SET status=?,guild_id=? WHERE token=?`, status, guild, token)
	return storageError(err)
}

func (q *sqliteQueries) GuildReleaseParticipants(ctx context.Context, token string) error {
	_, err := q.exec(ctx, `DELETE FROM guild_creation_participants WHERE token=?`, token)
	return storageError(err)
}

func (q *sqliteQueries) GuildInsert(ctx context.Context, g Guild) (int64, error) {
	res, err := q.exec(ctx, `INSERT INTO guilds(name,introduction,leader_id,source_checksum,create_gold,created_at) VALUES(?,?,?,?,?,?)`,
		g.Name, g.Introduction, g.LeaderID, g.SourceChecksum, g.CreateGold, g.CreatedAt)
	if err != nil {
		return 0, storageError(err)
	}
	return res.LastInsertId()
}

func (q *sqliteQueries) GuildAddMember(ctx context.Context, guild, character, now int64) error {
	_, err := q.exec(ctx, `INSERT INTO guild_members(character_id,guild_id,joined_at) VALUES(?,?,?)`, character, guild, now)
	return storageError(err)
}

func (q *sqliteQueries) GuildExpireRequests(ctx context.Context, now int64) error {
	_, err := q.exec(ctx, `UPDATE guild_creation_requests SET status='cancelled' WHERE status IN ('pending','approved') AND expires_at<=?`, now)
	if err != nil {
		return storageError(err)
	}
	_, err = q.exec(ctx, `DELETE FROM guild_creation_participants WHERE token IN
 (SELECT token FROM guild_creation_requests WHERE status IN ('rejected','cancelled','created'))`)
	return storageError(err)
}

func (q *sqliteQueries) GuildSessionRequests(ctx context.Context, character int64, session string) ([]GuildCreationRequest, error) {
	return q.guildSessionRequests(ctx, character, session, false)
}

func (q *sqliteQueries) GuildOtherSessionRequests(ctx context.Context, character int64, session string) ([]GuildCreationRequest, error) {
	return q.guildSessionRequests(ctx, character, session, true)
}

func (q *sqliteQueries) guildSessionRequests(ctx context.Context, character int64, session string, other bool) ([]GuildCreationRequest, error) {
	query := `SELECT ` + guildRequestColumns + ` FROM guild_creation_requests
 WHERE status IN ('pending','approved') AND ((founder_id=? AND founder_session=?) OR (approver_id=? AND approver_session=?))`
	if other {
		query = `SELECT ` + guildRequestColumns + ` FROM guild_creation_requests
 WHERE status IN ('pending','approved') AND ((founder_id=? AND founder_session<>?) OR (approver_id=? AND approver_session<>?))`
	}
	rows, err := q.friendQueryRows(ctx, query,
		character, session, character, session)
	if err != nil {
		return nil, storageError(err)
	}
	defer rows.Close()
	var out []GuildCreationRequest
	for rows.Next() {
		r, err := scanGuildRequest(rows.Scan)
		if err != nil {
			return nil, err
		}
		out = append(out, r)
	}
	return out, storageError(rows.Err())
}
