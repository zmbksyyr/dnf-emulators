using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
namespace FreshRoot;

// Online session only. The character record and stored equipment never carry these values.
internal readonly record struct TestCombatSettings(int Character,bool Protect,int Power)
{
    internal bool Enabled=>Protect || Power>1;
}
public sealed partial class GameServer
{
    private static TestCombatSettings ActiveCombatTest(GameSession s)
        => s.CannonPowerUntil>Environment.TickCount64 && s.CannonPowerMap==s.MapId &&
           s.Phase=="Dungeon" && s.Sirocco!=null && s.Selected?.Id==s.CannonPowerCharacter
           ? new(s.CannonPowerCharacter,s.CombatTest.Character==s.CannonPowerCharacter && s.CombatTest.Protect,200)
           : s.CombatTest.Enabled && s.Selected is {} c && s.CombatTest.Character==c.Id &&
           c.AccountId==s.Account && s.Phase is "Dungeon" or "DungeonSelect" &&
           s.DungeonId!=0 && !IsDuelChannel(s) ? s.CombatTest : default;

    private static void ProjectTestProtection(byte[] detail)
    {
        // N2 Mode1: HP is U32 in tenths. Leave town stats and all MP fields alone.
        BitConverter.GetBytes(6000000u).CopyTo(detail,40);
        BitConverter.GetBytes((ushort)30000).CopyTo(detail,104); // HP regen
    }

    private static ushort BoostedBase(ushort value,int power)
        => (ushort)Math.Max((int)value,Math.Min(60000,value*power));

    private static void ProjectTestBase(byte[] detail,int power)
    {
        foreach(int offset in new[]{48,52})
            BitConverter.GetBytes(BoostedBase(BitConverter.ToUInt16(detail,offset),power)).CopyTo(detail,offset);
    }

    private static void ProjectTestPower(CharRow row,IReadOnlyList<(int Slot,uint Item)> gear,
        Dictionary<int,CharStore.CraftState> craft,int power)
    {
        // The V34 base stat fields are U16 tenths. Add the surplus using only
        // temporary worn amplification rows (books 1184 STR, 1185 INT).
        var stats=CharacterStats.ComputeBase(row.Job,row.Level,CharStore.GetGrowType(row));
        int str=(int)Math.Round((stats.Strength*power-BoostedBase(stats.Strength,power))/10.0);
        int intel=(int)Math.Round((stats.Intelligence*power-BoostedBase(stats.Intelligence,power))/10.0);
        foreach(var (slot,item) in gear.Where(x=>x.Item!=0 && x.Slot is >=11 and <=23 and not 17).OrderBy(x=>x.Slot)){
            int key=65536+slot;
            var old=craft.GetValueOrDefault(key);
            if(old==null || old.Item!=item)old=new(item);
            // Keep cursed and non-offensive dimensional bonuses intact.
            if(old.Type is not (0 or 3 or 4))continue;
            int type=old.Type!=0?old.Type:str>=intel?3:4;
            int amount=Math.Clamp(type==3?str:intel,0,Math.Max(0,30000-old.Value));
            if(amount==0)continue;
            craft[key]=old with { Type=type,Value=old.Value+amount };
            if(type==3)str-=amount;else intel-=amount;
            if(str==0 && intel==0)break;
        }
    }

    private async Task TestRestoreLifeAsync(GameSession s)
    {
        // Scripted lethal damage can ignore max HP. Restore immediately,
        // without spending a coin, advancing raid counters or wearing gear.
        s.PlayerDead=false;
        await PublishPlayerLifeAsync(s);
        _log.Write($"TEST combat-restore char={s.Selected.Id} map={s.MapId}");
    }

    private async Task RefreshCombatTestAsync(GameSession s)
    {
        var detail=DungeonUserInfo549For(s);
        await SendSelfActorAsync(s.Stream,s,detail,"test-combat-detail");
        if(s.PartyId==0)return;
        foreach(var peer in SpecialMembers(s).Where(p=>p!=s && p.Phase=="Dungeon" &&
            p.DungeonId==s.DungeonId && p.MapId==s.MapId))
            await SendToSessionAsync(peer,0,2,detail,"test-combat-peer-detail");
    }

    public async Task<object> TestCombatAsync(int charId,bool? protect=null,int power=1)
    {
        if(power is not (1 or 10 or 50 or 100 or 200))
            throw new InvalidDataException("倍率无效，请刷新后重试。");
        await _testCommandGate.WaitAsync();
        try{
            if(!_online.TryGetValue(charId,out var s) || !CurrentPlayer(s) ||
               s.Selected.Id!=charId || s.Stream==null)
                throw new InvalidDataException("角色已离线，请刷新角色列表。");
            if(IsDuelChannel(s))throw new InvalidDataException("决斗场不允许开启测试效果。");
            if(protect.HasValue){
                if(s.Phase is not ("Town" or "Dungeon"))
                    throw new InvalidDataException("正在加载，请稍后重试。");
                var previous=s.CombatTest;
                s.CombatTest=new(charId,protect.Value,power);
                try{
                    if(s.Phase=="Dungeon" && s.DungeonId!=0 && !s.SettlementStarted){
                        if(previous!=s.CombatTest)await RefreshCombatTestAsync(s);
                        if(protect.Value && s.PlayerDead)await TestRestoreLifeAsync(s);
                    }
                }catch{ s.CombatTest=previous;throw; }
                _log.Write($"TEST combat char={charId} protect={protect.Value} power={power} phase={s.Phase}");
            }
            var mode=s.CombatTest.Character==charId?s.CombatTest:default;
            return new {charId,protect=mode.Protect,power=Math.Max(1,mode.Power),active=ActiveCombatTest(s).Enabled&&!s.SettlementStarted};
        }finally{_testCommandGate.Release();}
    }
}
