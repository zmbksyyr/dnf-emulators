using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

// One projection for street, party, inspect and dungeon. Never issue an inventory grant.
internal sealed record TownBotLoadout(CharacterRecord Character,
    SkillPageRecord Skills, byte[] Combat, TownSlayerEntityCn115.Equipment[] Appearance, byte[][] Worn)
{
    internal uint Fame { get; init; }
    internal string? ScriptKey { get; init; }
    internal bool RareFashion { get; init; }
}

public sealed partial class Cn115Skills
{
    private readonly ConcurrentDictionary<(byte Job, byte Growth, byte Level, byte Awakening, bool Early), SkillPageRecord>
        townBotPages = new();

    internal SkillPageRecord TownBotPage(CharacterRecord character)
    {
        // No character lookup, manual preset, owner's contract/GM bonus, or skill writes.
        return townBotPages.GetOrAdd((character.Job, character.Growth, character.Level, character.Awakening, EarlyCustomization), _ =>
        {
            var bot = character with { AccountId = 0, Id = 0 };
            var initial = Initial(bot);
            return BuildAutoAllocatedPage(bot, initial, ResolveIsSupportBuild(bot, initial));
        });
    }
}

public sealed partial class Cn110WeaponBias
{
    // Same profession table as smart drops, for weapons below the Lv115 armory.
    internal bool Prefers(string kind, CharacterRecord player) => jobs.TryGetValue(player.Job, out var job) &&
        rules.TryGetValue((job, player.Growth), out var rule) && rule.Ordinary.Contains(kind);

    // ReadRules validates the same table; its armor rows are only needed here.
    internal Func<CharacterRecord, string?> ArmorKinds(PvfGameContent content)
    {
        var kinds = new Dictionary<(string Job, int Growth), string>();
        var growths = new Dictionary<string, int>();
        var tokens = content.Source.Read("etc/smartdropjobexpand.etc");
        (string Job, int Growth) row = default;
        for (int i = 0; i + 1 < tokens.Count; i++)
            switch (tokens[i].Text?.ToLowerInvariant())
            {
                case "[item]" when i >= 2:
                    string job = tokens[i - 2].Text!.ToLowerInvariant();
                    growths[job] = growths.GetValueOrDefault(job, -1) + 1;
                    row = (job, growths[job]);
                    break;
                case "[armor]":
                    // Equipment folders say larmor/harmor for light/heavy.
                    string kind = tokens[i + 1].Text!.ToLowerInvariant().Trim('[', ']');
                    kinds[row] = kind switch { "light" => "larmor", "heavy" => "harmor", _ => kind };
                    break;
            }
        return player => jobs.TryGetValue(player.Job, out var tag) ? kinds.GetValueOrDefault((tag, player.Growth)) : null;
    }
}

public sealed partial class Cn115Inventory
{
    internal PvfOrdinaryRewards? TownBotRewards { get; set; }
    public PvfAvatarRecastCatalog? TownBotAvatars { get; set; }
    public Cn115CashShopCatalog? TownBotShop { get; set; }
    private TownGearPool? townGearPool;

    internal byte TownBotAwakening(byte level) => (byte)options.SkillAwakeningLevels.Count(l => level >= l);

    // Suits only index the Lv115 armory; lower levels use the ordinary drop table. The two best zero-awakening point tiers are
    // epic and primeval; the item script, not the point count, confirms rarity.
    private sealed class TownGearPool
    {
        internal readonly record struct Piece(short Slot, uint[] Ids, byte Ability = 0);
        internal readonly record struct Look(uint Item, byte Ability);
        internal sealed record Suit(Piece[] Pieces, uint Fame);
        internal readonly Suit[] Suits;
        internal readonly PvfAmplificationCatalog Amplification;
        internal readonly PvfForgingCatalog Forging;
        internal readonly ConcurrentDictionary<(uint Id, byte Level, byte Option), (InventoryItemRecord Item, uint Fame)> Variants = new();

