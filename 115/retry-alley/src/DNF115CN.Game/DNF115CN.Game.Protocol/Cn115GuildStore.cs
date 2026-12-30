using System;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.IO;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 公会仓储由宿主绑定到主数据库。参数化 SQL 和条件更新共同维护成员及资源一致性。
/// </summary>
public sealed class Cn115GuildStore(Cn115GuildSchema schema)
{
	// The native guild snapshot reader rejects a raw byte length >= its 0x100-byte capacity.
	public const int MaxIntroductionBytes = 255;

	public Cn115GuildSchema Schema { get; } = schema;

	private static string Now() => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

	// ---------------- 成员 / 公会 ----------------

	public (long GuildId, int Rank, byte[] Memo)? Membership(long characterId)
	{
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText = "SELECT guild_id, rank, memo FROM guild_member WHERE character_id=$c;";
		q.Parameters.AddWithValue("$c", characterId);
		using SqliteDataReader r = q.ExecuteReader();
		if (!r.Read())
		{
			return null;
		}
		return (r.GetInt64(0), r.GetInt32(1), (byte[])r.GetValue(2));
	}

	public long? GuildOf(long characterId) => Membership(characterId)?.GuildId;
    /// <summary>One read-only statement binds the selected account, membership,
    /// wallet, personal balance, base and carried tickets to the same snapshot. No guild_point
    /// value is substituted for personal war points.</summary>
    public Cn115GuildBasePreflight.Resources? ReadBasePreflight(long accountId, long characterId)
    {
        using var connection = Schema.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT m.guild_id,COALESCE(w.gold,0),i.state,m.rank,COALESCE(h.points,0),s.level "
            + "FROM character c JOIN guild_member m ON m.character_id=c.character_id "
            + "LEFT JOIN character_guild_honor h ON h.character_id=c.character_id "
            + "LEFT JOIN guild_base_site s ON s.guild_id=m.guild_id "
            + "LEFT JOIN character_wallet w ON w.character_id=c.character_id "
            + "LEFT JOIN character_item i ON i.character_id=c.character_id AND i.space=0 AND i.item_id=$ticket "
            + "WHERE c.account_id=$account AND c.character_id=$character ORDER BY i.slot,i.instance_id";
        command.Parameters.AddWithValue("$account", accountId);
        command.Parameters.AddWithValue("$character", characterId);
        command.Parameters.AddWithValue("$ticket", PvfGuildBaseCatalog.WarTicketItemId);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        long guildId = reader.GetInt64(0);
        uint gold = checked((uint)reader.GetInt64(1));
        int rank = reader.GetInt32(3), points = reader.GetInt32(4);
        bool built = !reader.IsDBNull(5);
        long tickets = 0;
        do
        {
            if (reader.IsDBNull(2)) continue;
            var state = (byte[])reader.GetValue(2);
            if (state.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(2)) != PvfGuildBaseCatalog.WarTicketItemId)
                throw new InvalidDataException("Malformed carried guild war ticket state");
            tickets = checked(tickets + BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6)));
        } while (reader.Read());
        // A total below the required quantity proves every carried stack is
        // insufficient. A sufficient total cannot authorize native construction.
        return new(guildId, gold, tickets) { Rank=rank, WarPoints=points, Built=built };
    }

	public sealed record MemberSnapshot(long GuildId, byte[] NameBytes, byte[] Introduction,
		string CreatedAt, int Rank);

	/// <summary>One read-only statement joins current membership and profile.
	/// Refreshing neither records a visit nor settles hall/economy state.</summary>
	public MemberSnapshot? ReadMemberSnapshot(long characterId)
	{
		using SqliteConnection c = Schema.OpenReadOnly();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText = "SELECT g.guild_id,g.name_bytes,g.introduction,g.created_at,m.rank FROM guild_member m JOIN guild g ON g.guild_id=m.guild_id WHERE m.character_id=$c;";
		q.Parameters.AddWithValue("$c", characterId);
		using SqliteDataReader r = q.ExecuteReader();
		return r.Read() ? new(r.GetInt64(0), (byte[])r.GetValue(1), (byte[])r.GetValue(2), r.GetString(3), r.GetInt32(4)) : null;
	}

	public long? GuildIdByName(string name)
	{
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText = "SELECT guild_id FROM guild WHERE name=$n;";
		q.Parameters.AddWithValue("$n", name);
		object? v = q.ExecuteScalar();
		return v is null or DBNull ? null : Convert.ToInt64(v, CultureInfo.InvariantCulture);
	}

	public bool NameTaken(string name)
	{
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText = "SELECT EXISTS(SELECT 1 FROM guild WHERE name=$n);";
		q.Parameters.AddWithValue("$n", name);
		return Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture) != 0L;
	}

	/// <summary>Legacy callers provide no authority for join mode or inclination; preserve unknowns.</summary>
	public long CreateGuild(string name, byte[] nameBytes, byte[] introduction, long masterCharacterId) =>
		CreateGuildCore(name, nameBytes, introduction, masterCharacterId, null, null);

	/// <summary>Explicit authority values are committed with the new guild, master and hall.</summary>
	public long CreateGuild(string name, byte[] nameBytes, byte[] introduction, long masterCharacterId,
		int joinMode, uint inclinationMask)
	{
		if (joinMode is not (0 or 1)) throw new ArgumentOutOfRangeException(nameof(joinMode));
		return CreateGuildCore(name, nameBytes, introduction, masterCharacterId, joinMode, inclinationMask);
	}

	private long CreateGuildCore(string name, byte[] nameBytes, byte[] introduction, long masterCharacterId,
		int? joinMode, uint? inclinationMask)
	{
		if (introduction.Length > MaxIntroductionBytes)
		{
			throw new ArgumentOutOfRangeException(nameof(introduction), "Guild introduction exceeds the native client's byte capacity.");
		}
		using SqliteConnection c = Schema.Open();
		using SqliteTransaction tx = c.BeginTransaction();
		long guildId;
		using (SqliteCommand ins = c.CreateCommand())
		{
			ins.Transaction = tx;
			ins.CommandText =
				"INSERT INTO guild(name,name_bytes,introduction,created_at,join_mode,inclination_mask) VALUES($n,$b,$i,$at,$j,$t) RETURNING guild_id;";
			ins.Parameters.AddWithValue("$n", name);
			ins.Parameters.AddWithValue("$b", nameBytes);
			ins.Parameters.AddWithValue("$i", introduction);
			ins.Parameters.AddWithValue("$at", Now());
			ins.Parameters.AddWithValue("$j", joinMode is int mode ? mode : DBNull.Value);
			ins.Parameters.AddWithValue("$t", inclinationMask is uint mask ? (long)mask : DBNull.Value);
			guildId = Convert.ToInt64(ins.ExecuteScalar(), CultureInfo.InvariantCulture);
		}

		using (SqliteCommand master = c.CreateCommand())
		{
			master.Transaction = tx;
			master.CommandText =
				"INSERT INTO guild_member(character_id,guild_id,rank,joined_at,memo) VALUES($c,$g,1,$at,X'');";
			master.Parameters.AddWithValue("$c", masterCharacterId);
			master.Parameters.AddWithValue("$g", guildId);
			master.Parameters.AddWithValue("$at", Now());
			master.ExecuteNonQuery();
		}

		using (SqliteCommand hall = c.CreateCommand())
		{
			hall.Transaction = tx;
			hall.CommandText =
				"INSERT OR IGNORE INTO guild_hall(guild_id,experience,fund,crystal) VALUES($g,0,0,0);" +
				"INSERT OR IGNORE INTO guild_point(guild_id,points) VALUES($g,0);";
			hall.Parameters.AddWithValue("$g", guildId);
			hall.ExecuteNonQuery();
		}

		tx.Commit();
		return guildId;
	}

	public sealed record DetailRow(long GuildId, string Name, byte[] Introduction, string CreatedAt)
	{
		public byte? JoinMode { get; init; }
		public uint? InclinationMask { get; init; }
		public byte[]? PromotionText { get; init; }
		public bool? WebPromotion { get; init; }
	}

	public DetailRow? Detail(long guildId)
	{
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText = "SELECT guild_id,name,introduction,created_at,join_mode,inclination_mask,promotion_text,web_promotion FROM guild WHERE guild_id=$g;";
		q.Parameters.AddWithValue("$g", guildId);
		using SqliteDataReader r = q.ExecuteReader();
		return r.Read() ? new DetailRow(r.GetInt64(0), r.GetString(1), (byte[])r.GetValue(2), r.GetString(3))
		{
			JoinMode = r.IsDBNull(4) ? null : checked((byte)r.GetInt64(4)),
			InclinationMask = r.IsDBNull(5) ? null : checked((uint)r.GetInt64(5)),
			PromotionText = r.IsDBNull(6) ? null : (byte[])r.GetValue(6),
			WebPromotion = r.IsDBNull(7) ? null : r.GetInt64(7) == 1,
		} : null;
	}

