#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record TourPrizeR31(int Weight,string Attachment);
public sealed record TourOfferR31(int Points,string Attachment);
public sealed record ForestTourRulesR31(int GoldPerDraw,int PointsPerDraw,TourPrizeR31[] Pool,TourOfferR31[] Shop);

public sealed partial class Cn110PlayTasksR28
{
    public const string TourDdl = """
        CREATE TABLE IF NOT EXISTS cn110_forest_tour_r31(
          account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
          points INTEGER NOT NULL CHECK(points BETWEEN 0 AND 900000000000000),
          revision INTEGER NOT NULL CHECK(revision BETWEEN 0 AND 2147483647));
        CREATE TABLE IF NOT EXISTS cn110_forest_tour_receipt_r61(
          account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL DEFAULT 0,
          request_ticket TEXT NOT NULL,
          operation TEXT NOT NULL,
          response TEXT NOT NULL,
          gold_changed INTEGER NOT NULL CHECK(gold_changed IN(0,1)),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0));
        """;
    private ForestTourRulesR31? tour;
    private string tourEdition = "";

    public void ConfigureTour(string json)
    {
        var rules = JsonSerializer.Deserialize<ForestTourRulesR31>(json,new JsonSerializerOptions
            { UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow });
        if (rules==null || rules.GoldPerDraw is <1 or >200000000 || rules.PointsPerDraw is <1 or >1000000 ||
            rules.Pool is not {Length: >=1 and <=64} || rules.Shop is not {Length: >=1 and <=32} ||
            rules.Pool.Any(p=>p==null || p.Weight is <1 or >1000000 || RewardFrom(p.Attachment,1)==null) ||
            rules.Shop.Any(p=>p==null || p.Points<1 || RewardFrom(p.Attachment,1)==null))
            throw new InvalidDataException("Invalid forest tour fees, weights or mail attachments");
        tourEdition = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rules)))[..12];
        tour = rules;
    }

    internal static PlayTaskCommandR28 ParseTour(string[] parts)
    {
        if (parts.Length==2) return new("tour");
        if (parts.Length==4 && parts[2] is "1" or "10") return new("draw",parts[2]=="1"?1:10,parts[3]);
        if (parts.Length>=4 && int.TryParse(parts[3],NumberStyles.None,CultureInfo.InvariantCulture,out int slot) && slot>0)
        {
            if (parts.Length==4 && parts[2] is "shop" or "pool") return new(parts[2],slot);
            if (parts.Length==5 && parts[2]=="buy") return new("redeem",slot,parts[4]);
        }
        return new("tourhelp");
    }

    // The caller verifies that the selected character belongs to this account in the same write transaction.
    private (string Text,bool GoldChanged) RunTour(SqliteConnection db,SqliteTransaction tx,long account,long character,PlayTaskCommandR28 cmd)
    {
        if (tour is not {} rules) return ("本服尚未配置林间巡演。",false);
        using var q=db.CreateCommand();
        q.Transaction=tx;
        q.Parameters.AddWithValue("$a",account);
        q.Parameters.AddWithValue("$c",character);
        q.CommandText="INSERT OR IGNORE INTO cn110_forest_tour_r31(account_id,points,revision) VALUES($a,0,0)";
        q.ExecuteNonQuery();
        q.CommandText="SELECT points,revision FROM cn110_forest_tour_r31 WHERE account_id=$a";
        long points;int revision;
        using (var r=q.ExecuteReader()) { r.Read();points=r.GetInt64(0);revision=r.GetInt32(1); }
        string ticket=tourEdition+"-"+revision.ToString(CultureInfo.InvariantCulture);
        if (cmd.Verb=="tour") return ($"林间巡演 {points}分，每次{rules.GoldPerDraw}金币得{rules.PointsPerDraw}分。操作码 {ticket}。奖池{rules.Pool.Length}项，兑换{rules.Shop.Length}项。",false);
        if (cmd.Verb=="shop" && cmd.Slot>=1 && cmd.Slot<=rules.Shop.Length)
        {
            var item=rules.Shop[cmd.Slot-1];
            return ($"兑换{cmd.Slot}：{item.Attachment}，{item.Points}分。#play tour buy {cmd.Slot} {ticket}",false);
        }
        if (cmd.Verb=="pool" && cmd.Slot>=1 && cmd.Slot<=rules.Pool.Length)
        {
            var prize=rules.Pool[cmd.Slot-1];
            return ($"奖池{cmd.Slot}：{prize.Attachment}，权重{prize.Weight}/{rules.Pool.Sum(p=>p.Weight)}。",false);
        }
        bool replayable=cmd.Verb=="draw" && cmd.Slot is 1 or 10 || cmd.Verb=="redeem" && cmd.Slot>=1;
        if (cmd.Ticket!=ticket || revision==int.MaxValue)
        {
            if (replayable && TryRecoverTourReceiptR61(db,tx,account,character,cmd,out var recovered)) return recovered;
            return ("操作码已失效，请重新查看 #play tour。",false);
        }
        bool draw=cmd.Verb=="draw" && cmd.Slot is 1 or 10;
        bool redeem=cmd.Verb=="redeem" && cmd.Slot>=1 && cmd.Slot<=rules.Shop.Length;
        if (!draw && !redeem) return ("#play tour 查看操作码；tour 1/10 操作码巡演，tour pool/shop 序号查看，tour buy 序号 操作码兑换。",false);
        long delta=draw ? (long)rules.PointsPerDraw*cmd.Slot : -(long)rules.Shop[cmd.Slot-1].Points;
        if (points+delta<0) return ("巡演积分不足。",false);
        if (points+delta>900000000000000L) return ("巡演积分已达上限。",false);
        if (draw)
        {
            q.Parameters.AddWithValue("$fee",(long)rules.GoldPerDraw*cmd.Slot);
            q.CommandText="UPDATE character_wallet SET gold=gold-$fee WHERE character_id=$c AND gold>=$fee";
            if(q.ExecuteNonQuery()!=1) return ("角色金币不足。",false);
        }
        var mail=new List<MailAttachment>();
        int count=draw ? cmd.Slot : 1;
        for(int i=0;i<count;i++)
        {
            string setting=draw ? Draw(rules.Pool) : rules.Shop[cmd.Slot-1].Attachment;
            var attachment=RewardFrom(setting,1);
            if (attachment==null) return ("巡演奖品已不可用，本次操作已取消。",false);
            mail.Add(attachment);
        }
        long now=clock.GetUtcNow().ToUnixTimeSeconds();
        Guid mailReq = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"forest-tour:{account}:{character}:{tourEdition}:{revision}")).AsSpan(0, 16));
        try
        {
            if (!SqliteInventoryStore.QueueMail(db,tx,account,character,mailReq,"林间巡演",mail,now,now+30L*86400))
                return ("奖品投递失败，本次操作已取消。",false);
        }
        catch(InvalidDataException ex) when(ex.Message=="Mailbox is full")
        { return ($"邮箱空间不足，本次需{count}个空位。",false); }
        q.Parameters.AddWithValue("$delta",delta);
        q.Parameters.AddWithValue("$rev",revision);
        q.CommandText="UPDATE cn110_forest_tour_r31 SET points=points+$delta,revision=revision+1 WHERE account_id=$a AND revision=$rev";
        if (q.ExecuteNonQuery()!=1) return ("操作码已失效。",false);
        string response=draw ? $"巡演{count}次，已寄出{count}份奖品，现有{points+delta}分。" : $"兑换成功，奖品已寄出，现有{points+delta}分。";
        SaveTourReceiptR61(db,tx,account,character,cmd,response,draw,now);
        tx.Commit();
        return (response,draw);
    }

    private static string Draw(TourPrizeR31[] pool)
    {
        int roll=RandomNumberGenerator.GetInt32(pool.Sum(p=>p.Weight));
        foreach (var prize in pool)
        {
            if(roll<prize.Weight) return prize.Attachment;
            roll-=prize.Weight;
        }
        throw new InvalidOperationException("Forest tour pool has no prize");
    }
}