        private readonly Cn110WeaponBias bias;
        private readonly PvfAvatarRecastCatalog avatars;
        private readonly ConcurrentDictionary<string, Piece[]> rareWardrobes = new();
        private readonly ConcurrentDictionary<(string Job, byte Level), Look[][]> regularWardrobes = new();
        internal readonly record struct Drop(uint Id, int Level, long Rarity, string[] Jobs, string Kind, bool Dropped);
        private readonly long[][] drops;
        private readonly Func<CharacterRecord, string?> armor;
        private readonly ConcurrentDictionary<byte, ILookup<string, Drop>> dropBands = new();
        private readonly Cn115CashShopCatalog shop;
        private readonly IReadOnlyDictionary<int, string> paths;
        private readonly ILookup<string, uint> shopLooks;
        private readonly Dictionary<string, List<uint>> weapons = new();
        private readonly ConcurrentDictionary<(byte Job, byte Growth), uint[]> ownWeapons = new();

        internal TownGearPool(PvfGameContent game, Cn115Inventory inventory)
        {
            bias = inventory.TownBotRewards?.WeaponBias ?? Cn110WeaponBias.ForContent(game)
                ?? throw new InvalidDataException("Missing smart-drop weapon rules");
            armor = bias.ArmorKinds(game);
            avatars = inventory.TownBotAvatars ?? new PvfAvatarRecastCatalog(game);
            Amplification = new(game.Amplification);
            Forging = new(game.Forging);
            var groups = game.GetPvfEquipmentArmory().Rules.GetProperty("categories");
            paths = game.Documents.Index("equipment");
            drops = (inventory.TownBotRewards ?? new PvfOrdinaryRewards(game.OrdinaryRewards)).Tables.Items;
            shop = inventory.TownBotShop ?? new Cn115CashShopCatalog(game.Shop);
            // Only native avatar products. Each duration has a different commodity ID.
            shopLooks = shop.Products.Where(p => p.Section == "avatar" && p.Raw.Length != 0)
                .Select(p => p.Item).Distinct().ToLookup(Folder, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in groups.GetProperty("weapon group").EnumerateArray())
            {
                if (!paths.TryGetValue(entry.GetInt32(), out var path)) continue;
                var parts = path.Replace('\\', '/').ToLowerInvariant().Split('/');
                if (parts.Length < 4 || parts[^3] != "weapon") continue;
                string job = $"[{parts[^4]}]";
                if (!weapons.TryGetValue(job, out var list)) weapons[job] = list = new();
                list.Add(entry.GetUInt32());
            }

            short[] slots = [14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 25];
            var types = slots.ToDictionary(s => Cn115EquipmentSlots.Type(s)!);
            var equipment = game.GetPvfEquipment115();
            var rows = (from entry in groups.GetProperty("default group").EnumerateArray()
                        let id = entry.GetUInt32()
                        from point in equipment.Points(id, 0)
                        where point.Set > 0 && point.Points > 0
                        orderby point.Points descending
                        select (Id: id, point.Set, point.Points)).ToArray();
            var tiers = rows.Select(row => row.Points).Distinct().Take(2).ToHashSet();
            var suits = new List<Suit>();
            var stageFame = new Dictionary<uint, uint>();
            foreach (var set in rows.Where(r => tiers.Contains(r.Points)).GroupBy(r => r.Set))
            {
                var selected = new Dictionary<short, (int Points, List<uint> Ids)>();
                uint total = 0;
                foreach (var row in set)
                {
                    if (inventory.Rule(row.Id) is not { MinimumLevel: 115 } rule ||
                        !types.TryGetValue(rule.Type, out short slot) ||
                        !PvfEquipmentRules.MeetsBaseRequirements(rule, 115, "[all]", rule.Type) ||
                        inventory.Equipment(row.Id) is not { } source ||
                        PvfEquipmentArmory.Rarity(source) is not ("epic" or "primeval")) continue;
                    // Rows are in descending point order. Rotate equal top variants without
                    // trading down to a lower tier or breaking the suit's fame threshold.
                    if (selected.TryGetValue(slot, out var best))
                    {
                        if (row.Points == best.Points) best.Ids.Add(row.Id);
                        continue;
                    }
                    selected.Add(slot, (row.Points, [row.Id]));
                    total += (uint)row.Points;
                }
                if (selected.Count != slots.Length) continue;
                if (!stageFame.TryGetValue(total, out uint fame))
                    stageFame[total] = fame = Cn110FameSetR1722.StageFame(equipment, total);
                suits.Add(new(slots.Select(s => new Piece(s, selected[s].Ids.ToArray())).ToArray(), fame));
            }
            Suits = suits.ToArray();
            if (Suits.Length == 0) throw new InvalidDataException("No complete epic or primeval town suits");
        }

