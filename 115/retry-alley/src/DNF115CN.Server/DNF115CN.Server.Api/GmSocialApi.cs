using System;
using System.Linq;
using System.Text;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DNF115CN.Server.Api;

/// <summary>Local single-player social administration. Native mood and shortcut opcodes remain unbound.</summary>
public static class GmSocialApi
{
    public sealed record MoodRequest(long AccountId, int Mood);
    public sealed record ShortcutText(int Slot, string Text);
    public sealed record ShortcutsRequest(long AccountId, ShortcutText[] Entries);
    public sealed record BlockRequest(long AccountId, long PeerAccountId, bool Blocked);

    public static void Map(RouteGroupBuilder group, ServerComposition c)
    {
        var characters = new SqliteCharacterStore(c.Database);
        var moods = new Cn115Moods(new Cn115MoodStore(c.Database), c.Log);
        var shortcuts = new Cn115ChatShortcuts(new Cn115ChatShortcutStore(c.Database), c.Log);
        var friends = new Cn115Friend(new Cn115FriendStore(c.Database), characters, c.Log);
        var social = new Cn115Social(new Cn115SocialStore(c.Database), characters, c.Log) { Friends = friends, Moods = moods };
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding cp936 = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        group.MapGet("/social/catalog", () => Results.Json(new
        {
            policy = "[SERVER_POLICY] 普通心情持续保存至主动清除，快捷语最多10条，每条最多64个CP936字节，黑名单最多100个账号。",
            nativeMoodBound = false,
            nativeShortcutsBound = false,
            moods = moods.Available().Select(m => new { id = m.Id, key = m.Key, animation = Cn115Moods.AnimationPath(m.Key) }),
            maxShortcuts = shortcuts.MaxShortcuts,
            maxBytes = shortcuts.MaxBytes
        }));
        group.MapGet("/characters/{characterId:long}/social", (long characterId, long accountId) =>
        {
            CharacterRecord character = Character(accountId, characterId);
            return Results.Json(new
            {
                accountId, characterId,
                profile = new SqliteProfilePreferenceStore(c.Database).Read(accountId),
                mood = moods.Current(accountId, characterId),
                shortcuts = shortcuts.Load(character).Select(e => new { e.Slot, text = cp936.GetString(e.Text) }),
                social = social.Snapshot(accountId)
            });
        });
        group.MapPut("/characters/{characterId:long}/mood", (long characterId, MoodRequest request) =>
        {
            Character(request.AccountId, characterId);
            MoodOutcome outcome = moods.Apply(request.AccountId, characterId, request.Mood);
            return outcome.Ok ? Results.Json(new { ok = true, status = outcome.Status.ToString(), current = moods.Current(request.AccountId, characterId) })
                : Results.BadRequest(new { ok = false, status = outcome.Status.ToString() });
        });
        group.MapPut("/characters/{characterId:long}/chat-shortcuts", (long characterId, ShortcutsRequest request) =>
        {
            CharacterRecord character = Character(request.AccountId, characterId);
            if (request.Entries is null || request.Entries.Any(e => e is null || e.Text is null))
                return Results.BadRequest(new { ok = false, status = "InvalidText" });
            if (request.Entries.Length > shortcuts.MaxShortcuts)
                return Results.BadRequest(new { ok = false, status = "TooMany" });
            ChatShortcutEntry[] entries;
            try { entries = request.Entries.Select(e => new ChatShortcutEntry(e.Slot, cp936.GetBytes(e.Text))).ToArray(); }
            catch (EncoderFallbackException) { return Results.BadRequest(new { ok = false, status = "InvalidText" }); }
            ChatShortcutSaveOutcome outcome = shortcuts.Save(character, entries);
            return outcome.Ok ? Results.Json(new { ok = true, status = outcome.Status.ToString(), outcome.Saved })
                : Results.BadRequest(new { ok = false, status = outcome.Status.ToString() });
        });
        group.MapPut("/characters/{characterId:long}/blacklist", (long characterId, BlockRequest request) =>
        {
            Character(request.AccountId, characterId);
            if (characters.List(request.PeerAccountId).Count == 0)
                return Results.BadRequest(new { ok = false, status = "InvalidIdentity" });
            SocialOutcome outcome = request.Blocked ? social.Block(request.AccountId, request.PeerAccountId)
                : social.Unblock(request.AccountId, request.PeerAccountId);
            bool ok = outcome.Ok || outcome.Status is SocialStatus.AlreadyBlocked or SocialStatus.NotBlocked;
            return ok ? Results.Json(new { ok = true, status = outcome.Status.ToString() })
                : Results.BadRequest(new { ok = false, status = outcome.Status.ToString() });
        });
        CharacterRecord Character(long account, long character) => characters.Find(account, character)
            ?? throw new ArgumentException("账号与角色不匹配。");
    }
}