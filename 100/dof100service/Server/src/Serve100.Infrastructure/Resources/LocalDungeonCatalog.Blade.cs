using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    internal LocalDungeonDefinition BladeArea(uint id)
    {
        int stage=checked((int)(id-400001401))%10+1;
        var paths=BladeDungeonResources.Paths(id);
        string text=resources.ReadText(paths.Dungeon,Budget);
        // 只有第 1、6 阶段列出各自五档，其他阶段以 parent 和 next level 标识其位置。
        long parent=id-(stage-1)%5;
        if(Scalar(text,"difficulty another dungeon parent",-1)!=parent
            ||Scalar(text,"difficulty another dungeon next level",0)!=(stage==10?-1L:id+1L)
            ||id==parent&&!Numbers(Section(text,"difficulty another dungeon")).SequenceEqual(Enumerable.Range(0,5).Select(i=>parent+i))
            ||Scalar(text,"limit party count",0)!=1||Section(text,"dungeon type").Trim().Trim('`')!="character growth event dungeon")
            throw new InvalidDataException($"Blade stage {id} identity or solo requirement changed");
        // 此处的 [difficulty dropitem list] 只有一行预览道具，不能按普通副本的五档奖励解析。
        text=Regex.Replace(text,@"(?s)\[difficulty dropitem list\].*?\[/difficulty dropitem list\]","");
        var monsters=resources.ReadIndex("monster",Budget);var aics=resources.ReadIndex("aicharacter",Budget);
        var d=ParseDefinition(id,text,map=>resources.ReadDungeonMapText(paths.Room(map),Budget),
            code=>monsters.Entries.ContainsKey(code),0,true,code=>aics.Entries.ContainsKey(code));
        if(d is not {MinimumLevel:17}||!d.Rooms.Any(r=>d.IsBossRoom(r)&&r.Monsters.Any(m=>m.Type==3&&!m.Dummy)))
            throw new InvalidDataException("Blade stage requires its declared combat boss");
        return d with {PartyLimit=1,EventDungeon=true,UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false};
    }
    private ImmutableArray<uint> BladeSelectors(int gate,LocalCharacter character)
    {
        if(character.Town is not (132 or 133)||!LocalBladeStory.AllowsTown(character,character.Town)
            ||quests?.Get((ushort)(12443+gate-320))
            is not {Kind:LocalQuestKind.HuntMonster,UnsupportedReason:null} guide)return [];
        return guide.DestinationDungeons.Select(id=>(uint)id).ToImmutableArray();
    }
}
