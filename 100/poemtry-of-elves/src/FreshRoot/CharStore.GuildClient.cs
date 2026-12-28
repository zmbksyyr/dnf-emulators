using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace FreshRoot;

public sealed class GuildOpException : Exception
{
    public ushort Code { get; }
    public bool Announce { get; }
    public GuildOpException(string message, ushort code = 0, bool announce = false) : base(message)
    {
        Code = code;
        Announce = announce;
    }
}

public sealed record GuildCreateResult(CharRow Row, Guild Guild);
public sealed record GuildApplyResult(CharRow Row, Guild Guild, bool Joined);
public sealed record GuildApplicantInfo(int Id, string Name, byte Job, byte Grow, byte Level, string Message, long Created);
public sealed record GuildCargoResult(CharRow Row, Guild Guild, ushort DestinationSlot);
public sealed record GuildMemberPageRow(int Id, string Name, string Memo, int Job, int Grow, int Level, byte Grade);
public sealed record GuildGrowthResult(CharRow Row, Guild Guild, bool CargoChanged, bool PersonalChanged);
public sealed record GuildServicesResult(CharRow Row, Guild Guild);

public sealed partial class CharStore
{
    private static readonly Encoding GuildEncoding = CreateGuildEncoding();
    private static Encoding CreateGuildEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public static bool IsValidGuildName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.Any(c => char.IsControl(c) || c == '\uFFFD')) return false;
        try { return GuildEncoding.GetByteCount(name) is > 0 and <= 14; }
        catch (EncoderFallbackException) { return false; }
    }

    public static string MasterNameOf(Guild g)
    {
        if (g.Members.TryGetValue(g.Master, out var m)) return m.Name;
        return "";
    }

    private (CharRow Row, T Value) GuildMutate<T>(CharRow actor, Func<GuildBook, Guild?, (CharRow Row, T Value)> mutate, Func<T,int>? walletCredit=null)
    {
        lock (_gate)
        {
            if (!_startedOnPostgres)
            {
                var localBook = ReadGuildBook();
                NormalizeGuildRanks(localBook);
                AdvanceScores(localBook,DateTimeOffset.UtcNow);
                var memberGuild = localBook.Guilds.SingleOrDefault(g => g.Members.ContainsKey(actor.Id));
                var result = mutate(localBook, memberGuild);
                int credit=walletCredit?.Invoke(result.Value)??0;
                if(credit==0) SaveGuildFile(actor,result.Row,localBook);
                else
                {
                    bool had=_file.AccountCera.TryGetValue(actor.AccountId,out int old);
                    if(credit<0 || old<0 || old>int.MaxValue-credit)throw new GuildOpException("点券余额超限");
                    _file.AccountCera[actor.AccountId]=old+credit;
                    try { SaveGuildFile(actor,result.Row,localBook); }
                    catch
                    {
                        if(had)_file.AccountCera[actor.AccountId]=old;
                        else _file.AccountCera.Remove(actor.AccountId);
                        throw;
                    }
                }
                return result;
            }
            using var conn = new NpgsqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();
            GuildBook book;
            using (var init = new NpgsqlCommand("CREATE TABLE IF NOT EXISTS fresh_guilds (world int PRIMARY KEY, registry text NOT NULL); INSERT INTO fresh_guilds VALUES(1,'{}') ON CONFLICT DO NOTHING;", conn, tx))
            {
                init.ExecuteNonQuery();
                init.CommandText = "SELECT registry FROM fresh_guilds WHERE world=1 FOR UPDATE";
                book = JsonSerializer.Deserialize<GuildBook>((string)init.ExecuteScalar()!) ?? new GuildBook();
                NormalizeGuildRanks(book);
                AdvanceScores(book,DateTimeOffset.UtcNow);
            }
            var own = book.Guilds.SingleOrDefault(g => g.Members.ContainsKey(actor.Id));
            if (own != null) GuildRewardRules.SettleGuildTimers(own, DateTimeOffset.UtcNow);
            var (updated, value) = mutate(book, own);
            int gain=walletCredit?.Invoke(value)??0;
            if(gain!=0)
            {
                using var wallet=new NpgsqlCommand("UPDATE accounts SET cera=cera+@gain WHERE id=@account AND cera BETWEEN 0 AND @cap",conn,tx);
                wallet.Parameters.AddWithValue("gain",gain);
                wallet.Parameters.AddWithValue("account",actor.AccountId);
                wallet.Parameters.AddWithValue("cap",int.MaxValue-Math.Max(0,gain));
                if(gain<0 || wallet.ExecuteNonQuery()!=1)throw new GuildOpException("点券入账失败");
            }
            if (updated.StateJson != actor.StateJson)
            {
                using var cmd = new NpgsqlCommand("UPDATE characters SET state_json=@state, revision=revision+1 WHERE id=@id AND account_id=@account AND state_json=@old", conn, tx);
                cmd.Parameters.AddWithValue("state", updated.StateJson);
                cmd.Parameters.AddWithValue("id", actor.Id);
                cmd.Parameters.AddWithValue("account", actor.AccountId);
                cmd.Parameters.AddWithValue("old", actor.StateJson);
                if (cmd.ExecuteNonQuery() != 1) throw new GuildOpException("角色数据已变化，请重试");
            }
            using (var save = new NpgsqlCommand("UPDATE fresh_guilds SET registry=@book WHERE world=1", conn, tx))
            {
                save.Parameters.AddWithValue("book", JsonSerializer.Serialize(book));
                if (save.ExecuteNonQuery() != 1) throw new GuildOpException("公会数据保存失败");
            }
            tx.Commit();
            return (updated, value);
        }
    }

    private static Guild RequireGuild(Guild? own, string message = "当前角色尚未加入公会") => own ?? throw new GuildOpException(message);

    public GuildCreateResult CreateGuildClient(CharRow actor, string name, string notice)
    {
        if (!IsValidGuildName(name)) throw new GuildOpException("公会名称不符合要求");
        if (notice.Length > 80 || notice.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))) throw new GuildOpException("公会介绍不符合要求");
        int gold = GetGold(actor);
        if (gold < 300000) throw new GuildOpException("金币不足，创建公会需要300000金币");
        int now = (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var (row, guild) = GuildMutate(actor, (book, own) =>
        {
            if (own != null) throw new GuildOpException("当前角色已经加入公会");
            if (book.Guilds.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))) throw new GuildOpException("公会名称已被使用");
            var g = new Guild
            {
                Id = book.Next++, Name = name, Master = actor.Id, Mark = 1, CreatedAt = now,
                Notice = notice ?? "", Introduction = notice ?? "", MemberCapacity = 300, CargoCapacity = 8,
            };
            book.Guilds.Add(g);
            g.Members[actor.Id] = new Guild.Member(actor.Name) { Grade = 1 };
            var next = actor with { StateJson = WithGold(actor.StateJson, gold - 300000) };
            return (next, g);
        });
        return new GuildCreateResult(row, guild);
    }

    public GuildApplyResult ApplyGuild(CharRow actor, string guildName, string message)
    {
        if (message.Length > 80 || GuildEncoding.GetByteCount(message) >= 160 || message.Any(char.IsControl)) throw new GuildOpException("申请留言不符合要求");
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var (row, result) = GuildMutate(actor, (book, own) =>
        {
            if (own != null) throw new GuildOpException("当前角色已经加入公会");
            var target = book.Guilds.FirstOrDefault(g => string.Equals(g.Name, guildName, StringComparison.OrdinalIgnoreCase))
                ?? throw new GuildOpException("未找到公会");
            var prior = book.Guilds.FirstOrDefault(g => g.Applications.Contains(actor.Id));
            if (prior != null && prior.Id != target.Id) throw new GuildOpException("已有待处理的入会申请");
            if (prior != null && prior.Id == target.Id)
            {
                if (prior.ApplicationMessages.GetValueOrDefault(actor.Id, "") != message) throw new GuildOpException("已申请该公会，请先撤回后再修改留言");
                return (actor, new GuildApplyResult(actor, target, false));
            }
            if (target.Members.Count >= target.EffectiveMemberCapacity) throw new GuildOpException("公会成员已满");
            if (target.RecruitmentMode == 1)
            {
                foreach (var g in book.Guilds) { g.Invitations.Remove(actor.Id); g.InviteTimes.Remove(actor.Id); }
                target.Members[actor.Id] = new Guild.Member(actor.Name) { Grade = 4 };
                var copy = target;
                return (actor, new GuildApplyResult(actor, copy, true));
            }
            if (target.Applications.Count >= 255) throw new GuildOpException("该公会待处理申请已满");
            target.Applications.Add(actor.Id);
            target.ApplicationMessages[actor.Id] = message;
            target.ApplicationTimes[actor.Id] = now;
            return (actor, new GuildApplyResult(actor, target, false));
        });
        return result;
    }

    public CharRow CancelGuildApplication(CharRow actor, int guildId)
    {
        var (row, _) = GuildMutate(actor, (book, own) =>
        {
            var g = book.Guilds.FirstOrDefault(x => x.Id == guildId) ?? throw new GuildOpException("未找到申请");
            if (!g.Applications.Remove(actor.Id)) throw new GuildOpException("未找到申请");
            g.ApplicationMessages.Remove(actor.Id);
            g.ApplicationTimes.Remove(actor.Id);
            return (actor, true);
        });
        return row;
    }

    public Guild? FindGuildByName(string name) => ReadGuildBook().Guilds.FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));

    public Guild? FindPendingApplication(int characterId)
    {
        var book = ReadGuildBook();
        return book.Guilds.FirstOrDefault(g => g.Applications.Contains(characterId));
    }

    public List<(Guild Guild, string Message, long Created)> AccountApplications(string account)
    {
        var book = ReadGuildBook();
        var rows = new List<(Guild, string, long)>();
        foreach (var ch in ListCharacters(account))
            foreach (var g in book.Guilds.Where(x => x.Applications.Contains(ch.Id)))
                rows.Add((g, g.ApplicationMessages.GetValueOrDefault(ch.Id, ""), g.ApplicationTimes.GetValueOrDefault(ch.Id)));
        return rows;
    }

    public List<GuildApplicantInfo> ApplicantsOf(CharRow actor)
    {
        var book = ReadGuildBook();
        var own = RequireGuild(book.Guilds.FirstOrDefault(g => g.Members.ContainsKey(actor.Id)));
        if (own.GradeOf(actor.Id) is not (1 or 2)) throw new GuildOpException("仅会长或副会长可以查看申请");
        var rows = new List<GuildApplicantInfo>();
        foreach (int id in own.Applications.OrderBy(i => own.ApplicationTimes.GetValueOrDefault(i)).ThenBy(i => i))
        {
            var ch = FindCharacter(id);
            rows.Add(new GuildApplicantInfo(id, ch?.Name ?? ("角色" + id), (byte)Math.Clamp(ch?.Job ?? 0, 0, 255),
                ch == null ? (byte)0 : CharStore.GetGrowType(ch), (byte)Math.Clamp(ch?.Level ?? 1, 0, 255),
                own.ApplicationMessages.GetValueOrDefault(id, ""), own.ApplicationTimes.GetValueOrDefault(id)));
        }
        return rows;
    }

    public GuildApproveResult ApproveGuildApplication(CharRow actor, int applicantId)
    {
        string applicantName = FindCharacter(applicantId)?.Name ?? ("角色" + applicantId);
        var (row, guild) = GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            if (g.GradeOf(actor.Id) is not (1 or 2)) throw new GuildOpException("仅会长或副会长可以批准申请");
            if (!g.Applications.Contains(applicantId)) throw new GuildOpException("申请已不存在");
            if (applicantId == actor.Id) throw new GuildOpException("不能批准自己");
            if (book.Guilds.Any(x => x.Members.ContainsKey(applicantId))) throw new GuildOpException("该角色已经加入其他公会");
            if (g.Members.Count >= g.EffectiveMemberCapacity) throw new GuildOpException("公会成员已满");
            foreach (var other in book.Guilds)
            {
                other.Applications.Remove(applicantId); other.ApplicationMessages.Remove(applicantId); other.ApplicationTimes.Remove(applicantId);
                other.Invitations.Remove(applicantId); other.InviteTimes.Remove(applicantId);
            }
            g.Members[applicantId] = new Guild.Member(applicantName) { Grade = 4 };
            return (actor, g);
        });
        return new GuildApproveResult(row, guild, applicantId, applicantName, row.Name);
    }

    public (CharRow Row, Guild Guild) DenyGuildApplication(CharRow actor, int applicantId)
    {
        return GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            if (g.GradeOf(actor.Id) is not (1 or 2)) throw new GuildOpException("仅会长或副会长可以拒绝申请");
            if (!g.Applications.Remove(applicantId)) throw new GuildOpException("申请已不存在");
            g.ApplicationMessages.Remove(applicantId);
            g.ApplicationTimes.Remove(applicantId);
            return (actor, (actor, g));
        }).Value;
    }

    public (CharRow Row, Guild Guild, string TargetName) InviteGuildMember(CharRow actor, int targetId, string targetName)
    {
        long expire = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 120;
        var (row, guild) = GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            if (g.GradeOf(actor.Id) is not (1 or 2)) throw new GuildOpException("仅会长或副会长可以邀请成员");
            if (targetId == actor.Id) throw new GuildOpException("不能邀请自己");
            if (g.Members.ContainsKey(targetId) || book.Guilds.Any(x => x.Members.ContainsKey(targetId))) throw new GuildOpException("该角色已经加入公会");
            if (g.Members.Count >= g.EffectiveMemberCapacity) throw new GuildOpException("公会成员已满");
            if (g.Invitations.Contains(targetId) && g.InviteTimes.GetValueOrDefault(targetId) > DateTimeOffset.UtcNow.ToUnixTimeSeconds()) throw new GuildOpException("已经邀请过该角色");
            g.Invitations.Add(targetId);
            g.InviteTimes[targetId] = expire;
            return (actor, g);
        });
        return (row, guild, targetName);
    }

    public GuildInviteResponse RespondGuildInvite(CharRow actor, int guildId, bool accept)
    {
        var (row, result) = GuildMutate(actor, (book, own) =>
        {
            if (own != null) throw new GuildOpException("当前角色已经加入公会");
            var g = book.Guilds.FirstOrDefault(x => x.Id == guildId) ?? throw new GuildOpException("邀请已失效");
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!g.Invitations.Contains(actor.Id) || g.InviteTimes.GetValueOrDefault(actor.Id) <= now) throw new GuildOpException("邀请已过期");
            g.Invitations.Remove(actor.Id);
            g.InviteTimes.Remove(actor.Id);
            if (!accept) return (actor, new GuildInviteResponse(Row: actor, Guild: g, Joined: false, Name: actor.Name));
            if (g.Members.Count >= g.EffectiveMemberCapacity) throw new GuildOpException("公会成员已满");
            foreach (var other in book.Guilds)
            {
                other.Applications.Remove(actor.Id); other.ApplicationMessages.Remove(actor.Id); other.ApplicationTimes.Remove(actor.Id);
                other.Invitations.Remove(actor.Id); other.InviteTimes.Remove(actor.Id);
            }
            g.Members[actor.Id] = new Guild.Member(actor.Name) { Grade = 4 };
            return (actor, new GuildInviteResponse(Row: actor, Guild: g, Joined: true, Name: actor.Name));
        });
        return result with { Row = row };
    }

    public (CharRow Row, Guild Guild, int TargetId, string TargetName, byte Kind) LeaveOrKickGuild(CharRow actor, bool kick, int targetId, string targetName)
    {
        var (row, result) = GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            if (!kick)
            {
                if (g.Master == actor.Id) throw new GuildOpException("会长不能直接退出，请先转让或解散公会");
                if (!g.Members.Remove(actor.Id)) throw new GuildOpException("当前角色不在公会");
                g.LeaveCircle(actor.Id);
                return (actor, (Row: actor, Guild: g, TargetId: actor.Id, TargetName: actor.Name, Kind: (byte)1));
            }
            byte grade = g.GradeOf(actor.Id);
            if (grade is not (1 or 2)) throw new GuildOpException("没有权限");
            if (targetId == actor.Id) throw new GuildOpException("不能踢出自己");
            if (!g.Members.ContainsKey(targetId) || targetId == g.Master) throw new GuildOpException("不能踢出该成员");
            byte targetGrade = g.GradeOf(targetId);
            if (targetGrade <= grade) throw new GuildOpException("只能踢出职级更低的成员");
            g.Members.Remove(targetId);
            g.LeaveCircle(targetId);
            var removedName = targetName ?? "";
            g.Invitations.Remove(targetId); g.InviteTimes.Remove(targetId);
            return (actor, (Row: actor, Guild: g, TargetId: targetId, TargetName: removedName, Kind: (byte)2));
        });
        return result;
    }

    public (CharRow Row, Guild Guild, string TargetName, byte Grade) SetGuildGrade(CharRow actor, int targetId, byte grade, string targetName)
    {
        if (grade is < 2 or > 5) throw new GuildOpException("职级无效");
        var (row, guild) = GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            if (g.Master != actor.Id) throw new GuildOpException("仅会长可以任命成员");
            if (targetId == actor.Id || !g.Members.ContainsKey(targetId)) throw new GuildOpException("目标成员无效");
            if (grade == 2 && g.Members.Count(kv => kv.Key != targetId && g.GradeOf(kv.Key) == 2) >= 5) throw new GuildOpException("副会长人数已达上限");
            var m = g.Members[targetId];
            g.Members[targetId] = m with { Grade = grade, Officer = grade == 2 };
            return (actor, g);
        });
        return (row, guild, targetName, grade);
    }

    public (CharRow Row, Guild Guild, string TargetName) DelegateGuildMaster(CharRow actor, int targetId, string targetName)
    {
        var (row, guild) = GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            if (g.Master != actor.Id) throw new GuildOpException("仅会长可以转让公会");
            if (targetId == actor.Id || !g.Members.ContainsKey(targetId)) throw new GuildOpException("目标成员无效");
            if (g.GradeOf(targetId) != 2) throw new GuildOpException("只能转让给副会长");
            var self = g.Members[actor.Id];
            var target = g.Members[targetId];
            g.Members[actor.Id] = self with { Grade = 2, Officer = true };
            g.Members[targetId] = target with { Grade = 1, Officer = false };
            g.Master = targetId;
            return (actor, g);
        });
        return (row, guild, targetName);
    }

    public (CharRow Row, Guild Guild) DissolveGuild(CharRow actor)
    {
        var (row, guild) = GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            if (g.Master != actor.Id) throw new GuildOpException("仅会长可以解散公会");
            if (g.CargoItems.Count > 0) throw new GuildOpException("公会仓库非空，无法解散");
            book.Guilds.Remove(g);
            return (actor, g);
        });
        return (row, guild);
    }

    public (CharRow Row, Guild Guild) SetGuildNotice(CharRow actor, string text)
    {
        if (GuildEncoding.GetByteCount(text) >= 256 || text.Any(c => c == '\uFFFD' || (char.IsControl(c) && c is not ('\r' or '\n'))))
            throw new GuildOpException("公告内容不符合要求");
        return GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            if (g.GradeOf(actor.Id) is not (1 or 2)) throw new GuildOpException("没有权限修改公告");
            if (g.Notice != text) { g.Notice = text; g.ServicesRevision++; }
            return (actor, (actor, g));
        }).Value;
    }

    public (CharRow Row, Guild Guild) SetGuildRecommendedChannel(CharRow actor, uint region, uint channelId)
    {
        return GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            if (g.GradeOf(actor.Id) is not (1 or 2)) throw new GuildOpException("没有权限设置公会频道", 7);
            if (g.RecommendedRegion != region || g.RecommendedChannel != channelId)
            {
                g.RecommendedRegion = region;
                g.RecommendedChannel = channelId;
                g.ServicesRevision++;
            }
            return (actor, (actor, g));
        }).Value;
    }

    public (CharRow Row, Guild Guild, string Name) SetGuildMemo(CharRow actor, string text)
    {
        if (GuildEncoding.GetByteCount(text) >= 21 || text.Any(char.IsControl)) throw new GuildOpException("备注内容不符合要求");
        var (row, res) = GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            var m = g.Members[actor.Id];
            g.Members[actor.Id] = m with { Memo = text };
            g.ServicesRevision++;
            return (actor, (Guild: g, Name: actor.Name));
        });
        return (row, res.Guild, res.Name);
    }

    public (CharRow Row, Guild Guild) SetGuildRecruitment(CharRow actor, uint mask, string promotion, bool webpage, uint tags, byte mode)
    {
        if (mask == 0) throw new GuildOpException("缺少修改内容");
        var (row, guild) = GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            if (g.Master != actor.Id) throw new GuildOpException("只有会长可以更改招募设置。", 7);
            const uint modeBit = 1u << 1, promotionBit = 1u << 5, tagsBit = 1u << 17;
            if ((mask & ~(modeBit | promotionBit | tagsBit)) != 0 || ((mask & promotionBit) != 0 && webpage))
                throw new GuildOpException("目前可以修改入会方式、公会宣传和搜索标签。", 0, true);
            if ((mask & modeBit) != 0 && mode is not (0 or 1)) throw new GuildOpException("请选择审批入会或自由入会。", 0, true);
            string promo = (mask & promotionBit) != 0 ? (promotion ?? "") : g.Promotion;
            uint newTags = (mask & tagsBit) != 0 ? tags : g.Tags;
            byte newMode = (mask & modeBit) != 0 ? mode : g.RecruitmentMode;
            if (promo.Length > 80 || GuildEncoding.GetByteCount(promo) >= 256 || promo.Any(c => c == '\uFFFD' || (char.IsControl(c) && c is not ('\r' or '\n'))))
                throw new GuildOpException("未保存公会设置，请检查宣传文字和标签后重试。", 0, true);
            if ((newTags & ~0x7Fu) != 0 || System.Numerics.BitOperations.PopCount(newTags) > 3)
                throw new GuildOpException("未保存公会设置，请检查宣传文字和标签后重试。", 0, true);
            g.Promotion = promo;
            g.Tags = newTags;
            g.RecruitmentMode = newMode;
            return (actor, g);
        });
        return (row, guild);
    }

    public (List<Guild> Guilds, int Total) SearchGuilds(byte mode, string text, uint tags, byte page)
    {
        var book = ReadGuildBook();
        IEnumerable<Guild> q = mode switch
        {
            0 => book.Guilds.Where(g => g.Name.Contains(text, StringComparison.OrdinalIgnoreCase)),
            1 => book.Guilds.Where(g => MasterNameOf(g).Contains(text, StringComparison.OrdinalIgnoreCase)),
            2 => book.Guilds.Where(g => (g.Tags & tags) == tags),
            _ => Array.Empty<Guild>(),
        };
        var ordered = q.OrderBy(g => g.Id).ToList();
        const int pageSize = 30;
        return (ordered.Skip(page * pageSize).Take(pageSize).ToList(), ordered.Count);
    }

    public Guild? GuildDetail(string name) => ReadGuildBook().Guilds.FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));

    public GuildCargoResult ReadGuildCargo(CharRow actor)
    {
        var book = ReadGuildBook();
        var g = RequireGuild(book.Guilds.FirstOrDefault(x => x.Members.ContainsKey(actor.Id)));
        if (g.GradeOf(actor.Id) is not (>= 1 and <= 4)) throw new GuildOpException("没有仓库权限");
        return new GuildCargoResult(actor, g, 0);
    }

    private static int GuildStackLimit(long itemId)
    {
        if (CharStore.IsKnownEquipment(itemId)) return 1;
        var stacks = Professions.Catalog.Value.Stacks;
        return stacks.TryGetValue((int)Math.Min(int.MaxValue, itemId), out int limit) && limit > 0 ? limit : 1000;
    }

    private static string CaptureGearState(CharRow row, int slot, long itemId, out Guild.GuildCargoItem? item)
    {
        item = null;
        int durability = GetDurability(row).TryGetValue(slot, out int d) ? d : -1;
        var states = GetCraftState(row);
        string? craft = states.TryGetValue(slot, out var state) && state.Item == itemId ? JsonSerializer.Serialize(state) : null;
        item = new Guild.GuildCargoItem { ItemId = itemId, Count = 1, Durability = durability, Craft = craft };
        if (GetUnsealed(row).TryGetValue(slot, out var seal))
            item.Seal = new Guild.CargoSeal(seal.Ids, seal.W1, seal.W2);
        return "";
    }

    private static void ApplyGearState(string state, int slot, Guild.GuildCargoItem item, out string newState)
    {
        newState = WithoutUnsealed(state, slot);
        if (item.Seal is { Count: > 0 } seal)
            newState = WithUnsealed(newState, slot, seal.Count, seal.Ids, seal.W1, seal.W2);
        if (item.Durability >= 0) newState = WithDurability(newState, slot, item.Durability);
        if (!string.IsNullOrEmpty(item.Craft))
        {
            try
            {
                var st = JsonSerializer.Deserialize<CraftState>(item.Craft!);
                if (st != null && st.Item == item.ItemId)
                {
                    var dict = GetCraftState(new CharRow(0, "", 0, "", 1, 0, newState));
                    dict[slot] = st;
                    newState = WithCraftState(newState, dict);
                }
            }
            catch { }
        }
    }

    public GuildCargoResult GuildCargoDeposit(CharRow actor, byte list, ushort sourceSlot, uint templateId, uint count, ushort destinationSlot)
    {
        if (list != 0 || count == 0 || templateId == 0) throw new GuildOpException("仓库请求无效");
        if (MedalDaphne.Dedicated(templateId)) throw new GuildOpException("该物品不能存入公会仓库");
        var (row, res) = GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            if (g.GradeOf(actor.Id) is not (>= 1 and <= 4)) throw new GuildOpException("没有仓库权限");
            if (destinationSlot >= g.CargoCapacity) throw new GuildOpException("仓库容量不足");
            var inv = GetInventory(actor);
            var src = inv.FirstOrDefault(i => i.Slot == sourceSlot && i.ItemId == templateId);
            if (src.ItemId == 0 || src.Count < count) throw new GuildOpException("背包物品不存在或数量不足");
            bool gear = IsKnownEquipment(templateId);
            int limit = GuildStackLimit(templateId);
            if (gear && count != 1) throw new GuildOpException("装备每次只能存入1件");
            if (!gear && count > limit) throw new GuildOpException("数量超过堆叠上限");
            g.CargoItems.TryGetValue(destinationSlot, out var existing);
            if (existing != null)
            {
                if (gear || existing.ItemId != templateId || existing.Count + count > limit) throw new GuildOpException("仓库目标格已占用");
                existing.Count += count;
            }
            else
            {
                var newItem = new Guild.GuildCargoItem { ItemId = templateId, Count = count };
                if (gear) CaptureGearState(actor, sourceSlot, templateId, out newItem);
                g.CargoItems[destinationSlot] = newItem!;
            }
            inv.Remove(src);
            if (src.Count > count) inv.Add((src.Slot, src.ItemId, src.Count - count));
            string state = WithInventory(actor.StateJson, inv);
            if (gear)
            {
                state = WithoutUnsealed(WithoutDurability(state, sourceSlot), sourceSlot);
                var states = GetCraftState(actor);
                if (states.Remove(sourceSlot)) state = WithCraftState(state, states);
            }
            g.RecordCargo(1, actor.Name, templateId, count, g.CargoItems[destinationSlot].Seal);
            g.CargoRevision++;
            return (actor with { StateJson = state }, new GuildCargoResult(actor with { StateJson = state }, g, destinationSlot));
        });
        return res with { Row = row };
    }

    public GuildCargoResult GuildCargoWithdraw(CharRow actor, ushort cargoSlot, uint templateId, uint count, byte destinationList)
    {
        if (destinationList != 0 || count == 0 || templateId == 0) throw new GuildOpException("仓库请求无效");
        var (row, res) = GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            if (g.GradeOf(actor.Id) is not (>= 1 and <= 4)) throw new GuildOpException("没有仓库权限");
            if (!g.CargoItems.TryGetValue(cargoSlot, out var item) || item.ItemId != templateId || item.Count < count)
                throw new GuildOpException("仓库物品不存在或数量不足");
            bool gear = IsKnownEquipment(templateId);
            if (gear && count != 1) throw new GuildOpException("装备每次只能取出1件");
            var inv = GetInventory(actor);
            var (start, end) = CategoryRange(templateId);
            int dest = -1;
            if (!gear)
            {
                var merge = inv.Where(i => i.Slot >= start && i.Slot <= end && i.ItemId == templateId && i.Count + count <= GuildStackLimit(templateId))
                    .OrderBy(i => i.Slot).FirstOrDefault();
                if (merge.ItemId != 0) dest = merge.Slot;
            }
            if (dest < 0) dest = FirstFreeSlot(inv.Select(i => i.Slot).ToHashSet(), start, end);
            if (dest < 0) throw new GuildOpException("背包空间不足");
            var existing = inv.FirstOrDefault(i => i.Slot == dest);
            if (existing.ItemId != 0)
            {
                if (existing.ItemId != templateId || gear) throw new GuildOpException("背包目标格已占用");
                inv.Remove(existing);
                inv.Add((dest, templateId, existing.Count + count));
            }
            else inv.Add((dest, templateId, count));
            item.Count -= count;
            if (item.Count <= 0) g.CargoItems.Remove(cargoSlot);
            string state = WithInventory(actor.StateJson, inv);
            if (gear)
            {
                ApplyGearState(state, dest, item, out state);
                state = EnsureMythOptions(state);
            }
            g.RecordCargo(2,actor.Name,templateId,count,item.Seal);
            g.CargoRevision++;
            var updated = actor with { StateJson = state };
            return (updated, new GuildCargoResult(updated, g, (ushort)dest));
        });
        return res with { Row = row };
    }

    public GuildCargoResult GuildCargoSwap(CharRow actor, ushort sourceSlot, uint sourceTemplate, ushort destinationSlot, uint destinationTemplate)
    {
        if (sourceSlot == destinationSlot) throw new GuildOpException("仓库交换目标无效");
        var (row, res) = GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            if (g.GradeOf(actor.Id) is not (>= 1 and <= 4)) throw new GuildOpException("没有仓库权限");
            if (destinationSlot >= g.CargoCapacity) throw new GuildOpException("仓库容量不足");
            if (!g.CargoItems.TryGetValue(sourceSlot, out var source) || source.ItemId != sourceTemplate)
                throw new GuildOpException("仓库源物品已变化");
            g.CargoItems.TryGetValue(destinationSlot, out var target);
            if ((target?.ItemId ?? 0) != destinationTemplate) throw new GuildOpException("仓库目标物品已变化");
            g.CargoItems.Remove(sourceSlot);
            if (target != null) g.CargoItems.Remove(destinationSlot);
            g.CargoItems[destinationSlot] = source;
            if (target != null) g.CargoItems[sourceSlot] = target;
            g.CargoRevision++;
            return (actor, new GuildCargoResult(actor, g, 0));
        });
        return res with { Row = row };
    }

    public GuildDonationResult DonateGuild(CharRow actor, int amount)
    {
        if (amount <= 0 || amount > 10000000 || amount % 1000 != 0)
            throw new GuildOpException("捐献金额须为正整数，单次最多1000万金币，且为1000的整数倍。");
        int gold = GetGold(actor);
        if (gold < amount) throw new GuildOpException("金币不足，无法捐献。");
        var (row, result) = GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own, "当前角色尚未加入公会");
            if (g.Funds + amount > int.MaxValue) throw new GuildOpException("本次捐献将超过公会金币基金上限。");
            g.Funds += amount;
            ulong units = (ulong)(amount / 1000);
            ulong expGain = units * 100ul;
            byte level = g.GuardianLevel is >= 1 and <= 5 ? g.GuardianLevel : (byte)1;
            uint rawFunds = (uint)Math.Min(units * 10ul, uint.MaxValue);
            uint rawCoin = (uint)Math.Min(units, uint.MaxValue);
            uint beforeFunds = g.PublicFunds;
            g.PublicFunds = GuildRewardRules.AddCapped(g.PublicFunds, rawFunds, GuildRewardRules.PublicFundsCap(level));
            uint addedFunds = g.PublicFunds - beforeFunds;
            g.Experience = unchecked(g.Experience + expGain);
            g.WeeklyContribution = GuildRewardRules.AddCapped(g.WeeklyContribution, (uint)Math.Min(expGain, uint.MaxValue),
                GuildRewardRules.WeeklyContributionCap(level));
            uint addedCoin = 0;
            if (g.Members.TryGetValue(actor.Id, out var member))
            {
                uint beforeCoin = member.GuildCoin;
                uint coin = GuildRewardRules.AddCapped(member.GuildCoin, rawCoin, GuildRewardRules.GuildCoinCap(level));
                addedCoin = coin - beforeCoin;
                member = member with
                {
                    GuildCoin = coin,
                    WeeklyContribution = GuildRewardRules.AddSaturated(member.WeeklyContribution, (uint)Math.Min(expGain, uint.MaxValue)),
                };
                g.Members[actor.Id] = member;
            }
            var next = actor with { StateJson = WithGold(actor.StateJson, gold - amount) };
            return (next, new GuildDonationResult(next, g, addedFunds, expGain, addedCoin));
        });
        return result with { Row = row };
    }

    public GuildGrowthResult BuyGuildContent(CharRow actor, uint contentId)
    {
        // etc/guild.etc [guild contents list] 中本版可购买项：11/12 仓库格，16/17/18 成员上限。
        var contents = new Dictionary<uint, (byte Type, ushort Value, long Price)>
        {
            [11] = (4, 16, 10000), [12] = (4, 8, 5000),
            [16] = (6, 500, 100000), [17] = (6, 700, 200000), [18] = (6, 1000, 500000),
        };
        if (!contents.TryGetValue(contentId, out var content)) throw new GuildOpException("此项公会内容尚未开放。");
        var (row, result) = GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            if (g.GradeOf(actor.Id) is not (1 or 2)) throw new GuildOpException("仅公会会长或副会长可以购买这项扩容。");
            if (g.GuildPoints < content.Price) throw new GuildOpException("公会点不足，无法购买这项扩容。");
            bool cargoChanged = false;
            if (content.Type == 4)
            {
                if (g.CargoCapacity + content.Value > 56) throw new GuildOpException("公会仓库容量已达上限。");
                g.CargoCapacity += content.Value;
                cargoChanged = true;
            }
            else
            {
                if (g.MemberCapacity >= content.Value || (content.Value == 700 && g.MemberCapacity != 500) || (content.Value == 1000 && g.MemberCapacity != 700))
                {
                    if (g.MemberCapacity == content.Value || g.PurchasedContents.Contains(contentId)) throw new GuildOpException("公会会员容量须逐级扩充，请选择下一个未购买的档位。");
                    throw new GuildOpException("公会会员容量须逐级扩充，请选择下一个未购买的档位。");
                }
                if (g.PurchasedContents.Contains(contentId)) throw new GuildOpException("公会会员容量须逐级扩充，请选择下一个未购买的档位。");
                g.MemberCapacity = content.Value;
            }
            g.PurchasedContents.Add(contentId);
            g.GuildPoints -= content.Price;
            return (actor, new GuildGrowthResult(actor, g, cargoChanged, false));
        });
        return result;
    }

    public GuildGrowthResult UpgradeGuildCargo(CharRow actor)
    {
        var tierMap = new Dictionary<int, (long Gold, int Points, int Coupons, int Add)>
        {
            [8] = (1000000, 2000, 1800, 8),
            [16] = (1500000, 3000, 2700, 16),
            [32] = (2300000, 4000, 4000, 16),
        };
        var root = JsonNode.Parse(actor.StateJson)!.AsObject();
        var statsObj = root["stats"] as JsonObject;
        bool powerInStats = statsObj != null && statsObj.ContainsKey("guild_power_war");
        long powerPoints = (powerInStats ? statsObj!["guild_power_war"]?.GetValue<long>() : root["guild_power_war"]?.GetValue<long>()) ?? -1;
        int gold = GetGold(actor);
        var bag = GetInventory(actor);
        int couponCount = (int)Math.Min(int.MaxValue, bag.Where(i => i.ItemId == 3261).Sum(i => i.Count));
        var (row, guild) = GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            if (g.Master != actor.Id) throw new GuildOpException("仅公会会长可以升级公会仓库。");
            if (!tierMap.TryGetValue(g.CargoCapacity, out var tier) || g.CargoCapacity + tier.Add > 56)
                throw new GuildOpException("当前公会仓库容量没有可用的升级档位。");
            if (powerPoints < 0 || powerPoints > uint.MaxValue || powerPoints < tier.Points)
                throw new GuildOpException("个人公会战点不足或无法核实，暂时无法升级公会仓库。");
            if (gold < tier.Gold) throw new GuildOpException("角色金币不足，无法升级公会仓库。");
            if (couponCount < tier.Coupons) throw new GuildOpException("可用的公会仓库扩容券不足。");
            int remaining = tier.Coupons;
            var nextBag = new List<(int Slot, long ItemId, long Count)>(bag);
            foreach (var stack in nextBag.Where(i => i.ItemId == 3261).OrderBy(i => i.Slot).ToList())
            {
                int take = (int)Math.Min(remaining, stack.Count);
                if (take <= 0) continue;
                nextBag.Remove(stack);
                if (stack.Count > take) nextBag.Add((stack.Slot, stack.ItemId, stack.Count - take));
                remaining -= take;
                if (remaining == 0) break;
            }
            string state = WithGold(WithInventory(actor.StateJson, nextBag), gold - (int)tier.Gold);
            var obj = JsonNode.Parse(state)!.AsObject();
            if (powerInStats) ((JsonObject)obj["stats"]!)["guild_power_war"] = powerPoints - tier.Points;
            else obj["guild_power_war"] = powerPoints - tier.Points;
            var updated = actor with { StateJson = obj.ToJsonString() };
            g.CargoCapacity += tier.Add;
            g.CargoRevision++;
            return (updated, new GuildGrowthResult(updated, g, true, true));
        });
        return guild;
    }

    public GuildGrowthResult UpgradeGuildGuardian(CharRow actor, uint npcId)
    {
        if (npcId != 400001060) throw new GuildOpException("此项公会大厅操作尚未开放。");
        // etc/guildreform.etc：守护石等级/所需公会职级/所需等级/资金/结晶/工期。
        var tiers = new (byte Level, byte RequiredClass, byte RequiredLevel, uint Funds, uint Crystal, int Days)[]
        {
            (1, 0, 10, 100000, 1, 5),
            (2, 1, 10, 200000, 15, 7),
            (3, 2, 10, 300000, 30, 10),
            (4, 3, 10, 500000, 50, 15),
        };
        var (row, guild) = GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            if (g.Master != actor.Id) throw new GuildOpException("仅现任公会会长可以升级守护石。");
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (g.GuardianUpgradeEndsAt > now) throw new GuildOpException("守护石正在升级，请等待升级完成。");
            byte level = g.GuardianLevel;
            int idx = Array.FindIndex(tiers, t => t.Level == level);
            if (idx < 0) throw new GuildOpException("守护石已达到最高等级。");
            var tier = tiers[idx];
            byte guildClass = (byte)Math.Max(0, level - 1);
            byte guildLevel = GuildLevelOf(g);
            if (guildClass < tier.RequiredClass || (guildClass == tier.RequiredClass && guildLevel < tier.RequiredLevel))
                throw new GuildOpException("守护石升级条件未满足，请提升公会等级。");
            if (g.PublicFunds < tier.Funds || g.GuildCrystal < tier.Crystal)
                throw new GuildOpException("公会资金或纯粹的结晶石不足，无法升级守护石。");
            g.PublicFunds -= tier.Funds;
            g.GuildCrystal -= tier.Crystal;
            g.GuardianUpgradeEndsAt = checked(now + tier.Days * 86400L);
            return (actor, (row: actor, Guild: g));
        }).Value;
        return new GuildGrowthResult(row, guild, false, false);
    }

    public static byte GuildClassOf(Guild g) => (byte)Math.Clamp(Math.Max(0, (int)g.GuardianLevel - 1), 0, 4);

    public static byte GuildLevelOf(Guild g)
    {
        // etc/guildreform.etc [guild level exp] 中每类公会 1..9 级经验阈值。
        ulong[][] table =
        {
            new ulong[]{ 150000,305250,465934,632241,804370,982523,1166911,1357753,1555274 },
            new ulong[]{ 2394478,3051465,3731446,4435226,5163638,5917545,6697839,7505443,8341313 },
            new ulong[]{ 11892654,14672886,17550427,20528681,23611175,26801556,30103600,33521215,37058447 },
            new ulong[]{ 49139864,57854958,66875081,76210908,85873489,95874260,106225059,116938135,128026169 },
            new ulong[]{ 159298583,179787752,200994042,222942552,245659260,269171053,293505758,318692178,344760123 },
        };
        byte cls = GuildClassOf(g);
        byte level = 1;
        for (int i = 0; i < table[cls].Length; i++)
            if (g.Experience >= table[cls][i] && level < 10) level++;
        return level;
    }
}

public sealed record GuildApproveResult(CharRow Row, Guild Guild, int ApplicantId, string ApplicantName, string ActorName);
public sealed record GuildInviteResponse(CharRow Row, Guild Guild, bool Joined, string Name);