        private string Folder(uint id) => paths.TryGetValue((int)id, out string? path)
            ? Path.GetDirectoryName(path.Replace('\\', '/')) ?? "" : "";

        internal Look[][] RegularWardrobe(Cn115Inventory inventory, string job, byte level) => regularWardrobes.GetOrAdd((job, level), key =>
        {
            string token = key.Job;
            if (!avatars.Jobs.TryGetValue(token, out var parts))
                throw new InvalidDataException($"No avatar directory for {token}");
            var result = new Look[8][];
            for (short slot = 0; slot < result.Length; slot++)
            {
                string type = Cn115EquipmentSlots.Type(slot)!;
                if (!parts.TryGetValue(type, out var part))
                    throw new InvalidDataException($"No avatar directory for {token} {type}");
                // Resolve profession/slot folders from the PVF itself. Only read a bounded
                // sample of shop scripts, once per profession, not the full equipment list.
                var ids = part.Alternatives.Select(a => Folder(a.Item)).Append(Folder(part.CloneItem))
                    .Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
                    .SelectMany(f => shopLooks[f]).ToArray();
                Random.Shared.Shuffle(ids);
                var choices = new List<Look>();
                foreach (uint id in ids)
                {
                    if (inventory.Rule(id) is not { } rule ||
                        !PvfEquipmentRules.MeetsBaseRequirements(rule, key.Level, token, type) ||
                        inventory.Equipment(id) is not { } source || inventory.IsClone(id) ||
                        !source.Sections.TryGetProperty("[variation]", out var variation) ||
                        variation.GetArrayLength() == 0) continue;
                    try
                    {
                        if (PvfNpcShopCatalog.Scalar(source, "[grade]", uint.MaxValue) > 2 ||
                            PvfNpcShopCatalog.Scalar(source, "[rarity]") > 2) continue;
                        for (int ability = 0; ability <= byte.MaxValue; ability++)
                        {
                            if (!PvfAvatarOptions.Allows(source, (byte)ability, shop.AvatarAbilities, token)) continue;
                            choices.Add(new(id, (byte)ability));
                            break;
                        }
                    }
                    catch (InvalidDataException) { continue; } // malformed optional shop entry
                    if (choices.Count >= 24) break;
                }
                if (choices.Count == 0) throw new InvalidDataException($"No regular avatar for {token} slot {slot}");
                result[slot] = choices.ToArray();
            }
            return result;
        });

        internal Piece[] RareWardrobe(Cn115Inventory inventory, string job) => rareWardrobes.GetOrAdd(job, token =>
        {
            // Recast alternatives are verified grade-3 looks, not the transparent clone
            // preview. Only clothing slots: leave the equipped weapon visible, no aura.
            if (!avatars.Jobs.TryGetValue(token, out var parts)) return [];
            var result = new List<Piece>(8);
            for (short slot = 0; slot < 8; ++slot)
            {
                string type = Cn115EquipmentSlots.Type(slot)!;
                if (!parts.TryGetValue(type, out var part)) continue;
                var ids = part.Alternatives.Select(a => a.Item).Where(id =>
                    inventory.Rule(id) is { } rule &&
                    PvfEquipmentRules.MeetsBaseRequirements(rule, 115, token, type)).Distinct().ToArray();
                if (ids.Length == 0) continue;
                // The same validation as a recast reward, including job-specific skill options.
                ushort ability = 0;
                while (ability <= byte.MaxValue && !avatars.Allows(part, ability)) ++ability;
                if (ability <= byte.MaxValue) result.Add(new(slot, ids, (byte)ability));
            }
            return result.ToArray();
        });

