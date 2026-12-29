#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110DiregieSingleAwardsR1740(
    PvfRaidRewardsCatalog catalog, SqliteSpecialDungeonStore runs,
    SqliteInventoryStore inventory, Cn115ContentRewards rewards,
    Func<DungeonAccessSettings>? access = null)
{
    public const int Raid = PvfDiregieCatalog.RaidId;
    public sealed record FrozenDraw(string Run,string RewardRules,SpecialDungeonOwner Owner,
        RaidRules.Reward[] Cards,Cn115ContentRewards.Draw[] Items);

    private RaidRules.Reward[] Rows() => catalog.ModernPhase(Raid,"normal",0);

    public FrozenDraw Freeze(SpecialDungeonOwner actor,string runId,Random random)
    {
        PartyRunSnapshotR1725 snapshot=Require(actor,runId,true);
        byte[]? saved=runs.PartyRewardDrawR1730(actor,runId);
        if(saved!=null)return Read(actor,runId,saved);
        RaidRules.Reward[] rows=Rows();
        RaidRules.Reward[] cards=PvfRaidRewardsCatalog.RollCards(rows,random);
        var requests=cards.Select(card=>new Cn115ContentRewards.Request(
            checked((uint)card.Recipe),1,card.Kind)).ToArray();
        var items=rewards.ResolveOwned(actor.Account,actor.Character,requests,random,
            checked((uint)catalog.Definitions[Raid].RepresentativeDungeon),0);
        var draw=new FrozenDraw(runId,catalog.Fingerprint,actor,cards,items);
        byte[] encoded=JsonSerializer.SerializeToUtf8Bytes(draw);
        byte[] identity=Encoding.UTF8.GetBytes(
            $"{snapshot.RunId}|{snapshot.RulesHash}|{catalog.Fingerprint}|{actor.Account}|{actor.Character}");
        if(!runs.FreezePartyRewardDrawR1730(actor,runId,identity,encoded))
            encoded=runs.PartyRewardDrawR1730(actor,runId)??throw new InvalidOperationException("Diregie reward draw conflicted");
        return Read(actor,runId,encoded);
    }

    public SpecialDungeonCommitResult? Settle(SpecialDungeonOwner actor,string runId,DateTimeOffset now,Random random)
    {
        FrozenDraw draw=Freeze(actor,runId,random);
        var delivery=rewards.AllocateWithMail(inventory.List(actor.Account,actor.Character),draw.Items,
            rewards.AvatarLastSlot(actor.Account,actor.Character));
        if(delivery==null)return null;
        uint goldBefore=checked((uint)inventory.Gold(actor.Account,actor.Character));
        if((ulong)goldBefore+delivery.Direct.Gold>uint.MaxValue)return null;
        DungeonAccessSettings currentAccess = access?.Invoke() ?? new DungeonAccessSettings();
        int clearLimit = currentAccess.IgnoreRewardLimits ? int.MaxValue : currentAccess.WeeklyLimit(1);
        int rewardLimit = currentAccess.RewardLimit(1);
        string week=DazzlementStash.Week(now);
        int clear=runs.Usage(actor.Account,actor.Character,Cn110DiregieSinglePlayableR1740.Content,week,"clear",-1);
        int reward=runs.Usage(actor.Account,actor.Character,Cn110DiregieSinglePlayableR1740.Content,week,"reward",-1);
        if(clear>=clearLimit||reward>=rewardLimit)return null;
        long sent=now.ToUnixTimeSeconds();
        Guid mail=new(SHA256.HashData(Encoding.UTF8.GetBytes($"diregie-single-mail:{runId}:{actor.Character}")).AsSpan(0,16));
        var economy=new SpecialDungeonEconomy(actor,goldBefore,0,delivery.Direct.Gold,
            Array.Empty<EquipmentMaterialConsumption>(),Array.Empty<EquipmentSharedConsumption>(),
            delivery.Direct.Inventory.NewItems,delivery.Direct.Inventory.Updates,
            [new SpecialDungeonUsage(week,"clear",-1,1,clearLimit,clear),new SpecialDungeonUsage(week,"reward",-1,1,rewardLimit,reward)])
        {Mail=delivery.Mail.Length==0?null:new SpecialDungeonMail(mail,"狄瑞吉单人攻坚奖励",sent,checked(sent+2592000),delivery.Mail)};
        return Cn110PartyMemberEconomyR1725.CommitReward(runs,inventory,actor,runId,
            SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(draw)),[1],[economy]);
    }

    public Cn115RaidAwards.Draw Projection(FrozenDraw draw)=>new(
        Guid.ParseExact(draw.Run,"N"),Raid,"normal",0,draw.RewardRules,
        [new Cn115RaidAwards.MemberDraw(draw.Owner,0,draw.Cards,draw.Items)]);

    public bool Committed(SpecialDungeonOwner actor,string runId)
    {
        PartyRunSnapshotR1725 snapshot=runs.PartySnapshotR1725(actor,runId)??throw new InvalidDataException("Missing Diregie run");
        PartyRunMemberR1725 member=snapshot.Members.SingleOrDefault(row=>row.Owner==actor)??throw new InvalidDataException("Missing Diregie owner");
        if(snapshot.Content!=Cn110DiregieSinglePlayableR1740.Content)
            throw new InvalidDataException("Diregie reward is not ready");
        if(member.RewardCommitted)
            return true;
        if(!member.Cleared)
            throw new InvalidDataException("Diregie reward is not ready");
        return false;
    }

    public bool Delivered(SpecialDungeonOwner actor,string runId,string phase,byte[] identity)=>
        runs.FindReceipt(actor.Account,actor.Character,runId,
            SqliteSpecialDungeonStore.PartyMemberKeyR1725(phase,actor.Character),identity)!=null;

    public bool ConfirmDelivery(SpecialDungeonOwner actor,string runId,string phase,byte[] identity)=>
        runs.AcknowledgePartyMemberR1725(actor,runId,phase,identity,[1]);

    private FrozenDraw Read(SpecialDungeonOwner actor,string runId,byte[] bytes)
    {
        FrozenDraw draw=JsonSerializer.Deserialize<FrozenDraw>(bytes)??throw new InvalidDataException("Missing Diregie reward draw");
        if(draw.Run!=runId||draw.Owner!=actor||draw.RewardRules!=catalog.Fingerprint)throw new InvalidDataException("Diregie reward draw differs");
        RaidRules.Reward[] rows=Rows();
        if(draw.Cards.Length is <1 or >2||draw.Cards.Any(card=>!rows.Contains(card))||
            draw.Items.Any(item=>!draw.Cards.Any(card=>card.Kind==item.Kind)))throw new InvalidDataException("Unowned Diregie reward card");
        Cn115ContentRewards.Validate(draw.Items);return draw;
    }

    private PartyRunSnapshotR1725 Require(SpecialDungeonOwner actor,string runId,bool cleared)
    {
        var snapshot=runs.PartySnapshotR1725(actor,runId)??throw new InvalidDataException("Missing Diregie run");
        var member=snapshot.Members.SingleOrDefault(row=>row.Owner==actor)??throw new InvalidDataException("Missing Diregie owner");
        if(snapshot.Content!=Cn110DiregieSinglePlayableR1740.Content||snapshot.Closed||!member.Active||cleared&&!member.Cleared)
            throw new InvalidDataException("Diregie reward is not ready");
        return snapshot;
    }
}

public sealed partial class Cn115RaidProjection
{
    public byte[][] DiregieSingleCardsR1740(Cn115RaidAwards.Draw draw)
    {
        if(draw.Raid!=PvfDiregieCatalog.RaidId||draw.Members.Length==0)throw new InvalidDataException("Invalid Diregie card draw");
        byte[][] cards=Cards(draw);
        return [cards[0],cards[1],RaidRewardCn115.Encode(13,options.CardNativeValue,Array.Empty<RaidRewardCn115.Member>())];
    }
}

public sealed partial class Cn115RaidPreparation
{
    private Cn110DiregieSingleAwardsR1740? DiregieSingleAwardsR1740 { get; set; }
}
