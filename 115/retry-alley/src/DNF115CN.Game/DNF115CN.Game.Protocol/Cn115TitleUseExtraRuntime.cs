using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>[SERVER_POLICY] Additional PVF use-item titles share an accepted receipt transaction.
/// Only an actual applied, consuming operation qualifies. Opening a selection window is insufficient.</summary>
public sealed partial class Cn115TitleUseRuntime
{
    public const string ExtraOrdinaryAdapter = "c44.extra-ordinary-success-v1";
    public const string ExtraBridgeAdapter = "c44.extra-consume-v1";
    public const string ExtraLotteryAdapter = "c27.extra-lottery-success-v1";
    public const string ExtraBoosterAdapter = "c160.alchemy-box-v1";
    public const string ExtraTeleportAdapter = "c462.alchemy-teleport-v1";
    public const string ExtraFatigueAdapter = "c507.fatigue-recovery-v1";
    private static readonly int[] ExtraQuestIds = [6543,6544,6569,6570,6571,6572,6573,6574,6576,6578,6579,6598];
    private Cn115TitleUseRuleset? extraRules;
    private Cn115TitleUseProgress? extraProgress;
    private Cn115TitleUseProjection? extraProjection;
    private readonly Dictionary<uint, (string Path,string Sha)> extraSources = new();
    public Cn115TitleUseRuleset? ExtraRuleset => extraRules;

    private void InitializeExtraUses()
    {
        extraRules = Cn115TitleUseRuleset.Compile(catalog,content,ExtraQuestIds);
        foreach(uint item in extraRules.Rules.SelectMany(rule=>rule.Targets).Distinct())
        {
            if(SourcePins.ContainsKey(item) || item==Cn115TitleSharedMaterialUse.Material)
                throw new InvalidDataException("Extra title source overlaps an existing profile");
            var record=content.FindStackable(checked((int)item));
            // An absent main-PVF item has no usable route. Its title's other listed sources remain valid.
            if(record is null) continue;
            if(record.Id!=item || !record.Path.StartsWith("stackable/",StringComparison.Ordinal)
                || record.Sha256.Length!=64 || record.Sha256.Any(c=>!Uri.IsHexDigit(c)))
                throw new InvalidDataException("Extra title source identity is invalid");
            extraSources.Add(item,(record.Path,record.Sha256));
        }
        if(extraSources.Count==0) throw new InvalidDataException("Extra title sources absent");
    }

    private void BindExtraUses(Cn115TitleMoveCandidateStore store)
    {
        if(extraRules is null)return;
        var bound=Cn115TitleUseRuleset.Compile(catalog,content,ExtraQuestIds);
        if(bound.Hash!=extraRules.Hash)throw new InvalidDataException("Extra title catalog changed");
        extraProjection=new Cn115TitleUseProjection(factory,extraRules);
        extraProgress=new Cn115TitleUseProgress(factory,store,extraRules,new[]{
            new Cn115TitleUseAdapter(ExtraOrdinaryAdapter,1,extraSources.Keys.ToArray()),
            new Cn115TitleUseAdapter(ExtraBridgeAdapter,1,extraSources.Keys.ToArray()),
            new Cn115TitleUseAdapter(ExtraLotteryAdapter,1,extraSources.Keys.ToArray()),
            new Cn115TitleUseAdapter(ExtraBoosterAdapter,1,extraSources.Keys.Where(id=>id==2600021u).ToArray()),
            new Cn115TitleUseAdapter(ExtraFatigueAdapter,1,extraSources.Keys.Where(id=>id==2600026u).ToArray()),
            new Cn115TitleUseAdapter(ExtraTeleportAdapter,1,extraSources.Keys.Where(id=>id==PvfAlchemyTeleportPotion.Item).ToArray())});
    }

