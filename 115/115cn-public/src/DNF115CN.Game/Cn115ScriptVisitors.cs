#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// A local session owns one set of Lua actors. Reuse the normal visitor projection
// and party directory. Never create a saved character or grant items to a player.
public sealed partial class Cn115TownPresence
{
    public ModBridge? ScriptBridge { private get; set; }
    private ScriptView? scripts;

    private sealed class ScriptView(Projection viewer, LogicalSession.IdentityStamp owner)
    {
        public readonly Projection Viewer = viewer;
        public readonly LogicalSession.IdentityStamp Owner = owner;
        public readonly List<Guest> Guests = [];
        public long NextTick;
        public string? PlayerName;
        public bool Dirty;
    }

    private sealed class ScriptSeat(ModRobot profile, int ordinal)
    {
        public readonly ModRobot Profile = profile;
        public readonly int Side = ordinal % 2 == 0 ? 1 : -1;
        public (uint Town, uint Area) Place = (profile.Town, profile.Area);
        public string? Travel;
        public int Distance;
        public long NextSpeech;
        public bool Joined, Started, Disabled, Arrived;
        public readonly Queue<(string Text, byte Type)> Chats = new();
        public bool Here(uint town, uint area) => Joined || Travel != null || Place == (town, area);
    }

    private void PrepareScripts(Projection viewer, LogicalSession.IdentityStamp owner, TownBotLoadout[] invited,
        HashSet<string> names, HashSet<long> occupied, Func<int> allocate, string playerName)
    {
        if (scripts is { } previous && previous.Viewer != viewer &&
            !previous.Viewer.Connection.Disconnected.IsCancellationRequested && !previous.Viewer.Connection.StreamBroken &&
            previous.Viewer.Connection.Session.Owns(previous.Owner)) return;
        if (scripts == null || scripts.Viewer != viewer || scripts.Owner != owner)
        {
            scripts = new(viewer, owner) { PlayerName = playerName };
            var gbk = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            foreach (var profile in ScriptBridge!.Robots)
            {
                var bot = invited.FirstOrDefault(b => b.ScriptKey == profile.Key);
                try
                {
                    if (bot == null)
                    {
                        var name = gbk.GetBytes(profile.Name);
                        if (name.Length is < 1 or > 12 || profile.Name.Any(char.IsControl) || !names.Add(profile.Name))
                            throw new InvalidDataException("Invalid or duplicate name");
                        int id = allocate();
                        if (id == 0) break;
                        var character = new CharacterRecord(id, owner.Account!.Value, -1, profile.Name, name,
                            profile.Job, profile.Growth, profile.Level, TutorialCompleted: true, Awakening: profile.Awakening,
                            TownId: profile.Town, AreaId: profile.Area, X: profile.X, Y: profile.Y, EquipmentSlots: 19);
                        bot = Inventory!.ScriptTownLoadout(character) with { ScriptKey = profile.Key };
                    }
                    scripts.Guests.Add(new Guest(bot, profile.X, profile.Y) { Script = new(profile, scripts.Guests.Count) });
                }
                catch (Exception e) when (e is InvalidDataException or ArgumentException or OverflowException or KeyNotFoundException)
                {
                    log.Write(ProtocolLogLevel.Warn, "MOD-TOWN", $"Profile skipped job={profile.Job} growth={profile.Growth}: {e.GetType().Name}");
                }
            }
            log.Write(ProtocolLogLevel.Info, "MOD-TOWN", $"Prepared {scripts.Guests.Count}/{ScriptBridge.Robots.Count} local visitors");
        }
        foreach (var g in scripts.Guests)
        {
            occupied.Add(g.Bot.Character.Id);
            names.Add(g.Bot.Character.Name);
        }
    }

    private Street RefreshScriptStreet(Projection viewer, Street street, TownBotLoadout[] invited, bool entered)
    {
        if (scripts is not { } view || view.Viewer != viewer || view.Owner != street.Owner) return street;
        var s = street.Scope;
        foreach (var g in view.Guests)
        {
            var mod = g.Script!;
            if (!mod.Started)
            {
                mod.Started = true;
                InvokeScript(view, g, "Start");
            }
            bool joined = invited.Contains(g.Bot);
            if (mod.Joined != joined)
            {
                mod.Joined = joined;
                if (!joined && viewer.VisibleCompanions.TryGetValue(g.Bot.Character.Id, out var last))
                    (g.X, g.Y) = (last.X, last.Y);
                InvokeScript(view, g, joined ? "OnPartyJoined" : "OnPartyLeft");
                view.Dirty = true;
            }
            if (entered && mod.Here(s.Town, s.Area))
            {
                if (mod.Place != (s.Town, s.Area)) SpawnNearby(g, street.AnchorX, street.AnchorY);
                mod.Place = (s.Town, s.Area);
                InvokeScript(view, g, "Enter");
            }
        }
        if (!entered && !view.Dirty) return street;
        view.Dirty = false;
        var visitors = street.Guests.Where(g => g.Script == null)
            .Concat(view.Guests.Where(g => g.Script!.Here(s.Town, s.Area))).ToArray();
        return street with { Guests = visitors, Cursor = 0 };
    }