        // Only what really drops in ordinary dungeons (a creation weight), up to unique, epics from 85.
        // The rest of the table is mostly event, inherited and Odyssey gear, far too strong for its level.
        // Two gaps: tradable basic gear fills the first levels and slots with only sealed drops,
        // and the last levels have epics without a weight.
        private bool Drops(Cn115Inventory inventory, byte level, long[] row) => row[3] > 0
            ? row[2] <= (level < 85 ? 3 : 4)
            : level < 85 ? row[2] <= 2 && inventory.Equipment((uint)row[0]) is { } item &&
                item.Sections.TryGetProperty("[attach type]", out var attach) && attach.ToString() == "[[\"[free]\"]]"
            : level >= 105 && row[2] == 4 && !Path.GetFileName(paths.GetValueOrDefault((int)row[0], "chn_")).StartsWith("chn_");

        internal uint? Ordinary(Cn115Inventory inventory, CharacterRecord bot, string job, string type, Random random)
        {
            var band = dropBands.GetOrAdd(bot.Level, level =>
                (from row in drops
                 where row[1] >= level - 12 && row[1] <= level + 3 && row[2] is >= 1 and <= 4 && Drops(inventory, level, row)
                 let id = checked((uint)row[0])
                 let rule = inventory.Rule(id)
                 where rule != null && rule.MinimumLevel >= Math.Max(1, level - 10) &&
                     PvfEquipmentRules.MeetsBaseRequirements(rule, level, rule.Jobs[0], rule.Type) &&
                     inventory.MagicSeals?.Find(id) == null
                 select (rule.Type, Drop: new Drop(id, rule.MinimumLevel, row[2], rule.Jobs,
                     Path.GetFileName(Folder(id)).ToLowerInvariant(), row[3] > 0)))
                .ToLookup(v => v.Type, v => v.Drop));
            var pool = band[type].Where(d => d.Jobs.Contains("[all]") || d.Jobs.Contains(job)).ToArray();
            if (type == "[weapon]") pool = Prefer(pool, d => bias.Prefers(d.Kind, bot));
            else if (type is "[coat]" or "[pants]" or "[shoulder]" or "[waist]" or "[shoes]" && armor(bot) is { } kind)
                pool = Prefer(pool, d => d.Kind == kind);
            pool = Prefer(pool, d => d.Dropped);
            pool = Prefer(pool, d => d.Level > bot.Level - 5);
            long rarity = bot.Level >= 100 ? 4 : bot.Level >= 85 ? random.Next(3, 5) :
                bot.Level < 15 ? random.Next(1, 3) : random.Next(10) < 7 ? 2 : 3;
            pool = Prefer(pool, d => d.Rarity == rarity);
            return pool.Length == 0 ? null : pool[random.Next(pool.Length)].Id;

            static Drop[] Prefer(Drop[] all, Func<Drop, bool> wanted) =>
                all.Where(wanted).ToArray() is { Length: > 0 } some ? some : all;
        }

        internal uint Weapon(Cn115Inventory inventory, CharacterRecord bot, string job, Random random)
        {
            var pool = ownWeapons.GetOrAdd((bot.Job, bot.Growth), _ =>
            {
                if (!weapons.TryGetValue(job, out var ids)) return [];
                return ids.Where(id => bias.IsOwn(id, bot) &&
                    inventory.Rule(id) is { } rule && PvfEquipmentRules.MeetsBaseRequirements(rule, bot.Level, job, "[weapon]") &&
                    inventory.Equipment(id) is { } source && PvfEquipmentArmory.Rarity(source) == "primeval").ToArray();
            });
            if (pool.Length == 0) throw new InvalidDataException("No suitable primeval town weapon");
            return pool[random.Next(pool.Length)];
        }
    }

