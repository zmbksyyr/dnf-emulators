using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

internal sealed class Cn110TunerBattle
{
    internal sealed record Participant(GameConnectionState Connection, CharacterRecord Player, QuestAdventureState State,
        LogicalSession.IdentityStamp Identity)
    {
        internal bool EntrySent { get; set; }
        internal bool Current => !Connection.StreamBroken && !Connection.Disconnected.IsCancellationRequested && Connection.Session.Owns(Identity)
            && ReferenceEquals(Connection.QuestAdventure,State);
    }

    internal List<Participant> Members { get; } = new();
    internal ConcurrentDictionary<(int Room,int Layer,ushort Actor),byte[]> Deaths { get; } = new();
}
