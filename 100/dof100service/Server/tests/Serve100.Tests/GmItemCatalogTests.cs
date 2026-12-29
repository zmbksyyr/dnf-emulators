using System.Text;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class GmItemCatalogTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("GM name catalog cold build warm reuse replacement corruption and cancellation", Cache);
        yield return ("GM item catalog parses level rarity jobs and stackable type", Metadata);
        yield return ("GM tooltip preserves panel values and excludes conditional fields", TooltipFields);
    }

    private static Task TooltipFields()
    {
        const string path = "equipment/title.equ";
        const string title = """
            [HP MAX]
            300
            [MP MAX]
            310
            [HP regen speed]
            40
            [MP regen speed]
            8
            [stuck]
            -2
            [stuck resistance]
            20
            [flavor text]
            `<Title Reward>
            [if]
            [attack success]
            End`
            [if]
            [attack success]
            1
            [/if]
            [then]
            [all elemental attack]
            10
            [if]
            [move speed]
            90
            [/if]
            [physical critical hit]
            3
            [/then]
            [all elemental attack]
            15
            [fame table]
            `title` 100
            [jump power]
            12
            """;
        const string fame = """
            [info]
            [type]
            `title`
            [table]
            1 315 100 783
            [/table]
            [/info]
            [info]
            [type]
            `creature`
            [table]
            100 752
            [/table]
            [/info]
            """;
        string file = ResourceCacheTests.Write("gm-tooltip", (path, Encoding.ASCII.GetBytes(title), 0),
            ("etc/famevalueinfo.etc", Encoding.ASCII.GetBytes(fame), 0),
            ("equipment/pet.equ", Encoding.ASCII.GetBytes("[fame table]\n`creature` 100"), 0),
            ("equipment/fixed.equ", Encoding.ASCII.GetBytes("[fame table]\n`title` 100\n[fame value]\n192"), 0));
        using var provider = new PvfResourceProvider(file);
        var items = new LocalPvfItemTemplates(provider);
        var fields = items.GmItemFields(path);
        Check.Equal("300", fields["hp max"].Single());
        Check.Equal("310", fields["mp max"].Single());
        Check.Equal("40", fields["hp regen speed"].Single());
        Check.Equal("8", fields["mp regen speed"].Single());
        Check.Equal("-2", fields["stuck"].Single());
        Check.Equal("20", fields["stuck resistance"].Single());
        Check.Equal("<Title Reward>\n[if]\n[attack success]\nEnd", fields["flavor text"].Single());
        Check.Equal("15", fields["all elemental attack"].Single());
        Check.True(fields["fame table"].SequenceEqual(new[] {"title", "100"}));
        Check.Equal("12", fields["jump power"].Single());
        Check.True(!fields.ContainsKey("attack success") && !fields.ContainsKey("move speed") && !fields.ContainsKey("physical critical hit"));
        Check.Equal(11, fields.Count);
        Check.Equal("783", fields["fame value"].Single());
        Check.Equal("752", items.GmItemFields("equipment/pet.equ")["fame value"].Single());
        Check.Equal("192", items.GmItemFields("equipment/fixed.equ")["fame value"].Single());
        return Task.CompletedTask;
    }

    internal static string Write(string label, string name = "Healing potion") => ResourceCacheTests.Write(label,
        ("list/equipment.lst", Encoding.ASCII.GetBytes("120 `equipment/sword.equ`"), 0),
        ("list/stackable.lst", Encoding.ASCII.GetBytes("110 `stackable/potion.stk` 111 `stackable/missing.stk`"), 0),
        ("equipment/sword.equ", Encoding.ASCII.GetBytes("[name]\n`Bronze sword`\n[equipment type]\n`[ssword]` 0\n"), 0),
        ("stackable/potion.stk", Encoding.ASCII.GetBytes($"[name]\n`{name}`\n[stackable type]\n`[material]` 0\n[stack limit]\n1000\n[weight]\n0\n"), 0));

    private static async Task Cache()
    {
        string pvf = Write("gm-names"), cache = Path.Combine(Program.Work, "gm-names.json");
        var cold = await GmItemCatalog.LoadAsync(pvf, null, cache);
        Check.True(!cold.CacheHit);
        Check.Equal("Healing potion", cold.Items.Single(i => i.Id == 110).Name);
        Check.Equal("Bronze sword", cold.Items.Single(i => i.Id == 120).Name);
        Check.Equal(1, cold.UnnamedCount);
        var warm = await GmItemCatalog.LoadAsync(pvf, null, cache);
        Check.True(warm.CacheHit); Check.Equal(cold.Sha256, warm.Sha256);
        Check.True(cold.Items.SequenceEqual(warm.Items));
        DateTime timestamp = File.GetLastWriteTimeUtc(pvf);
        Write("gm-names", "Greater potion"); File.SetLastWriteTimeUtc(pvf, timestamp);
        var replaced = await GmItemCatalog.LoadAsync(pvf, null, cache);
        Check.True(!replaced.CacheHit && replaced.Sha256 != cold.Sha256);
        Check.Equal("Greater potion", replaced.Items.Single(i => i.Id == 110).Name);
        await File.WriteAllTextAsync(cache, "{damaged");
        Check.True(!(await GmItemCatalog.LoadAsync(pvf, null, cache)).CacheHit);
        string profile = Path.Combine(Program.Work, "gm-profile.json");
        await File.WriteAllTextAsync(profile, "{}");
        Check.True(!(await GmItemCatalog.LoadAsync(pvf, profile, cache)).CacheHit);
        Check.True((await GmItemCatalog.LoadAsync(pvf, profile, cache)).CacheHit);
        await File.WriteAllTextAsync(profile, "{ }");
        Check.True(!(await GmItemCatalog.LoadAsync(pvf, profile, cache)).CacheHit);
        string previous = await File.ReadAllTextAsync(cache);
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(() => GmItemCatalog.LoadAsync(pvf, null, cache, canceled.Token));
        Check.Equal(previous, await File.ReadAllTextAsync(cache));
        await File.WriteAllTextAsync(pvf, "bad source");
        bool failed = false;
        try { await GmItemCatalog.LoadAsync(pvf, null, cache); }
        catch (Exception error) when (error is InvalidDataException or IOException or InvalidOperationException) { failed = true; }
        Check.True(failed); Check.Equal(previous, await File.ReadAllTextAsync(cache));
    }

    private static async Task Metadata()
    {
        string pvf = ResourceCacheTests.Write("gm-metadata",
            ("list/equipment.lst", Encoding.ASCII.GetBytes("120 `equipment/sword.equ`"), 0),
            ("list/stackable.lst", Encoding.ASCII.GetBytes("110 `stackable/potion.stk`"), 0),
            ("equipment/sword.equ", Encoding.ASCII.GetBytes(
                "[name]\n`Bronze sword`\n[equipment type]\n`[ssword]` 0\n[minimum level]\n42\n[rarity]\n3\n[usable job]\n`[swordman]` `[fighter]`\n"), 0),
            ("stackable/potion.stk", Encoding.ASCII.GetBytes(
                "[name]\n`Healing potion`\n[stackable type]\n`[booster]` 0\n[minimum level]\n2\n[rarity]\n1\n[usable job]\n`[all]`\n"), 0));
        var result = await GmItemCatalog.LoadAsync(pvf, null, Path.Combine(Program.Work, "gm-metadata.json"));
        var sword = result.Items.Single(item => item.Id == 120);
        Check.Equal(42, sword.Level);
        Check.Equal(3, sword.Rarity);
        Check.Equal("swordman,fighter", sword.Jobs);
        var potion = result.Items.Single(item => item.Id == 110);
        Check.Equal("booster", potion.Group);
        Check.Equal(1, potion.Rarity);
        Check.Equal("all", potion.Jobs);
    }
}
