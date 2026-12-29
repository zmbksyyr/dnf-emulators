#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Skills
{
    private IProtocolLog? _comboLog;

    public void EnableNativeCombos(IProtocolLog log)
    {
        _comboLog = log;
        log.Write(ProtocolLogLevel.Info, "COMBO", "Local native combo bridge enabled");
    }

    internal bool LocalComboPeer(GameConnectionState c) =>
        _comboLog != null && c.LocalPeer && c.PeerAddress is { } peer &&
        IPAddress.IsLoopback(peer.IsIPv4MappedToIPv6 ? peer.MapToIPv4() : peer);

    // Keep the full native 14 bytes (including the client's own interval/flags).
    // Only the four skill cells at offsets 2..9 are interpreted.
    private static ushort NativeCell(byte[] preset, int i) =>
        BinaryPrimitives.ReadUInt16LittleEndian(preset.AsSpan(2 + i * 2));

    private static int NativeCount(byte[] preset) =>
        Enumerable.Range(0, 4).Count(i => NativeCell(preset, i) != ushort.MaxValue);

    private static bool Usable(PvfSkillCatalog.Profession job, SkillPageRecord page, byte slot, byte[]? preset)
    {
        if (slot is < 1 or > 9 || preset is not { Length: 14 } || !HasExtraComboLayout(job.Name)
            || !job.ById.ContainsKey((ushort)(451 + slot)) || !page.Skills.Any(s => s.Id == 452)
            || NativeCount(preset) < 2) return false;
        for (int i = 0; i < 4; i++)
        {
            ushort id = NativeCell(preset, i);
            if (id != ushort.MaxValue && (!ActiveCell(job, id) || !page.Skills.Any(s => s.Id == id)))
                return false;
        }
        return true;
    }

    private static SkillPageRecord ProjectNative(PvfSkillCatalog.Profession job, SkillPageRecord page)
    {
        if (page.NativeComboSelection is not byte n) return page;
        var context = page.NativeComboSlots?.GetValueOrDefault(n);
        return n >= 2 && Usable(job, page, n, context)
            ? page with { Preset = context }
            : page with { NativeComboSelection = null };
    }

    private SkillPageRecord[] SelectNativePresets(CharacterRecord character, SkillPageRecord[] pages)
    {
        var job = catalog.For(character.Job);
        return pages.Select(p => ProjectNative(job, p)).ToArray();
    }

    private SkillPageRecord[] NativeCommand(CharacterRecord player, byte slot, bool save, out int count)
    {
        int touched = 0;
        var updated = store.ChangeCharacter(player.AccountId, player.Id, Initialize, (current, pages) =>
        {
            var job = catalog.For(current.Job);
            if (pages.Length != 2 || !HasExtraComboLayout(job.Name) || !job.ById.ContainsKey((ushort)(451 + slot)))
                throw new InvalidDataException("Missing native combo layout");
            var visible = Reconcile(current, pages);
            for (int i = 0; i < pages.Length; i++)
            {
                var page = pages[i];
                var preset = save ? ProjectNative(job, visible[i]).Preset :
                    slot == 1 ? page.Preset : page.NativeComboSlots?.GetValueOrDefault(slot);
                if (!Usable(job, visible[i], slot, preset)) continue;
                if (save)
                {
                    var slots = new Dictionary<byte, byte[]>(page.NativeComboSlots ?? new());
                    slots[slot] = preset!.ToArray();
                    pages[i] = page with { NativeComboSlots = slots };
                }
                else pages[i] = page with { NativeComboSelection = slot == 1 ? null : slot };
                touched++;
            }
            if (touched == 0) throw new InvalidDataException("No applicable native context");
            return (current.Awakening, pages);
        });
        count = touched;
        return Reconcile(updated.Character, updated.Pages);
    }

    internal async Task<string?> HandleNativeComboAsync(GameConnectionState c, CharacterRecord player,
        string text, CancellationToken ct)
    {
        if (text.Length < 2 || text[0] is not ('#' or '/') || !LocalComboPeer(c)) return null;
        var words = text[1..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return null;
        string command = words[0].ToLowerInvariant();
        bool save = command is "存连招" or "cs";
        if (!save && command is not ("连招" or "c")) return null;
        if (words.Length != 2 || !byte.TryParse(words[1], out byte slot) || slot is < 1 or > 9 || save && slot == 1)
            return "先设置原生一键连招。#cs 2～9 保存，#c 2～9 切换，#c 1 切回原生。";
        if (c.QuestAdventure != null || c.QuestDungeonMenu || c.SceneEntrySent && !c.TutorialReturnSent)
            return "请回到城镇后再设置连招。";
        var stamp = c.Session.ReadIdentity();
        if (stamp.Account != player.AccountId || stamp.Character != player.Id || !c.Session.Owns(stamp) ||
            c.Disconnected.IsCancellationRequested || c.StreamBroken) return "请重新选择角色。";
        SkillPageRecord[] pages;
        try
        {
            pages = NativeCommand(player, slot, save, out int count);
            _comboLog!.Write(ProtocolLogLevel.Info, "COMBO", $"C17 {(save ? "save" : "switch")} slot={slot} pages={count}");
        }
        catch (InvalidDataException)
        {
            _comboLog!.Write(ProtocolLogLevel.Warn, "COMBO", $"C17 rejected slot={slot}");
            return save ? "请先学习原生一键连招，设置 2～4 个已学主动技能并保存，确认该职业支持此套。"
                        : "该套未保存或技能不可用，请先设置原生一键连招。";
        }
        catch (SqliteException)
        {
            return "连招未写入，请稍后重试。";
        }
        if (save) return $"已保存第 {slot} 套，用 #c {slot} 切换。";
        if (c.Session.Owns(stamp)) await RestorePresetAsync(c, player, ct, pages);
        return $"已切换第 {slot} 套，请使用原生一键连招快捷键。";
    }
}
