#nullable enable
using System;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110FriendsR27
{
    public Cn110FriendResult ExecuteProfileR147(long account, long character, Cn110FriendCommand command,
        long authentication, long selection, ushort sequence)
    {
        int slot = command.Verb switch
        {
            "on" or "off" => 1,
            "busy" or "away" or "here" => 2,
            "rep" => 3,
            "clear" => 4,
            _ => 0
        };
        if (slot == 0) throw new ArgumentException("Not a community profile command", nameof(command));
        byte[] identity = Encoding.UTF8.GetBytes($"{command.Verb}|{command.Text}");
        using var db = factory.Open(); using var tx = db.BeginTransaction(deferred: false);
        using var q = db.CreateCommand(); q.Transaction = tx;
        q.Parameters.AddWithValue("$a", account); q.Parameters.AddWithValue("$c", character);
        q.CommandText = "SELECT name FROM character WHERE account_id=$a AND character_id=$c";
        if (q.ExecuteScalar() is not string name) return new("当前角色已切换。");
        if (!Cn110PreferenceReplayCursorR146.Accept(db, tx, account, 0, "community-profile", slot, 0,
                authentication, selection, sequence, identity, out bool apply))
            return new("相同请求序号已用于其他资料设置。");

        string response;
        if (command.Verb is "on" or "off")
        {
            int allow = command.Verb == "on" ? 1 : 0;
            if (apply)
            {
                q.Parameters.AddWithValue("$allow", allow);
                q.CommandText = "INSERT INTO cn110_pal_profile(account_id,accepts) VALUES($a,$allow) ON CONFLICT(account_id) DO UPDATE SET accepts=$allow";
                q.ExecuteNonQuery();
            }
            response = "申请设置已保存。";
        }
        else if (command.Verb is "busy" or "away" or "here")
        {
            string status = command.Verb switch { "busy" => "忙碌", "away" => "暂离", _ => "在线" };
            if (apply)
            {
                q.Parameters.AddWithValue("$status", status);
                q.CommandText = "INSERT INTO cn110_pal_profile(account_id,presence) VALUES($a,$status) ON CONFLICT(account_id) DO UPDATE SET presence=$status";
                q.ExecuteNonQuery();
            }
            response = $"社交状态已设为{status}。";
        }
        else if (command.Verb == "rep")
        {
            if (apply)
            {
                q.CommandText = "INSERT INTO cn110_pal_profile(account_id,representative) VALUES($a,$c) ON CONFLICT(account_id) DO UPDATE SET representative=$c";
                q.ExecuteNonQuery();
            }
            response = $"代表角色已设为 {name}。";
        }
        else
        {
            if (apply)
            {
                q.CommandText = "UPDATE cn110_pal_peer SET category='' WHERE owner=$a AND state='friend'";
                q.ExecuteNonQuery();
            }
            response = "自己的好友分组已清空。";
        }
        tx.Commit(); return new(response);
    }
}
