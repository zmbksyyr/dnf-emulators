#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal static partial class AeternaCN
{
    // The offline channel keeps its previously displayed points while the player walks
    // between regions. A town refresh is not a new random draw.
    internal sealed class View(int character)
    {
        internal ushort PendingSlot;
        internal CharRow? PendingOwner;
        internal DateTimeOffset PendingAdmission;
        internal Disguise? CurrentDisguise,PendingDisguise;
        internal readonly int Character=character;
        internal uint Shown=uint.MaxValue;
        internal int Revision=-1;
        internal long RefreshAfter;
        internal int HardUntil;
        internal long OnlineFrom=-1;
        internal long SampleAt=long.MaxValue;
        internal int DailyAnchor;
        internal bool OnlineFull;
        internal AeternaCollection? LastBook;
        internal (int Slot,int Amount,long Time)? LastCatalyst;
    }

    internal sealed class Run
    {
        internal readonly int Character;
        internal readonly string Account;
        internal readonly string Token=Guid.NewGuid().ToString("N");
        internal readonly Encounter Pick;
        internal readonly Maze Route;
        internal readonly SirocoQuestChain.Layout Layout;
        private readonly (ushort Actor,uint Code,byte Level,byte Kind,byte Special,byte Sub)[] _terminal;
        private long _deadline;
        private bool _cleared;
        internal bool Warned;

        internal GameSession[] Group=[];
        internal ushort[] Roster=[];
        private static SirocoQuestChain.Room? Current(SirocoQuestChain.Layout route, GameSession s) =>
            (uint)s.Room<route.Rooms.Length && route.Rooms[s.Room].Id==s.MapId ? route.Rooms[s.Room] : null;
        internal Run(CharRow row,Encounter pick,Maze? shared=null)
        {
            Character=row.Id;
            Account=row.AccountId;
            Pick=pick;
            Route=shared ?? pick.Arena.Routes[Random.Shared.Next(pick.Arena.Routes.Length)];
            Layout=Route.Layout(pick.Arena);
            // [mob list] default contains the ordered event-position indices. Boss rooms
            // instead have the single fixed [boss] placement in the actual MAP.
            _terminal=pick.Group.Target!=0 ?
                [((ushort)403,pick.Group.Target,(byte)100,(byte)3,(byte)0,(byte)255)] :
                pick.Group.Actors.Select((code,i)=>
                    (checked((ushort)(403+i)),code,(byte)100,(byte)0,(byte)0,(byte)255)).ToArray();
        }

        internal void Begin() { if(_deadline==0)_deadline=Environment.TickCount64+Pick.Arena.Seconds*1000L; }
        internal bool Expired => !_cleared && _deadline!=0 && Environment.TickCount64>=_deadline;
        internal bool Matches(GameSession s) =>
            s.Expedition==this && s.Selected?.Id==Character && s.Account==Account && s.SpecialRunKind==0 &&
            s.ActiveDungeonRoute==Layout && s.DungeonId==Pick.Arena.Id &&
            s.DungeonDifficulty==Pick.Arena.Difficulty && Current(Layout,s)!=null;

        private bool Active(GameSession s,bool allowDead=false) => Matches(s) && s.Phase=="Dungeon" &&
            !s.SettlementPublished && !s.SettlementStarted && (allowDead || !s.PlayerDead) && !_cleared &&
            _deadline!=0 && !Expired && CharStore.ExpeditionPaid(s.Selected!,this);

        internal bool CanUseSupply(GameSession s)=>Active(s);
        internal bool CanPickUp(GameSession s,uint key) =>
            Matches(s) && s.Phase=="Dungeon" && !s.PlayerDead && !Expired &&
            ((_cleared && s.SettlementStarted && s.Op31Sent) || CharStore.ExpeditionPaid(s.Selected!,this)) &&
            s.GroundDrops.TryGetValue(key,out var drop) && drop.Map==s.MapId;

        internal bool CanMove(GameSession s,SirocoQuestChain.Room target) =>
            Active(s,true) && Route.Connects(s.MapId,target.Id) &&
            (Pick.Group.Target!=0 || s.MapId==Route.Start && target.Id==Route.Final);

        internal (ushort,uint,byte,byte,byte,byte)[] Placements(uint map) =>
            map==Route.Final ? _terminal : [];

        internal byte[] Map(GameSession s)
        {
            var cell=Current(Layout,s)!;
            s.KilledByMap.TryGetValue(s.MapId,out var dead);
            var data=Packets.StartMap(s.MapId,523124044u,dead,placements:Placements(s.MapId));
            data[0]=cell.X; data[1]=cell.Y;
            return data;
        }

        internal bool CanDefeat(GameSession s,uint actor,bool mirrored=false) => Active(s,mirrored) && s.MapId==Route.Final &&
            _terminal.Any(e=>e.Actor==actor) &&
            (!s.KilledByMap.TryGetValue(s.MapId,out var killed) || !killed.Contains(actor));

        internal void Defeated(GameSession s)
        {
            // Latch a timely last kill. Packet processing and choosing a free card
            // after the timer expires must not turn a real victory into a retreat.
            if(Matches(s) && s.MapId==Route.Final && _terminal.Length>0 &&
                s.KilledByMap.TryGetValue(s.MapId,out var dead) && _terminal.All(m=>dead.Contains(m.Actor)))
                _cleared=true;
        }

        internal bool Won(GameSession s) => _cleared && Matches(s) && s.Phase=="Dungeon" &&
            s.MapId==Route.Final && CharStore.ExpeditionPaid(s.Selected!,this);

        // secretshop.etc explicitly lists Talin for 59 of the 60 arenas.
        // She is an [item shop] NPC. Only the current clear can expose her stock.

    }
}