    private (InventoryItemRecord Item, uint Fame) TownEquipment(TownGearPool pool, short slot, uint id, byte level, byte option)
    {
        var source = Equipment(id) ?? throw new InvalidDataException("Missing town equipment");
        uint fame = _fame.GetOrAdd(id, _ => PvfFameCatalog.BaseValue(source, fameCatalog));
        if (slot is >= 0 and < 8)
            return (new InventoryItemRecord(slot + 1, id, new ItemAddress(3, slot), NewAvatarState(id, option), [], []), fame);
        var core = NewItemState(id, EquipmentQualityCn115.MaxSuperiorQualitySeed);
        ushort value = 0;
        if (option != 0)
        {
            string rarity = pool.Amplification.RequireAmplifiable(source, option);
            value = pool.Amplification.InitialValue(option, rarity);
        }
        if (slot == 12 && PvfEquipmentArmory.Rarity(source) == "primeval" && PvfForgingCatalog.AllowsWeapon(source))
            core = EquipmentForgingCn115.Apply(core, checked((byte)pool.Forging.Maximum));
        var state = EquipmentEnhancementCn115.Apply(core, EquipmentEnhancementCn115.Read(core) with
        {
            Reinforcement = level, AmplifyType = option, AmplifyValue = value
        });
        var item = new InventoryItemRecord(slot, id, new ItemAddress(3, slot), state, [], []);
        return (item, fame + UpgradeFame(item, source));
    }

    internal TownBotLoadout CreateTownBotLoadout(CharacterRecord character, Random random, bool rareFashion)
    {
        bool top = character.Level == 115;
        var skills = Skills ?? throw new InvalidDataException("Town companions require the PVF skill catalog");
        var game = PvfGameContent.Current ?? throw new InvalidDataException("Town companions require live PVF");
        var pool = LazyInitializer.EnsureInitialized(ref townGearPool, () => new TownGearPool(game, this));
        var suit = top ? pool.Suits[random.Next(pool.Suits.Length)] : null;
        var job = skills.Catalog.For(character.Job).JobToken;
        var stats = (CharacterStats ?? PvfCharacterStats.Default).Calculate(character.Job, character.Growth, character.Level);
        byte option = Cn115AiProfessionProfiles.IsOfficialBuffer(character.Job, character.Growth) ? (byte)1 :
            stats[4] > stats[2] ? (byte)4 : (byte)3;
        var items = new List<InventoryItemRecord>(20);
        uint fame = suit?.Fame ?? 0;
        var rare = rareFashion ? pool.RareWardrobe(this, job) : [];
        if (rare.Length == 8)
        {
            int body = random.Next();
            foreach (var part in rare)
            {
                int index = part.Slot is 3 or 4 ? body % part.Ids.Length : random.Next(part.Ids.Length);
                Add(part.Slot, part.Ids[index], 0, part.Ability);
            }
        }
        else
        {
            var looks = pool.RegularWardrobe(this, job, character.Level);
            for (short slot = 0; slot < looks.Length; slot++)
            {
                var part = looks[slot][random.Next(looks[slot].Length)];
                Add(slot, part.Item, 0, part.Ability);
            }
        }
        if (suit != null)
        {
            Add(12, pool.Weapon(this, character, job, random), (byte)random.Next(13, 16), 0);
            foreach (var piece in suit.Pieces)
                Add(piece.Slot, piece.Ids[random.Next(piece.Ids.Length)], (byte)random.Next(12, 14), option);
        }
        else
        {
            // Below 115: what such a character would have picked up, up to +1 per ten levels.
            // Beginners simply have some empty slots; special slots unlock with their first item.
            byte unlocked = 0;
            foreach (short slot in new short[] { 12, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 25 })
            {
                if (pool.Ordinary(this, character, job, Cn115EquipmentSlots.Type(slot)!, random) is not { } id)
                {
                    if (slot == 12) throw new InvalidDataException("No ordinary town weapon");
                    continue;
                }
                unlocked |= Cn115EquipmentSlots.Lock(slot);
                Add(slot, id, (byte)random.Next(character.Level / 10 + 1), 0);
            }
            character = character with { EquipmentSlots = unlocked };
        }

        var combat = CharacterCombatCn115.Build(stats, Convert.FromHexString(options.TownCombatHex));
        return new TownBotLoadout(character, skills.TownBotPage(character), combat,
            Appearance(character, items, true), Worn(character, items, true)) { Fame = fame, RareFashion = rare.Length == 8 };

        void Add(short slot, uint id, byte level, byte amplify)
        {
            var variant = pool.Variants.GetOrAdd((id, level, amplify), key =>
                TownEquipment(pool, slot, key.Id, key.Level, key.Option));
            // The read-only template is only projected to wire bytes, never granted or saved.
            items.Add(variant.Item);
            fame += variant.Fame;
        }
    }

