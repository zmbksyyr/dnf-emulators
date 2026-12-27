using System;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;
public sealed partial class GameServer
{
    // Display-only PVF variants. Never store these in equipment or inventory.
    private static uint GaleDisplay(int slot,uint item) => (slot,item) switch
    {
        (0,412550318)=>412550990, (2,412570182)=>412570990,
        (3,412500277)=>412500990, (4,412510243)=>412510990,
        (5,412540248)=>412540990, (6,412520229)=>412520990,
        (7,412530208)=>412530990, _=>item
    };

    private static bool GaleActive(GameSession s) =>
        s.Selected is {Job:11} row && s.Phase is "Dungeon" or "DungeonSelect" &&
        s.GaleBuff==(row.Id,s.DungeonEnteredAt) && s.DungeonEnteredAt!=default &&
        UniqueAvatars.Equipped(row)==(8,1040);

    private static int GaleSkill(int grow) => (grow & 15) switch
    {
        1=>14, 2=>76, 3=>32, 4=>84, 5=>281, _=>0
    };

    private async Task HandleGaleBuffAsync(Stream stream,GameSession s,byte[] body)
    {
        if(s.Phase!="Dungeon" || s.Selected is not {Job:11} row || s.PlayerDead ||
           s.DungeonEnteredAt==default || s.GaleBuff==(row.Id,s.DungeonEnteredAt) ||
           !CurrentPlayer(s) || IsDuelChannel(s) || body.Length<15 || (body.Length-15)%161!=0) return;
        int expected=GaleSkill(CharStore.GetGrowType(row));
        if(expected==0 || !SkillsForClient(s).TryGetValue(expected,out var skill) ||
           skill.Level<1 || UniqueAvatars.Equipped(row)!=(8,1040)) return;
        // C2S 38 has a one-byte prefix before the little-endian skill ID.
        int id=System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1,2));
        _log.Write($"DIAG gale38 char={row.Id} skill={id} expected={expected}");
        if(id!=expected)return;
        s.GaleBuff=(row.Id,s.DungeonEnteredAt);
        // Use the normal dungeon equipment refresh. A scene summary here can recreate the player.
        byte[] detail=DungeonUserInfo549For(s);
        await SendSelfActorAsync(stream,s,detail,"gale-buff549");
        _log.Write($"DIAG gale-buff char={row.Id} skill={id} dungeon={s.DungeonId}");
        if(s.PartyId==0)return;
        foreach(var (account,character) in _parties.Members(s.PartyId))
            if(character!=row.Id && _online.TryGetValue((int)character,out var p) &&
               p.Account==account && CurrentPlayer(p) && p.PartyId==s.PartyId && p.GamePort==s.GamePort &&
               p.Phase=="Dungeon" && p.MapId==s.MapId && p.DungeonId==s.DungeonId && p.Stream!=null)
                await SendToSessionAsync(p,0,2,detail,"peer-gale-buff549");
    }
}
