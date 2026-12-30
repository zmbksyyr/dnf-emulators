#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115DesktopServices(PvfDesktopCatalog catalog,SqliteReturnSystemStore store,Cn115ShopInventory delivery,SqliteCharacterStore characters,IProtocolLog log)
{
    public PvfDesktopCatalog Catalog { get; }=catalog??throw new ArgumentNullException(nameof(catalog));
    readonly SqliteReturnSystemStore durable=store??throw new ArgumentNullException(nameof(store));
    readonly Cn115ShopInventory planner=delivery??throw new ArgumentNullException(nameof(delivery));
    readonly SqliteCharacterStore characterStore=characters??throw new ArgumentNullException(nameof(characters));
    readonly IProtocolLog protocolLog=log??throw new ArgumentNullException(nameof(log));

    public CharacterRecord GetCharacter(long account,long character)=>characterStore.Find(account,character)??throw new InvalidDataException("Selected character is not owned by this account");

    IReadOnlyList<MailAttachment> Plan(IReadOnlyList<(uint Item,uint Count)> rewards)
    {
        Cn115StackGrantPlanner.Plan? plan=planner.Plan(Array.Empty<InventoryItemRecord>(),rewards.Select(r=>(r.Item,r.Count)).ToArray());
        if(plan is null||plan.NewItems.Length!=rewards.Count)throw new InvalidDataException("Desktop PVF reward cannot be delivered");
        return plan.NewItems.Select(row=>new MailAttachment(row.Item,planner.Stackable(row.Item) is null?1u:System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(6)),row.State,row.Sockets,row.Auxiliary)).ToArray();
    }

    public SqliteReturnSystemStore.Growth ClaimGrowth(CharacterRecord character,uint option,long now)
    {
        PvfDesktopCatalog.GrowthRules r=Catalog.Growth;
        if(character.Level<r.JoinableLevel)throw new InvalidDataException("Growth event level gate failed");
        // [SERVER_POLICY] The current XUI/IDA exposes modes 0..2 but not a claim-result mapping.
        // The pinned PVF item rows are applied verbatim: mode 0=event box, mode 1=upgrade row, mode 2=unlimited row.
        var item=option switch
        {
            0=>(r.BoxItem,1u,0),
            1=>(r.UpgradeItem,checked((uint)r.UpgradeValue),0),
            2=>(r.UnlimitedItem,checked((uint)r.UnlimitedValue),0),
            _=>throw new InvalidDataException("Unknown growth receive mode")
        };
        var state=durable.ClaimGrowth(character.AccountId,character.Id,Catalog.SourceFingerprint,(int)option,item.Item3,Plan(new[]{(item.Item1,item.Item2)}),now);
        protocolLog.Write(ProtocolLogLevel.Info,"DESKTOP-GROWTH",$"claim committed character={character.Id} option={option} points={state.Points}",null);
        return state;
    }

    public bool RecordGrowthClear(long account,long character,byte level,string runId,long now)
    {
        PvfDesktopCatalog.GrowthRules r=Catalog.Growth;
        if(level<r.JoinableLevel)return false;
        bool awarded=durable.RecordGrowthClear(account,character,Catalog.SourceFingerprint,runId,now,r.DailyClearLimit,r.MaxPoints);
        protocolLog.Write(ProtocolLogLevel.Info,"DESKTOP-GROWTH",$"server clear receipt character={character} awarded={awarded}",null);
        return awarded;
    }

    public SqliteReturnSystemStore.ReturnState OpenReturn(long account,long character,long now)
    {
        PvfDesktopCatalog.ReturnRules r=Catalog.Return;
        long duration=checked((long)r.BenefitPeriod);
        SqliteReturnSystemStore.ReturnState state=durable.Enroll(account,character,r.Edition,r.Missions.Select(m=>m.Id).ToArray(),Plan(r.Welcome),now,(int)duration);
        protocolLog.Write(ProtocolLogLevel.Info,"DESKTOP-RETURN",$"window opened account={account} character={character} missions={state.Missions.Count} expires={state.Expires}",null);
        return state;
    }

    public byte[] ReturnSnapshot(long account,long now)
    {
        var state=durable.ReadReturn(account,Catalog.Return.Edition);
        byte[] body=new byte[12];
        if(state is null)return body;
        body[0]=(byte)(state.Expires>now?1:0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4),checked((uint)state.Missions.Count));
        body[8]=(byte)(state.Welcome?1:0);
        return body;
    }
}
