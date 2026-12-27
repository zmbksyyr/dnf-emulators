#nullable enable
using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110FriendsR27
{
    public const string CharacterFriendSchema = """
        CREATE TABLE IF NOT EXISTS cn110_character_pal_r31(
            lo INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
            hi INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
            sender INTEGER NOT NULL CHECK(sender IN (lo,hi)),
            accepted INTEGER NOT NULL DEFAULT 0 CHECK(accepted IN (0,1)),
            PRIMARY KEY(lo,hi), CHECK(lo<hi));
        """;

    internal const string RemoveBlockedCharacterPairs = """
        DELETE FROM cn110_character_pal_r31 WHERE EXISTS(
            SELECT 1 FROM character a JOIN character b ON b.character_id=hi
            WHERE a.character_id=lo AND ((a.account_id=$a AND b.account_id=$p) OR
                                       (a.account_id=$p AND b.account_id=$a)));
        """;

    private const string CharacterRoster = """
        SELECT c.character_id, c.account_id, c.name, r.sender FROM cn110_character_pal_r31 r
        JOIN character c ON c.character_id=CASE WHEN r.lo=$c THEN r.hi ELSE r.lo END
        JOIN account a ON a.account_id=c.account_id AND a.disabled=0
        WHERE (r.lo=$c OR r.hi=$c) AND r.accepted=$accepted
          AND c.character_id>$p AND NOT EXISTS(
            SELECT 1 FROM cn110_pal_peer b WHERE b.state='blocked' AND
              ((b.owner=$a AND b.peer=c.account_id) OR (b.peer=$a AND b.owner=c.account_id)))
        ORDER BY c.character_id LIMIT 4;
        """;

    private static string CharacterFriends(SqliteCommand q,long account,long actor,Cn110FriendCommand command,
        Func<long,long,byte?>? channel)
    {
        long peer=command.Peer;
        if (command.Verb is "chars" or "pending")
        {
            bool accepted=command.Verb=="chars";
            q.Parameters.AddWithValue("$accepted",accepted ? 1 : 0);
            q.CommandText=CharacterRoster;
            using var reader=q.ExecuteReader();
            var rows=new List<string>();
            long last=0;
            while (reader.Read())
            {
                last=reader.GetInt64(0);
                string status=accepted ? (channel?.Invoke(reader.GetInt64(1),last) is byte n ? $" 频道{n}" : " 离线") :
                    (reader.GetInt64(3)==actor ? " 已发送" : " 待接受");
                rows.Add($"{last} {reader.GetString(2)}{status}");
            }
            return rows.Count==0 ? "没有更多角色记录。" : string.Join(" / ",rows)
                + (rows.Count==4 ? $"。续查 #pal {command.Verb} {last}" : "");
        }
        if (peer<=0 || peer==actor) return "请选择其他账号的角色。";
        q.Parameters.AddWithValue("$lo",Math.Min(actor,peer)); q.Parameters.AddWithValue("$hi",Math.Max(actor,peer));
        const string pair=" WHERE lo=$lo AND hi=$hi";
        if (command.Verb=="remove")
        {
            q.CommandText="DELETE FROM cn110_character_pal_r31"+pair;
            return q.ExecuteNonQuery()==1 ? "已移除角色好友或申请。" : "没有这条关系。";
        }
        q.CommandText="SELECT c.account_id FROM character c JOIN account a USING(account_id) WHERE c.character_id=$p AND a.disabled=0";
        if (q.ExecuteScalar() is not long other || other==account) return "目标角色不可用。";
        q.Parameters.AddWithValue("$other",other);
        q.CommandText="SELECT 1 FROM cn110_pal_peer WHERE state='blocked' AND ((owner=$a AND peer=$other) OR (owner=$other AND peer=$a))";
        if(q.ExecuteScalar()!=null) return "当前关系不允许此操作。";
        if(command.Verb=="accept")
        {
            q.CommandText="UPDATE cn110_character_pal_r31 SET accepted=1"+pair+" AND sender=$p AND accepted=0";
            return q.ExecuteNonQuery()==1 ? "已互为角色好友。" : "没有对方发来的待处理申请。";
        }
        q.CommandText="SELECT accepts FROM cn110_pal_profile WHERE account_id=$other";
        if(q.ExecuteScalar() is long allow && allow==0) return "对方已关闭好友申请。";
        q.CommandText="SELECT accepted FROM cn110_character_pal_r31"+pair;
        if(q.ExecuteScalar() is long exists) return exists==1 ? "已经是角色好友。" : "已有待处理申请。";
        q.CommandText="SELECT (SELECT count(*) FROM cn110_character_pal_r31 WHERE lo=$c OR hi=$c)>=200 OR (SELECT count(*) FROM cn110_character_pal_r31 WHERE lo=$p OR hi=$p)>=200";
        if((long)q.ExecuteScalar()! !=0) return "角色好友与申请已达上限。";
        q.CommandText="INSERT INTO cn110_character_pal_r31(lo,hi,sender) VALUES($lo,$hi,$c)";
        q.ExecuteNonQuery();
        return "角色好友申请已发送。";
    }
}