#nullable enable annotations
	/// <summary>C737 public metadata and master identity, read in a single transaction. Internal notice is not projected.</summary>
	public sealed record SnapshotInput(long GuildId, string Name, byte[] NameBytes, byte[] Introduction,
		string CreatedAt, byte? JoinMode, uint? InclinationMask, long MemberCount,
		long? MasterCharacterId, long? Experience, string? MasterName = null, byte[]? Promotion = null);
#nullable restore annotations

	/// <summary>One read-only SQLite snapshot for metadata, membership and hall experience.
	/// The name is matched as stored CP936 bytes; this lookup neither grants access nor changes state.</summary>
	public SnapshotInput? ReadSnapshotInput(byte[] nameBytes)
	{
		using SqliteConnection c = Schema.OpenReadOnly();
		using SqliteTransaction tx = c.BeginTransaction(deferred: true);
		using SqliteCommand q = c.CreateCommand();
		q.Transaction = tx;
		q.CommandText = """
SELECT g.guild_id,g.name,g.name_bytes,g.introduction,g.created_at,g.join_mode,g.inclination_mask,
       (SELECT COUNT(*) FROM guild_member m WHERE m.guild_id=g.guild_id),
       (SELECT character_id FROM guild_member m WHERE m.guild_id=g.guild_id AND m.rank=1),
       (SELECT experience FROM guild_hall h WHERE h.guild_id=g.guild_id),
       (SELECT ch.name FROM guild_member m JOIN character ch ON ch.character_id=m.character_id
         WHERE m.guild_id=g.guild_id AND m.rank=1),g.promotion_text
FROM guild g WHERE g.name_bytes=$name
AND (SELECT COUNT(*) FROM guild_member m WHERE m.guild_id=g.guild_id AND m.rank=1)=1;
""";
		q.Parameters.AddWithValue("$name", nameBytes);
		SnapshotInput? input;
		using (SqliteDataReader r = q.ExecuteReader())
		{
			input = r.Read() ? new SnapshotInput(r.GetInt64(0), r.GetString(1), (byte[])r.GetValue(2),
				(byte[])r.GetValue(3), r.GetString(4),
				r.IsDBNull(5) ? null : checked((byte)r.GetInt64(5)),
				r.IsDBNull(6) ? null : checked((uint)r.GetInt64(6)), r.GetInt64(7),
				r.IsDBNull(8) ? null : r.GetInt64(8), r.IsDBNull(9) ? null : r.GetInt64(9),
				r.IsDBNull(10) ? null : r.GetString(10), r.IsDBNull(11) ? null : (byte[])r.GetValue(11)) : null;
		}
		tx.Commit();
		return input;
	}

	/// <summary>No opcode is implied. Only the current guild master may set these authority fields.
	/// The identity check and update share a write transaction, including concurrent master changes.</summary>
	public GuildStatus SetProfile(long actorCharacterId, long guildId, int joinMode, uint inclinationMask)
	{
		if (actorCharacterId <= 0 || guildId <= 0 || joinMode is not (0 or 1)) return GuildStatus.Invalid;
		using SqliteConnection c = Schema.Open();
		using SqliteTransaction tx = c.BeginTransaction();
		using (SqliteCommand actor = c.CreateCommand())
		{
			actor.Transaction = tx;
			actor.CommandText = "SELECT rank FROM guild_member WHERE character_id=$c AND guild_id=$g;";
			actor.Parameters.AddWithValue("$c", actorCharacterId);
			actor.Parameters.AddWithValue("$g", guildId);
			object? rank = actor.ExecuteScalar();
			if (rank is null or DBNull) return GuildStatus.NotInGuild;
			if (Convert.ToInt32(rank, CultureInfo.InvariantCulture) != 1) return GuildStatus.NotMaster;
		}
		using SqliteCommand update = c.CreateCommand();
		update.Transaction = tx;
		update.CommandText = "UPDATE guild SET join_mode=$j,inclination_mask=$t WHERE guild_id=$g;";
		update.Parameters.AddWithValue("$j", joinMode);
		update.Parameters.AddWithValue("$t", (long)inclinationMask);
		update.Parameters.AddWithValue("$g", guildId);
		if (update.ExecuteNonQuery() != 1) return GuildStatus.NotFound;
		tx.Commit();
		return GuildStatus.Ok;
	}

	public sealed record MemberRow(long CharacterId, int Rank, string JoinedAt, byte[] Memo);

	public readonly record struct SettingsIdentity(long AccountId, byte[] SessionDigest,
		ushort Sequence, long SelectionEpoch);
	public readonly record struct SettingsResult(GuildStatus Status, bool Replayed = false)
	{
		public bool Ok => Status == GuildStatus.Ok;
	}

	/// <summary>C732 authority, selected fields and replay receipt share one immediate
	/// SQLite write transaction. No rank mapping is invented for non-master members.
	/// The callback rejects a queued/stale selection before writing and before commit.</summary>
	public SettingsResult SetSettings(long characterId, SettingsIdentity identity,
		Cn115GuildWire.SettingsRequest request, Action ensureCurrentSelection)
	{
		ArgumentNullException.ThrowIfNull(ensureCurrentSelection);
		if (characterId <= 0 || identity.AccountId <= 0 || identity.SelectionEpoch < 0
			|| identity.SessionDigest is not { Length: 32 }
			|| request.PromotionText is null || request.PromotionText.Length > Cn115GuildWire.SettingsRequest.MaxPromotionBytes)
			return new(GuildStatus.Invalid);
		// Take private copies before entering SQLite; neither a caller nor an async
		// buffer owner can alter the compared request while the write lock is pending.
		byte[] sessionDigest = (byte[])identity.SessionDigest.Clone();
		request = request with { PromotionText = (byte[])request.PromotionText.Clone() };
		if (!request.Validate(out _, out _)) return new(GuildStatus.Invalid);
		byte[] requestBytes = request.Encode();
		using SqliteConnection c = Schema.Open();
		using SqliteTransaction tx = c.BeginTransaction(deferred: false);
		ensureCurrentSelection();
		long guildId;
		using (SqliteCommand actor = c.CreateCommand())
		{
			actor.Transaction = tx;
			actor.CommandText = "SELECT guild_id,rank FROM guild_member WHERE character_id=$c;";
			actor.Parameters.AddWithValue("$c", characterId);
			using SqliteDataReader reader = actor.ExecuteReader();
			if (!reader.Read()) return new(GuildStatus.NotInGuild);
			guildId = reader.GetInt64(0);
			if (reader.GetInt32(1) != 1) return new(GuildStatus.NotMaster);
		}
		using (SqliteCommand prior = c.CreateCommand())
		{
			prior.Transaction = tx;
			prior.CommandText = "SELECT guild_id,request FROM guild_settings_receipt WHERE account_id=$a AND character_id=$c AND session_digest=$s AND sequence=$q;";
			prior.Parameters.AddWithValue("$a", identity.AccountId);
			prior.Parameters.AddWithValue("$c", characterId);
			prior.Parameters.AddWithValue("$s", sessionDigest);
			prior.Parameters.AddWithValue("$q", (int)identity.Sequence);
			using SqliteDataReader reader = prior.ExecuteReader();
			if (reader.Read())
			{
				ensureCurrentSelection();
				return reader.GetInt64(0) == guildId && ((byte[])reader.GetValue(1)).AsSpan().SequenceEqual(requestBytes)
					? new(GuildStatus.Ok, Replayed: true) : new(GuildStatus.Conflict);
			}
		}
		using (SqliteCommand update = c.CreateCommand())
		{
			update.Transaction = tx;
			update.CommandText = """
UPDATE guild SET
 join_mode=CASE WHEN ($mask & 2)<>0 THEN $join ELSE join_mode END,
 promotion_text=CASE WHEN ($mask & 32)<>0 THEN $promotion ELSE promotion_text END,
 web_promotion=CASE WHEN ($mask & 32)<>0 THEN $web ELSE web_promotion END,
 inclination_mask=CASE WHEN ($mask & 131072)<>0 THEN $inclination ELSE inclination_mask END
WHERE guild_id=$g;
""";
			update.Parameters.AddWithValue("$mask", (long)request.ChangeMask);
			update.Parameters.AddWithValue("$join", (int)request.JoinType);
			update.Parameters.AddWithValue("$promotion", request.PromotionText);
			update.Parameters.AddWithValue("$web", (int)request.WebPromotion);
			update.Parameters.AddWithValue("$inclination", (long)request.InclinationMask);
			update.Parameters.AddWithValue("$g", guildId);
			if (update.ExecuteNonQuery() != 1) return new(GuildStatus.NotFound);
		}
		using (SqliteCommand receipt = c.CreateCommand())
		{
			receipt.Transaction = tx;
			receipt.CommandText = "INSERT INTO guild_settings_receipt(account_id,character_id,session_digest,sequence,selection_epoch,guild_id,request,committed_at) VALUES($a,$c,$s,$q,$e,$g,$r,$at);";
			receipt.Parameters.AddWithValue("$a", identity.AccountId);
			receipt.Parameters.AddWithValue("$c", characterId);
			receipt.Parameters.AddWithValue("$s", sessionDigest);
			receipt.Parameters.AddWithValue("$q", (int)identity.Sequence);
			receipt.Parameters.AddWithValue("$e", identity.SelectionEpoch);
			receipt.Parameters.AddWithValue("$g", guildId);
			receipt.Parameters.AddWithValue("$r", requestBytes);
			receipt.Parameters.AddWithValue("$at", Now());
			receipt.ExecuteNonQuery();
		}
		ensureCurrentSelection();
		tx.Commit();
		return new(GuildStatus.Ok);
	}

	public IReadOnlyList<MemberRow> Members(long guildId)
	{
		List<MemberRow> rows = new List<MemberRow>();
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText =
			"SELECT character_id,rank,joined_at,memo FROM guild_member WHERE guild_id=$g ORDER BY rank,joined_at;";
		q.Parameters.AddWithValue("$g", guildId);
		using SqliteDataReader r = q.ExecuteReader();
		while (r.Read())
		{
			rows.Add(new MemberRow(r.GetInt64(0), r.GetInt32(1), r.GetString(2), (byte[])r.GetValue(3)));
		}
		return rows;
	}

	public sealed record DirectoryRow(long GuildId, string Name, int MemberCount);

	public IReadOnlyList<DirectoryRow> Search(string? nameLike, int offset, int limit) =>
		Search(nameLike, (long)offset, limit);

	public IReadOnlyList<DirectoryRow> Search(string? nameLike, long offset, int limit)
	{
		List<DirectoryRow> rows = new List<DirectoryRow>();
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText = nameLike is null
			? "SELECT g.guild_id,g.name,(SELECT COUNT(*) FROM guild_member m WHERE m.guild_id=g.guild_id) " +
			  "FROM guild g ORDER BY g.guild_id LIMIT $lim OFFSET $off;"
			: "SELECT g.guild_id,g.name,(SELECT COUNT(*) FROM guild_member m WHERE m.guild_id=g.guild_id) " +
			  "FROM guild g WHERE g.name LIKE $like ORDER BY g.guild_id LIMIT $lim OFFSET $off;";
		if (nameLike is not null)
		{
			q.Parameters.AddWithValue("$like", "%" + nameLike + "%");
		}
		q.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 100));
		q.Parameters.AddWithValue("$off", Math.Max(0L, offset));
		using SqliteDataReader r = q.ExecuteReader();
		while (r.Read())
		{
			rows.Add(new DirectoryRow(r.GetInt64(0), r.GetString(1), r.GetInt32(2)));
		}
		return rows;
	}

	public readonly record struct NoticeIdentity(long AccountId, byte[] SessionDigest,
		ushort Sequence, long SelectionEpoch);
	public readonly record struct NoticeResult(GuildStatus Status, byte[]? Current = null, bool Replayed = false)
	{
		public bool Ok => Status == GuildStatus.Ok;
		public long GuildId { get; init; }
	}
	public sealed record NoticeProjection(long GuildId, byte[] Text);

	/// <summary>Read the current notice through membership, not a caller-supplied guild ID.</summary>
	public byte[]? ReadNoticeForMember(long characterId)
		=> ReadNoticeProjectionForMember(characterId)?.Text;

	/// <summary>Membership and current notice are read in one SQLite statement. The
	/// guild ID is needed to keep an online projection inside its committed guild.</summary>
	public NoticeProjection? ReadNoticeProjectionForMember(long characterId)
	{
		using SqliteConnection c = Schema.OpenReadOnly();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText = "SELECT g.guild_id,g.introduction FROM guild g JOIN guild_member m ON m.guild_id=g.guild_id WHERE m.character_id=$c;";
		q.Parameters.AddWithValue("$c", characterId);
		using SqliteDataReader reader = q.ExecuteReader();
		return reader.Read() ? new(reader.GetInt64(0), (byte[])reader.GetValue(1)) : null;
	}

	/// <summary>Master authority, current notice, mutation and receipt use one immediate
	/// transaction. Replays project the current persisted notice, never an old request.</summary>
	public NoticeResult SetNotice(long characterId, NoticeIdentity identity,
		Cn115GuildWire.NoticeRequest request, Action ensureCurrentSelection)
	{
		ArgumentNullException.ThrowIfNull(ensureCurrentSelection);
		if (characterId <= 0 || identity.AccountId <= 0 || identity.SelectionEpoch < 0
			|| identity.SessionDigest is not { Length: 32 } || request.Text is null)
			return new(GuildStatus.Invalid);
		byte[] digest = (byte[])identity.SessionDigest.Clone();
		request = request with { Text = (byte[])request.Text.Clone() };
		if (!request.Validate(out _)) return new(GuildStatus.Invalid);
		byte[] encoded = request.Encode();
		using SqliteConnection c = Schema.Open();
		using SqliteTransaction tx = c.BeginTransaction(deferred: false);
		SqliteCommand Command(string sql) { var cmd = c.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = sql; return cmd; }
		void BindIdentity(SqliteCommand cmd)
		{ cmd.Parameters.AddWithValue("$a", identity.AccountId); cmd.Parameters.AddWithValue("$c", characterId);
		  cmd.Parameters.AddWithValue("$s", digest); cmd.Parameters.AddWithValue("$q", (int)identity.Sequence);
		  cmd.Parameters.AddWithValue("$e", identity.SelectionEpoch); }
		ensureCurrentSelection();
		long guildId; byte[] current;
		using (var actor = Command("SELECT m.guild_id,m.rank,g.introduction FROM guild_member m JOIN guild g ON g.guild_id=m.guild_id WHERE m.character_id=$c;"))
		{
			actor.Parameters.AddWithValue("$c", characterId); using var reader = actor.ExecuteReader();
			if (!reader.Read()) return new(GuildStatus.NotInGuild);
			guildId = reader.GetInt64(0); if (reader.GetInt32(1) != 1) return new(GuildStatus.NotMaster);
			current = (byte[])reader.GetValue(2);
		}
		using (var prior = Command("SELECT guild_id,request FROM guild_notice_receipt WHERE account_id=$a AND character_id=$c AND session_digest=$s AND sequence=$q AND selection_epoch=$e;"))
		{
			BindIdentity(prior); using var reader = prior.ExecuteReader();
			if (reader.Read())
			{
				ensureCurrentSelection();
				return reader.GetInt64(0) == guildId && ((byte[])reader.GetValue(1)).AsSpan().SequenceEqual(encoded)
					? new(GuildStatus.Ok, current, Replayed: true) { GuildId = guildId } : new(GuildStatus.Conflict);
			}
		}
		using (var update = Command("UPDATE guild SET introduction=$t WHERE guild_id=$g;"))
		{
			update.Parameters.AddWithValue("$t", request.Text); update.Parameters.AddWithValue("$g", guildId);
			if (update.ExecuteNonQuery() != 1) return new(GuildStatus.NotFound);
		}
		using (var receipt = Command("INSERT INTO guild_notice_receipt(account_id,character_id,session_digest,sequence,selection_epoch,guild_id,request,committed_at) VALUES($a,$c,$s,$q,$e,$g,$r,$at);"))
		{
			BindIdentity(receipt);
			receipt.Parameters.AddWithValue("$g", guildId); receipt.Parameters.AddWithValue("$r", encoded);
			receipt.Parameters.AddWithValue("$at", Now()); receipt.ExecuteNonQuery();
		}
		ensureCurrentSelection(); tx.Commit();
		return new(GuildStatus.Ok, (byte[])request.Text.Clone()) { GuildId = guildId };
	}

	public bool SetNotice(long guildId, byte[] introduction)
	{
		if (introduction.Length > MaxIntroductionBytes)
		{
			return false;
		}
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText = "UPDATE guild SET introduction=$i WHERE guild_id=$g;";
		q.Parameters.AddWithValue("$i", introduction);
		q.Parameters.AddWithValue("$g", guildId);
		return q.ExecuteNonQuery() == 1;
	}

	public bool SetMemo(long characterId, byte[] memo)
	{
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText = "UPDATE guild_member SET memo=$m WHERE character_id=$c;";
		q.Parameters.AddWithValue("$m", memo);
		q.Parameters.AddWithValue("$c", characterId);
		return q.ExecuteNonQuery() == 1;
	}

	public void Visit(long guildId, long characterId, string day)
	{
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText =
			"INSERT OR IGNORE INTO guild_visit(guild_id,character_id,day,visited_at) VALUES($g,$c,$d,$at);";
		q.Parameters.AddWithValue("$g", guildId);
		q.Parameters.AddWithValue("$c", characterId);
		q.Parameters.AddWithValue("$d", day);
		q.Parameters.AddWithValue("$at", Now());
		q.ExecuteNonQuery();
	}

	// ---------------- 申请 ----------------

	public sealed record ApplicationRow(long CharacterId, string AppliedAt, byte[] Message);

	public bool Apply(long characterId, long guildId, byte[] message)
	{
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		// 一人一申请：已有记录则覆盖（PRIMARY KEY(character_id)），不制造多行
		q.CommandText =
			"INSERT INTO guild_application(character_id,guild_id,message,applied_at) VALUES($c,$g,$m,$at) " +
			"ON CONFLICT(character_id) DO UPDATE SET guild_id=$g,message=$m,applied_at=$at " +
			"WHERE EXISTS(SELECT 1 FROM guild WHERE guild_id=$g);";
		q.Parameters.AddWithValue("$c", characterId);
		q.Parameters.AddWithValue("$g", guildId);
		q.Parameters.AddWithValue("$m", message);
		q.Parameters.AddWithValue("$at", Now());
		try
		{
			return q.ExecuteNonQuery() > 0;
		}
		catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
		{
			// FK：公会已不存在（服务层已先查过，这里是并发删会的兜底）。实测该语句在
			// INSERT 路径上先撞 FOREIGN KEY，不会走到 ON CONFLICT 的 WHERE，所以必须接住。
			return false;
		}
	}

	public IReadOnlyList<ApplicationRow> Applications(long guildId)
	{
		List<ApplicationRow> rows = new List<ApplicationRow>();
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText =
			"SELECT character_id,applied_at,message FROM guild_application WHERE guild_id=$g ORDER BY applied_at;";
		q.Parameters.AddWithValue("$g", guildId);
		using SqliteDataReader r = q.ExecuteReader();
		while (r.Read())
		{
			rows.Add(new ApplicationRow(r.GetInt64(0), r.GetString(1), (byte[])r.GetValue(2)));
		}
		return rows;
	}

	/// <summary>同意：把申请行转成成员（默认 rank=5），同一事务删申请。</summary>
	public bool Approve(long guildId, long characterId)
	{
		using SqliteConnection c = Schema.Open();
		using SqliteTransaction tx = c.BeginTransaction();
		using (SqliteCommand q = c.CreateCommand())
		{
			q.Transaction = tx;
			q.CommandText =
				"INSERT INTO guild_member(character_id,guild_id,rank,joined_at,memo) " +
				"SELECT character_id,guild_id,5,$at,X'' FROM guild_application " +
				" WHERE character_id=$c AND guild_id=$g;";
			q.Parameters.AddWithValue("$c", characterId);
			q.Parameters.AddWithValue("$g", guildId);
			q.Parameters.AddWithValue("$at", Now());
			if (q.ExecuteNonQuery() != 1)
			{
				tx.Rollback();
				return false;
			}
		}

		using (SqliteCommand del = c.CreateCommand())
		{
			del.Transaction = tx;
			del.CommandText = "DELETE FROM guild_application WHERE character_id=$c AND guild_id=$g;";
			del.Parameters.AddWithValue("$c", characterId);
			del.Parameters.AddWithValue("$g", guildId);
			del.ExecuteNonQuery();
		}
		tx.Commit();
		return true;
	}

	public bool Reject(long guildId, long characterId)
	{
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText = "DELETE FROM guild_application WHERE character_id=$c AND guild_id=$g;";
		q.Parameters.AddWithValue("$c", characterId);
		q.Parameters.AddWithValue("$g", guildId);
		return q.ExecuteNonQuery() == 1;
	}

	// ---------------- 退会 ----------------

	/// <summary>退会：删成员（触发器负责转让/解散）+ 记冷却时间戳。必须在同一事务里。</summary>
	public bool Leave(long characterId, long unixNow)
	{
		using SqliteConnection c = Schema.Open();
		using SqliteTransaction tx = c.BeginTransaction();
		using (SqliteCommand q = c.CreateCommand())
		{
			q.Transaction = tx;
			q.CommandText = "DELETE FROM guild_member WHERE character_id=$c;";
			q.Parameters.AddWithValue("$c", characterId);
			if (q.ExecuteNonQuery() != 1)
			{
				tx.Rollback();
				return false;
			}
		}

		using (SqliteCommand cool = c.CreateCommand())
		{
			cool.Transaction = tx;
			cool.CommandText =
				"INSERT INTO guild_leave(character_id,left_at) VALUES($c,$t) " +
				"ON CONFLICT(character_id) DO UPDATE SET left_at=$t;";
			cool.Parameters.AddWithValue("$c", characterId);
			cool.Parameters.AddWithValue("$t", unixNow);
			cool.ExecuteNonQuery();
		}
		tx.Commit();
		return true;
	}

	public long? LeftAt(long characterId)
	{
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText = "SELECT left_at FROM guild_leave WHERE character_id=$c;";
		q.Parameters.AddWithValue("$c", characterId);
		object? v = q.ExecuteScalar();
		return v is null or DBNull ? null : Convert.ToInt64(v, CultureInfo.InvariantCulture);
	}

	// ---------------- 大厅 ----------------

	public sealed record HallRow(long GuildId, long Experience, long Fund, long Crystal);

	public HallRow Hall(long guildId)
	{
		using SqliteConnection c = Schema.Open();
		using (SqliteCommand seed = c.CreateCommand())
		{
			seed.CommandText = "INSERT OR IGNORE INTO guild_hall(guild_id,experience,fund,crystal) VALUES($g,0,0,0);";
			seed.Parameters.AddWithValue("$g", guildId);
			seed.ExecuteNonQuery();
		}
		using SqliteCommand q = c.CreateCommand();
		q.CommandText = "SELECT guild_id,experience,fund,crystal FROM guild_hall WHERE guild_id=$g;";
		q.Parameters.AddWithValue("$g", guildId);
		using SqliteDataReader r = q.ExecuteReader();
		r.Read();
		return new HallRow(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3));
	}

	/// <summary>扣大厅资源（乐观）：行数 0 = 余额已变，调用方须返回"资源已变化"。</summary>
	public bool SpendHall(long guildId, long fund, long crystal)
	{
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText =
			"UPDATE guild_hall SET fund=fund-$f, crystal=crystal-$k " +
			" WHERE guild_id=$g AND fund>=$f AND crystal>=$k;";
		q.Parameters.AddWithValue("$f", fund);
		q.Parameters.AddWithValue("$k", crystal);
		q.Parameters.AddWithValue("$g", guildId);
		return q.ExecuteNonQuery() == 1;
	}

	public bool GrantHall(long guildId, long experience, long fund, long crystal, long maxCrystal)
	{
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText =
			"UPDATE guild_hall SET experience=experience+$e, fund=fund+$f, crystal=MIN($kx, crystal+$k) " +
			" WHERE guild_id=$g AND fund+$f <= 4294967295 AND (crystal+$k) <= $kx;";
		q.Parameters.AddWithValue("$e", experience);
		q.Parameters.AddWithValue("$f", fund);
		q.Parameters.AddWithValue("$k", crystal);
		q.Parameters.AddWithValue("$kx", maxCrystal);
		q.Parameters.AddWithValue("$g", guildId);
		return q.ExecuteNonQuery() == 1;
	}

	public sealed record NpcRow(long NpcId, int Level, long UpgradeEnd, long ContractEnd);

	public IReadOnlyList<NpcRow> Npcs(long guildId)
	{
		List<NpcRow> rows = new List<NpcRow>();
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText = "SELECT npc_id,level,upgrade_end,contract_end FROM guild_npc WHERE guild_id=$g ORDER BY npc_id;";
		q.Parameters.AddWithValue("$g", guildId);
		using SqliteDataReader r = q.ExecuteReader();
		while (r.Read())
		{
			rows.Add(new NpcRow(r.GetInt64(0), r.GetInt32(1), r.GetInt64(2), r.GetInt64(3)));
		}
		return rows;
	}

	public sealed record HallProjection(long GuildId, NpcRow Npc);

	/// <summary>Membership and NPC state share one read-only SQLite snapshot. A
	/// caller never authorizes a projection from an earlier membership lookup.</summary>
	public HallProjection? ReadHallProjectionForMember(long characterId, long npcId)
	{
		using var c = Schema.OpenReadOnly();
		using var q = c.CreateCommand();
		q.CommandText = "SELECT m.guild_id,n.npc_id,n.level,n.upgrade_end,n.contract_end "
			+ "FROM guild_member m JOIN guild_npc n ON n.guild_id=m.guild_id "
			+ "WHERE m.character_id=$c AND n.npc_id=$n;";
		q.Parameters.AddWithValue("$c", characterId);
		q.Parameters.AddWithValue("$n", npcId);
		using var r = q.ExecuteReader();
		return r.Read() ? new(r.GetInt64(0), new(r.GetInt64(1), r.GetInt32(2), r.GetInt64(3), r.GetInt64(4))) : null;
	}

	/// <summary>Enumerates existing NPC rows in the committed guild for post-commit
	/// recovery. One transaction can settle multiple NPCs; retries recover all current
	/// rows, and each recipient is independently checked at projection time.</summary>
	public IReadOnlyList<long> ReadHallNpcIds(long guildId)
	{
		using var c = Schema.OpenReadOnly();
		using var q = c.CreateCommand();
		q.CommandText = "SELECT n.npc_id FROM guild_npc n "
			+ "WHERE n.guild_id=$g ORDER BY n.npc_id;";
		q.Parameters.AddWithValue("$g", guildId);
		using var r = q.ExecuteReader();
		var ids = new List<long>();
		while (r.Read()) ids.Add(r.GetInt64(0));
		return ids;
	}

	public NpcRow? Npc(long guildId, long npcId)
	{
		foreach (NpcRow row in Npcs(guildId))
		{
			if (row.NpcId == npcId)
			{
				return row;
			}
		}
		return null;
	}

	/// <summary>开始升级：只有"无在途升级"才允许写 upgrade_end。</summary>
	public bool BeginUpgrade(long guildId, long npcId, long upgradeEnd, int expectedLevel)
	{
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText =
			"INSERT INTO guild_npc(guild_id,npc_id,level,upgrade_end,contract_end) VALUES($g,$n,$lv,$end,0) " +
			"ON CONFLICT(guild_id,npc_id) DO UPDATE SET upgrade_end=$end " +
			" WHERE guild_npc.upgrade_end=0 AND guild_npc.level=$lv;";
		q.Parameters.AddWithValue("$g", guildId);
		q.Parameters.AddWithValue("$n", npcId);
		q.Parameters.AddWithValue("$lv", expectedLevel);
		q.Parameters.AddWithValue("$end", upgradeEnd);
		return q.ExecuteNonQuery() == 1;
	}

	/// <summary>完成升级：等级 +1 且清 upgrade_end。行数 0 = 没有在途升级。</summary>
	public bool FinishUpgrade(long guildId, long npcId, long nowUnix)
	{
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText =
			"UPDATE guild_npc SET level=level+1, upgrade_end=0 " +
			" WHERE guild_id=$g AND npc_id=$n AND upgrade_end<>0 AND upgrade_end<=$now;";
		q.Parameters.AddWithValue("$g", guildId);
		q.Parameters.AddWithValue("$n", npcId);
		q.Parameters.AddWithValue("$now", nowUnix);
		return q.ExecuteNonQuery() == 1;
	}

	/// <summary>Settle persisted deadlines once before serving a hall interaction; contract expiry is unchanged.</summary>
	public int FinishDueUpgrades(long guildId, long nowUnix)
	{
		if (nowUnix < 0 || nowUnix > uint.MaxValue) return 0;
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText = "UPDATE guild_npc SET level=level+1, upgrade_end=0 WHERE guild_id=$g AND upgrade_end>0 AND upgrade_end<=$now;";
		q.Parameters.AddWithValue("$g", guildId);
		q.Parameters.AddWithValue("$now", nowUnix);
		return q.ExecuteNonQuery();
	}

	/// <summary>GM 强制完成（finish-upgrade 路由）：不看 upgrade_end 是否到点，只要求"有在途"。</summary>
	public bool ForceFinishUpgrade(long guildId, long npcId)
	{
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText =
			"UPDATE guild_npc SET level=level+1, upgrade_end=0 " +
			" WHERE guild_id=$g AND npc_id=$n AND upgrade_end<>0;";
		q.Parameters.AddWithValue("$g", guildId);
		q.Parameters.AddWithValue("$n", npcId);
		return q.ExecuteNonQuery() == 1;
	}

	/// <summary>买契约：累计不得超过上限，条件写在 UPDATE 里（不能"先 MIN 再比较"，那样条件恒真）。</summary>
	public bool BuyContract(long guildId, long npcId, long addSeconds, long maxUnix, long nowUnix)
	{
		using SqliteConnection c = Schema.Open();
		using SqliteCommand q = c.CreateCommand();
		q.CommandText =
			"INSERT INTO guild_npc(guild_id,npc_id,level,upgrade_end,contract_end) VALUES($g,$n,1,0,$end) " +
			"ON CONFLICT(guild_id,npc_id) DO UPDATE SET contract_end=" +
			"  MAX(guild_npc.contract_end,$now) + $add " +
			" WHERE MAX(guild_npc.contract_end,$now) + $add <= $mx;";
		q.Parameters.AddWithValue("$g", guildId);
		q.Parameters.AddWithValue("$n", npcId);
		q.Parameters.AddWithValue("$add", addSeconds);
		q.Parameters.AddWithValue("$mx", maxUnix);
		q.Parameters.AddWithValue("$now", nowUnix);
		q.Parameters.AddWithValue("$end", Math.Min(maxUnix, nowUnix + addSeconds));
		return q.ExecuteNonQuery() == 1;
	}

	public readonly record struct HallIdentity(long AccountId, byte[] SessionDigest, ushort Sequence, long SelectionEpoch);
	public sealed record HallPlan(GuildStatus Status, long GuildId, long NowUnix)
	{
		public NpcRow? BeforeNpc { get; init; }
		public long Experience { get; init; }
		public int EffectiveLevel { get; init; }
		public long FundCost { get; init; }
		public long CrystalCost { get; init; }
		public long UpgradeEnd { get; init; }
		public long AddSeconds { get; init; }
		public long Maximum { get; init; }
	}
	public readonly record struct HallResult(GuildStatus Status, long GuildId = 0, NpcRow? Npc = null, bool Replayed = false)
	{
		public bool Ok => Status == GuildStatus.Ok;
	}

	/// <summary>C1763 commits current master authority, quoted state, resource debit,
	/// NPC transition and replay identity atomically. Legacy administrator APIs below
	/// intentionally retain their signatures; client requests use only this entry.</summary>
	public HallResult ExecuteHallAtomic(long characterId, HallIdentity identity,
		Cn115GuildWire.HallRequest request, byte[] requestBody, HallPlan plan, Action ensureCurrentSelection)
		=> ExecuteHallAtomic(characterId, identity, request, requestBody, plan, ensureCurrentSelection, null);

	public HallResult ExecuteHallAtomic(long characterId, HallIdentity identity,
		Cn115GuildWire.HallRequest request, byte[] requestBody, HallPlan plan, Action ensureCurrentSelection,
		Func<long>? currentUnixTime)
	{
		ArgumentNullException.ThrowIfNull(ensureCurrentSelection);
		if (characterId <= 0 || identity.AccountId <= 0 || identity.SelectionEpoch < 0
			|| identity.SessionDigest is not { Length: 32 } || request.Extra is not { Length: 48 }
			|| request.Action is not (Cn115GuildWire.HallRequest.ActionUpgrade or Cn115GuildWire.HallRequest.ActionContract))
			return new(GuildStatus.Invalid);
		byte[] digest = (byte[])identity.SessionDigest.Clone();
		request = request with { Extra = (byte[])request.Extra.Clone() };
		if (requestBody is not { Length: 57 or 64 } || !requestBody.AsSpan(0, 57).SequenceEqual(request.Encode())) return new(GuildStatus.Invalid);
		byte[] requestBytes = (byte[])requestBody.Clone();
		using SqliteConnection c = Schema.Open();
		using SqliteTransaction tx = c.BeginTransaction(deferred: false);
		ensureCurrentSelection();
		// Quote time can precede a blocking SQLite writer wait. Calendar settlement
		// and newly purchased durations must use the current lock-acquired time.
		long now = currentUnixTime?.Invoke() ?? plan.NowUnix;
		if (currentUnixTime is not null) ensureCurrentSelection();
		if (now < 0 || now > uint.MaxValue) return new(GuildStatus.Invalid);
		GuildStatus authority = Authority(out long guildId);
		if (authority != GuildStatus.Ok) return new(authority);
		using (SqliteCommand prior = Command("SELECT guild_id,request FROM guild_hall_receipt WHERE account_id=$a AND character_id=$c AND session_digest=$s AND sequence=$q;"))
		{
			BindIdentity(prior);
			using var reader = prior.ExecuteReader();
			if (reader.Read())
			{
				if (reader.GetInt64(0) != guildId || !((byte[])reader.GetValue(1)).AsSpan().SequenceEqual(requestBytes)) return new(GuildStatus.Conflict);
				reader.Close();
				CompleteDue();
				var latest = ReadNpc();
				ensureCurrentSelection();
				if (Authority(out long finalGuild) != GuildStatus.Ok || finalGuild != guildId) return new(GuildStatus.Conflict);
				tx.Commit();
				return new(GuildStatus.Ok, guildId, latest, Replayed: true);
			}
		}
		if (guildId != plan.GuildId) return new(GuildStatus.Conflict);
		if (plan.Status != GuildStatus.Ok) return new(plan.Status);
		if (plan.NowUnix < 0 || plan.NowUnix > uint.MaxValue) return new(GuildStatus.Invalid);
		if (request.Action == Cn115GuildWire.HallRequest.ActionUpgrade)
		{
			long duration = plan.UpgradeEnd - plan.NowUnix;
			if (plan.UpgradeEnd <= plan.NowUnix || plan.UpgradeEnd > uint.MaxValue
				|| duration > uint.MaxValue - now) return new(GuildStatus.Invalid);
			plan = plan with { NowUnix = now, UpgradeEnd = now + duration };
		}
		else
		{
			long window = plan.Maximum - plan.NowUnix;
			if (plan.Maximum < plan.NowUnix || plan.Maximum > uint.MaxValue
				|| window > uint.MaxValue - now) return new(GuildStatus.Invalid);
			plan = plan with { NowUnix = now, Maximum = now + window };
		}
		NpcRow? before = ReadNpc();
		if (before != plan.BeforeNpc) return new(GuildStatus.Conflict);
		using (var experience = Command("SELECT experience FROM guild_hall WHERE guild_id=$g;"))
		{
			experience.Parameters.AddWithValue("$g", guildId);
			if (experience.ExecuteScalar() is not long actual || actual != plan.Experience) return new(GuildStatus.Conflict);
		}
		if (plan.NowUnix < 0 || plan.NowUnix > uint.MaxValue || plan.EffectiveLevel < 1 || plan.FundCost < 0 || plan.CrystalCost < 0)
			return new(GuildStatus.Invalid);
		CompleteDue();
		int effectiveLevel = ReadNpc()?.Level ?? 1;
		if (effectiveLevel != plan.EffectiveLevel) return new(GuildStatus.Conflict);
		using (var debit = Command("UPDATE guild_hall SET fund=fund-$f,crystal=crystal-$k WHERE guild_id=$g AND fund>=$f AND crystal>=$k;"))
		{
			debit.Parameters.AddWithValue("$g", guildId); debit.Parameters.AddWithValue("$f", plan.FundCost); debit.Parameters.AddWithValue("$k", plan.CrystalCost);
			if (debit.ExecuteNonQuery() != 1) return new(GuildStatus.Conflict);
		}
		if (request.Action == Cn115GuildWire.HallRequest.ActionUpgrade)
		{
			if (plan.UpgradeEnd <= plan.NowUnix || plan.UpgradeEnd > uint.MaxValue) return new(GuildStatus.Invalid);
			using var npc = Command("INSERT INTO guild_npc(guild_id,npc_id,level,upgrade_end,contract_end) VALUES($g,$n,$lv,$end,0) ON CONFLICT(guild_id,npc_id) DO UPDATE SET upgrade_end=$end WHERE guild_npc.upgrade_end=0 AND guild_npc.level=$lv;");
			npc.Parameters.AddWithValue("$g", guildId); npc.Parameters.AddWithValue("$n", request.NpcId); npc.Parameters.AddWithValue("$lv", effectiveLevel); npc.Parameters.AddWithValue("$end", plan.UpgradeEnd);
			if (npc.ExecuteNonQuery() != 1) return new(GuildStatus.Conflict);
		}
		else
		{
			if (plan.AddSeconds <= 0 || plan.Maximum > uint.MaxValue || plan.Maximum < plan.NowUnix || plan.AddSeconds > plan.Maximum - plan.NowUnix) return new(GuildStatus.Capacity);
			using var npc = Command("INSERT INTO guild_npc(guild_id,npc_id,level,upgrade_end,contract_end) VALUES($g,$n,1,0,$end) ON CONFLICT(guild_id,npc_id) DO UPDATE SET contract_end=MAX(guild_npc.contract_end,$now)+$add WHERE guild_npc.level=$lv AND MAX(guild_npc.contract_end,$now)<=$mx-$add;");
			npc.Parameters.AddWithValue("$g", guildId); npc.Parameters.AddWithValue("$n", request.NpcId); npc.Parameters.AddWithValue("$end", plan.NowUnix + plan.AddSeconds);
			npc.Parameters.AddWithValue("$now", plan.NowUnix); npc.Parameters.AddWithValue("$add", plan.AddSeconds); npc.Parameters.AddWithValue("$mx", plan.Maximum); npc.Parameters.AddWithValue("$lv", effectiveLevel);
			if (npc.ExecuteNonQuery() != 1) return new(GuildStatus.Capacity);
		}
		using (var receipt = Command("INSERT INTO guild_hall_receipt(account_id,character_id,session_digest,sequence,selection_epoch,guild_id,request,committed_at) VALUES($a,$c,$s,$q,$e,$g,$r,$at);"))
		{
			BindIdentity(receipt); receipt.Parameters.AddWithValue("$e", identity.SelectionEpoch); receipt.Parameters.AddWithValue("$g", guildId); receipt.Parameters.AddWithValue("$r", requestBytes); receipt.Parameters.AddWithValue("$at", Now()); receipt.ExecuteNonQuery();
		}
		var committed = ReadNpc();
		ensureCurrentSelection();
		if (Authority(out long final) != GuildStatus.Ok || final != guildId) return new(GuildStatus.Conflict);
		tx.Commit();
		return new(GuildStatus.Ok, guildId, committed);

		SqliteCommand Command(string sql) { var q = c.CreateCommand(); q.Transaction = tx; q.CommandText = sql; return q; }
		void BindIdentity(SqliteCommand q) { q.Parameters.AddWithValue("$a", identity.AccountId); q.Parameters.AddWithValue("$c", characterId); q.Parameters.AddWithValue("$s", digest); q.Parameters.AddWithValue("$q", (int)identity.Sequence); }
		GuildStatus Authority(out long currentGuild)
		{
			currentGuild = 0; using var q = Command("SELECT guild_id,rank FROM guild_member WHERE character_id=$c;"); q.Parameters.AddWithValue("$c", characterId); using var r = q.ExecuteReader();
			if (!r.Read()) return GuildStatus.NotInGuild; currentGuild = r.GetInt64(0); return r.GetInt32(1) == 1 ? GuildStatus.Ok : GuildStatus.NotMaster;
		}
		NpcRow? ReadNpc()
		{
			using var q = Command("SELECT level,upgrade_end,contract_end FROM guild_npc WHERE guild_id=$g AND npc_id=$n;"); q.Parameters.AddWithValue("$g", guildId); q.Parameters.AddWithValue("$n", request.NpcId); using var r = q.ExecuteReader();
			return r.Read() ? new NpcRow(request.NpcId, r.GetInt32(0), r.GetInt64(1), r.GetInt64(2)) : null;
		}
		void CompleteDue()
		{
			using var q = Command("UPDATE guild_npc SET level=level+1,upgrade_end=0 WHERE guild_id=$g AND upgrade_end>0 AND upgrade_end<=$now;"); q.Parameters.AddWithValue("$g", guildId); q.Parameters.AddWithValue("$now", now); q.ExecuteNonQuery();
		}
	}

    // One SQLite transaction owns both debit and NPC state; failed state guards roll back debit.
    public GuildStatus StartUpgradeAtomic(long guildId, long npcId, long fund, long crystal, long upgradeEnd, int expectedLevel)
    {
        if (fund < 0 || crystal < 0 || upgradeEnd <= 0 || expectedLevel < 1) return GuildStatus.Invalid;
        using SqliteConnection c = Schema.Open();
        using SqliteTransaction tx = c.BeginTransaction();
        using SqliteCommand debit = c.CreateCommand();
        debit.Transaction = tx;
        debit.CommandText = "UPDATE guild_hall SET fund=fund-$f, crystal=crystal-$k WHERE guild_id=$g AND fund>=$f AND crystal>=$k;";
        debit.Parameters.AddWithValue("$g", guildId);
        debit.Parameters.AddWithValue("$f", fund);
        debit.Parameters.AddWithValue("$k", crystal);
        if (debit.ExecuteNonQuery() != 1) { tx.Rollback(); return GuildStatus.Conflict; }
        using SqliteCommand npc = c.CreateCommand();
        npc.Transaction = tx;
        npc.CommandText = "INSERT INTO guild_npc(guild_id,npc_id,level,upgrade_end,contract_end) VALUES($g,$n,$lv,$end,0) ON CONFLICT(guild_id,npc_id) DO UPDATE SET upgrade_end=$end WHERE guild_npc.upgrade_end=0 AND guild_npc.level=$lv;";
        npc.Parameters.AddWithValue("$g", guildId);
        npc.Parameters.AddWithValue("$n", npcId);
        npc.Parameters.AddWithValue("$lv", expectedLevel);
        npc.Parameters.AddWithValue("$end", upgradeEnd);
        if (npc.ExecuteNonQuery() != 1) { tx.Rollback(); return GuildStatus.Conflict; }
        tx.Commit();
        return GuildStatus.Ok;
    }

    public GuildStatus BuyContractAtomic(long guildId, long npcId, long fund, long addSeconds, long maxUnix, long nowUnix, int? expectedLevel = null)
    {
        if (fund < 0 || nowUnix < 0 || addSeconds <= 0) return GuildStatus.Invalid;
        // Subtraction avoids overflow and rejects first-purchase truncation rather than charging full price.
        if (maxUnix < nowUnix || addSeconds > maxUnix - nowUnix) return GuildStatus.Capacity;
        using SqliteConnection c = Schema.Open();
        using SqliteTransaction tx = c.BeginTransaction();
        if (expectedLevel is int level)
        {
            using SqliteCommand current = c.CreateCommand();
            current.Transaction = tx;
            current.CommandText = "SELECT level FROM guild_npc WHERE guild_id=$g AND npc_id=$n;";
            current.Parameters.AddWithValue("$g", guildId);
            current.Parameters.AddWithValue("$n", npcId);
            int actual = Convert.ToInt32(current.ExecuteScalar() ?? 1);
            if (actual != level) { tx.Rollback(); return GuildStatus.Conflict; }
        }
        using SqliteCommand debit = c.CreateCommand();
        debit.Transaction = tx;
        debit.CommandText = "UPDATE guild_hall SET fund=fund-$f WHERE guild_id=$g AND fund>=$f;";
        debit.Parameters.AddWithValue("$g", guildId);
        debit.Parameters.AddWithValue("$f", fund);
        if (debit.ExecuteNonQuery() != 1) { tx.Rollback(); return GuildStatus.Conflict; }
        using SqliteCommand npc = c.CreateCommand();
        npc.Transaction = tx;
        npc.CommandText = "INSERT INTO guild_npc(guild_id,npc_id,level,upgrade_end,contract_end) VALUES($g,$n,1,0,$end) ON CONFLICT(guild_id,npc_id) DO UPDATE SET contract_end=MAX(guild_npc.contract_end,$now)+$add WHERE MAX(guild_npc.contract_end,$now)<=$mx-$add;";
        npc.Parameters.AddWithValue("$g", guildId);
        npc.Parameters.AddWithValue("$n", npcId);
        npc.Parameters.AddWithValue("$end", nowUnix + addSeconds);
        npc.Parameters.AddWithValue("$add", addSeconds);
        npc.Parameters.AddWithValue("$now", nowUnix);
        npc.Parameters.AddWithValue("$mx", maxUnix);
        if (npc.ExecuteNonQuery() != 1) { tx.Rollback(); return GuildStatus.Capacity; }
        tx.Commit();
        return GuildStatus.Ok;
    }
}