    private static void SpawnNearby(Guest g, ushort x, ushort y)
    {
        g.X = (ushort)Math.Clamp(x + (x < 280 ? 1 : g.Script!.Side) * 230, 40, 60000);
        g.Y = y;
    }

    private bool InvokeScript(ScriptView view, Guest g, string callback, string? text = null, byte mode = 3)
    {
        var c = view.Viewer.Connection;
        var mod = g.Script!;
        if (mod.Disabled || ScriptBridge == null || !c.Session.Owns(view.Owner) ||
            c.QuestTownId is not uint town || view.Owner.Character is not long actor) return false;
        uint area = c.QuestTownArea;
        bool here = mod.Here(town, area);
        var player = new { actor, uid = actor, name = view.PlayerName, online = true, reachable = true, sameArea = here,
            inTown = true, inDungeon = false, inMyParty = mod.Joined,
            distance = here ? (int)Math.Sqrt(Math.Pow(c.QuestTownX - g.X, 2) + Math.Pow(c.QuestTownY - g.Y, 2)) : 0 };
        try
        {
            var reply = ScriptBridge.Call(mod.Profile.Key, callback, new
            {
                time = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), online = new[] { player },
                town = here ? town : mod.Place.Town, area = here ? area : mod.Place.Area,
                leaderActor = actor, inParty = mod.Joined, inDungeon = false,
                visit = mod.Travel is "escort" or "visit" ? new { target = actor, mode = mod.Travel, arrived = mod.Arrived } : null,
                @event = new { actor, player, name = view.PlayerName, text, mode, allowed = callback == "OnPartyInvite",
                    leaderActor = actor, deltaTime = 0.25 }
            });
            if (reply.Commands.Length != 0 || callback == "OnPartyInvite")
                log.Write(ProtocolLogLevel.Info, "MOD-TOWN",
                    $"actor={g.Bot.Character.Id} {callback} accepted={reply.Accepted} actions={string.Join(',', reply.Commands.Select(a => a.Kind))}");
            foreach (var action in reply.Commands)
            {
                switch (action.Kind)
                {
                    case "chat" or "party-chat" when !string.IsNullOrWhiteSpace(action.Text) && mod.Chats.Count < 8:
                        if (here && (action.Kind == "chat" || mod.Joined))
                            mod.Chats.Enqueue((action.Text, action.Kind == "chat" ? (byte)3 : (byte)4));
                        break;
                    case "visit" or "escort" when action.Target == actor && !mod.Joined:
                        if (!here) SpawnNearby(g, c.QuestTownX, c.QuestTownY);
                        mod.Place = (town, area);
                        mod.Travel = action.Kind;
                        mod.Arrived = false;
                        mod.Distance = Math.Clamp(action.Distance, 24, 400);
                        break;
                    case "follow" when action.Target == actor && mod.Joined:
                        mod.Travel = null; // the ordinary party formation owns movement
                        break;
                    case "stop-visit" or "idle":
                        mod.Travel = null;
                        mod.Place = (town, area);
                        break;
                    case "return-home":
                        mod.Travel = null;
                        view.Dirty = true;
                        mod.Place = (mod.Profile.Town, mod.Profile.Area);
                        (g.X, g.Y) = (mod.Profile.X, mod.Profile.Y);
                        break;
                }
            }
            if (here != mod.Here(town, area)) view.Dirty = true;
            return reply.Accepted == true;
        }
        catch (Exception e)
        {
            mod.Disabled = true;
            mod.Travel = null;
            log.Write(ProtocolLogLevel.Warn, "MOD-TOWN", $"actor={g.Bot.Character.Id} {callback} disabled: {e.GetType().Name}");
            return false;
        }
    }

    private ScriptView? CurrentScripts(GameConnectionState c) =>
        scripts is { } view && view.Viewer.Connection == c && c.LocalPeer && view.Viewer.StreetView is { } street &&
        c.Session.Owns(view.Owner) && !c.QuestDungeonMenu && c.QuestAdventure == null && !c.StreamBroken &&
        c.QuestTownId == street.Scope.Town && c.QuestTownArea == street.Scope.Area &&
        c.Cn115ServerNo == street.Scope.Server && c.Cn115ChannelNo == street.Scope.Channel ? view : null;

    internal void ScriptPlayerChat(GameConnectionState connection, string text, string name, byte mode)
    {
        if (CurrentScripts(connection) is not { } view) return;
        view.PlayerName = name;
        log.Write(ProtocolLogLevel.Info, "MOD-TOWN", $"C17 mode={mode} OnPlayerChat dispatched to {view.Guests.Count} actors", connection.ConnectionId);
        foreach (var guest in view.Guests)
        {
            // API 5 delivers same-area chat as well as the opt-in global event.
            // Check visibility before Visit/ReturnHome has a chance to move the actor.
            bool local = mode == 3 || mode == 4 && guest.Script!.Joined;
            local &= view.Viewer.VisibleCompanions.ContainsKey(guest.Bot.Character.Id);
            InvokeScript(view, guest, "OnPlayerChat", text, mode);
            if (local) InvokeScript(view, guest, "OnChat", text, mode);
        }
    }

    internal bool ScriptInvite(GameConnectionState connection, TownBotLoadout bot)
    {
        if (CurrentScripts(connection) is not { } view ||
            view.Guests.FirstOrDefault(g => ReferenceEquals(g.Bot, bot)) is not { } guest) return false;
        return InvokeScript(view, guest, "OnPartyInvite");
    }

    // Called from the existing 125 ms street clock under both game and delivery gates.
    private async Task<bool> WalkScriptsAsync(Projection viewer, Street street, long now, CancellationToken ct)
    {
        var c = viewer.Connection;
        if (CurrentScripts(c) is not { } view) return false;
        bool tick = now >= view.NextTick;
        if (tick) view.NextTick = now + 250;
        foreach (var g in view.Guests)
        {
            var mod = g.Script!;
            if (tick) InvokeScript(view, g, "Tick");
            if (!mod.Here(street.Scope.Town, street.Scope.Area) || !viewer.VisibleCompanions.TryGetValue(g.Bot.Character.Id, out var prev))
                continue;
            if (!mod.Joined && mod.Travel != null)
            {
                int side = c.QuestTownX < mod.Distance + 40 ? 1 : mod.Side;
                int x = Math.Clamp(c.QuestTownX + side * mod.Distance, 40, 60000);
                int y = Math.Clamp(c.QuestTownY + mod.Side * 7, 40, 60000);
                int dx = x - prev.X, dy = y - prev.Y;
                double length = Math.Sqrt((double)dx * dx + (double)dy * dy);
                bool arrived = length <= 28;
                g.X = (ushort)(arrived ? x : prev.X + Math.Round(dx * 28 / length));
                g.Y = (ushort)(arrived ? y : prev.Y + Math.Round(dy * 28 / length));
                byte motion = arrived ? (byte)5 : dx < 0 ? (byte)4 : (byte)6;
                if (prev.X != g.X || prev.Y != g.Y || prev.Motion != motion)
                    await SendCompanionMotion(viewer, prev, g.X, g.Y, motion, 100, ct).ConfigureAwait(false);
                if (arrived && !mod.Arrived)
                {
                    mod.Arrived = true;
                    log.Write(ProtocolLogLevel.Info, "MOD-TOWN", $"actor={prev.Actor} {mod.Travel} arrived distance={mod.Distance}", c.ConnectionId);
                }
                if (arrived && mod.Travel == "visit")
                {
                    mod.Travel = null;
                    InvokeScript(view, g, "OnVisitArrived");
                }
            }
            if (now >= mod.NextSpeech && mod.Chats.TryDequeue(out var message) &&
                (message.Type != 4 || mod.Joined) &&
                await Cn115ChatHandler.SendProjectedChatAsync(c, prev.Actor, message.Text, message.Type, ct).ConfigureAwait(false))
            {
                mod.NextSpeech = now + 2000;
                log.Write(ProtocolLogLevel.Info, "MOD-TOWN", $"N12 sent actor={prev.Actor} type={message.Type}", c.ConnectionId);
            }
        }
        return view.Dirty;
    }
}