    // Base jobs without a primeval weapon (e.g. the inspector) can still appear in town.
    internal TownBotLoadout ScriptTownLoadout(CharacterRecord ch)
    {
        if (ch.Growth != 0)
        {
            try { return CreateTownBotLoadout(ch, Random.Shared, false); }
            catch (InvalidDataException) { } // A missing optional wardrobe is not a broken profile.
        }
        var stats = (CharacterStats ?? PvfCharacterStats.Default).Calculate(ch.Job, ch.Growth, ch.Level);
        var combat = CharacterCombatCn115.Build(stats, Convert.FromHexString(options.TownCombatHex));
        return new(ch, Skills!.TownBotPage(ch), combat, Appearance(ch, [], true), Worn(ch, [], true));
    }

    internal byte[][] BuildTownBotFrames(GameConnectionState c, TownBotLoadout bot, bool inspect = false)
    {
        var ch = bot.Character;
        ushort id = checked((ushort)ch.Id);
        var entity = new TownSlayerEntityCn115.Body(c.Cn115ServerNo, c.Cn115ChannelNo,
            FameStateCn115.Entity(Convert.FromHexString(options.TownEntityStateHex), bot.Fame), id, ch.NameBytes,
            [ch.Job, AwakeningCn115.PackGrowth(ch.Growth, ch.Awakening), ch.Level, 0, 0], bot.Appearance,
            ApplyEntityTailServerNo(Convert.FromHexString(options.TownEntityTailHex), c.Cn115ServerNo));
        var state = FameStateCn115.Stats(Convert.FromHexString(options.TownStatsStateHex), bot.Fame);
        var stats = new TownSlayerStatsCn115.Body(c.Cn115ServerNo, c.Cn115ChannelNo,
            EquipmentSlotLocksCn115.Stats(state, ch.EquipmentSlots), id, checked((ulong)ch.Experience), bot.Combat,
            EquipmentSlotLocksCn115.ExtraEquipment(ch.EquipmentSlots), bot.Worn, new byte[25], new byte[8], byte.MaxValue,
            Skills!.Stats(ch, [bot.Skills, bot.Skills]), 0, [], Convert.FromHexString(options.TownStatsFooterHex));
        byte[] Seal(byte[] plain) => Cn115PacketCipher.BuildOp2(c.Cn115KeyMaterial!, plain, compressed: true);
        byte[][] frames = new byte[inspect ? 3 : 2][];
        frames[0] = Seal(TownSlayerEntityCn115.Build(entity));
        frames[1] = Seal(TownSlayerStatsCn115.Build(stats, Shape));
        if (inspect) frames[2] = Seal(TownSlayerStatsCn115.BuildInspectMode3(stats, Shape));
        return frames;
    }
}