    private InventoryUseOptIn? ExtraMarker(string adapter,int revision,uint item,PvfContentRecord source)
    {
        if(!extraSources.TryGetValue(item,out var pin))return null;
        RequireCoveredOperationReady();
        if(revision!=1 || adapter is not (OrdinaryAdapter or BridgeAdapter or ExtraLotteryAdapter or ExtraFatigueAdapter or ExtraBoosterAdapter or ExtraTeleportAdapter)
            || source.Id!=item || source.Path!=pin.Path || !source.Sha256.Equals(pin.Sha,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Extra title use source or adapter changed");
        if (adapter == ExtraLotteryAdapter && PvfStackableInventoryRules.Read(source).Type != PvfLotteryTable.Type)
            throw new InvalidDataException("Extra lottery title source has wrong PVF type");
        if(adapter==ExtraTeleportAdapter)
        {
            if (PvfAlchemyTeleportPotion.Read(source) is null) throw new InvalidDataException("Teleport title source outside pinned profile");
            return new InventoryUseOptIn(ExtraTeleportAdapter,revision);
        }
        if(adapter==ExtraFatigueAdapter && item!=2600026u)throw new InvalidDataException("Fatigue title source outside pinned profile");
        if (adapter == ExtraBoosterAdapter)
        {
            if (item != 2600021u || source.Path != "stackable/professional/potion/nostrum_mentalstimulus.stk"
                || !source.Sha256.Equals("c02920efdd9ee27406a53557fd6a13d7be64ec375c0bc92d4e40dcfdb12ad99b", StringComparison.OrdinalIgnoreCase)
                || PvfStackableInventoryRules.Read(source).Type != "[booster]")
                throw new InvalidDataException("Alchemy box title profile changed");
            return new InventoryUseOptIn(ExtraBoosterAdapter, revision);
        }
        return new InventoryUseOptIn(adapter==ExtraFatigueAdapter?ExtraFatigueAdapter:adapter==ExtraLotteryAdapter?ExtraLotteryAdapter:adapter==OrdinaryAdapter?ExtraOrdinaryAdapter:ExtraBridgeAdapter,revision);
    }

    private Cn115TitleUseCommitView? ReadExtraCommitted(long account,long character,string operationKey,byte[] identity)
    {
        if(extraRules is null)return null;
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=factory.DatabasePath,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
        db.Open();
        using(var setup=db.CreateCommand()){setup.CommandText="PRAGMA query_only=ON; PRAGMA busy_timeout=5000;";setup.ExecuteNonQuery();}
        using var tx=db.BeginTransaction(deferred:true);
        uint item;int level;
        using(var command=db.CreateCommand())
        {
            command.Transaction=tx;
            command.CommandText="""
                SELECT r.request_hash,f.request_hash,f.fact_hash,f.adapter,f.adapter_revision,f.item_id,f.ruleset_hash,f.actor_level
                FROM character_item_use r JOIN title_use_fact f USING(character_id,operation_key)
                JOIN character c ON c.character_id=f.character_id
                WHERE c.account_id=$a AND f.character_id=$c AND f.operation_key=$k
                """;
            command.Parameters.AddWithValue("$a",account);command.Parameters.AddWithValue("$c",character);command.Parameters.AddWithValue("$k",operationKey);
            using var reader=command.ExecuteReader();
            if(!reader.Read() || reader.GetString(3) is not (ExtraOrdinaryAdapter or ExtraBridgeAdapter or ExtraLotteryAdapter or ExtraFatigueAdapter or ExtraBoosterAdapter))return null;
            byte[] hash=SHA256.HashData(identity);
            item=checked((uint)reader.GetInt64(5));level=reader.GetInt32(7);
            if(!reader.GetFieldValue<byte[]>(0).AsSpan().SequenceEqual(hash)
                || !reader.GetFieldValue<byte[]>(1).AsSpan().SequenceEqual(hash)
                || reader.GetFieldValue<byte[]>(2).Length!=32 || reader.GetInt64(4)!=1
                || !extraSources.ContainsKey(item) || reader.GetString(6)!=extraRules.Hash)
                throw new InvalidDataException("Extra title committed receipt/fact mismatch");
        }
        var matching=extraRules.Rules.Where(rule=>rule.Targets.Contains(item)&&level>=rule.MinimumLevel&&level<=rule.MaximumLevel).ToArray();
        var completed=new List<Cn115TitleUseRule>();
        foreach(var rule in matching)
        {
            using var command=db.CreateCommand();command.Transaction=tx;
            command.CommandText="SELECT ruleset_hash,item_id FROM title_use_complete WHERE character_id=$c AND quest_id=$q AND completing_operation_key=$k";
            command.Parameters.AddWithValue("$c",character);command.Parameters.AddWithValue("$q",rule.QuestId);command.Parameters.AddWithValue("$k",operationKey);
            using var reader=command.ExecuteReader();
            if(reader.Read())
            {
                if(reader.GetString(0)!=rule.Hash || reader.GetInt64(1)!=rule.RewardItem)
                    throw new InvalidDataException("Extra title completion identity mismatch");
                completed.Add(rule);
            }
        }
        tx.Commit();
        var states=matching.Select(rule=>extraProjection!.Read(account,character,checked((uint)rule.QuestId)))
            .Where(state=>state is not null).Select(state=>state!).ToArray();
        return new Cn115TitleUseCommitView(states,completed.Count>0,completed);
    }
}
