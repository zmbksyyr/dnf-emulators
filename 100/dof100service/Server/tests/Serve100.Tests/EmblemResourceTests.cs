using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

// Template and socket resource contracts. The command and transaction are tested in AvatarEmblemTests.
internal static class EmblemResourceTests
{
    private const string SyntheticHash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static readonly uint[] Ids=Enumerable.Range(2500000,5).Concat(Enumerable.Range(2510000,5))
        .Concat(Enumerable.Range(2520000,5)).Concat(Enumerable.Range(2530000,5)).Select(id=>(uint)id).ToArray();
    private static readonly string[] PinnedHashes=
    [
        "1B53CD528B2DC30BEF6CEA4E64DF228D1AC3C1B1D60739C28837345C4B9485F7",
        "0B3F94B30AA7F93E40CB243C7AFE5C989786BB23C5BB5AED06098B9E8CDFDDB5",
        "8530900E362675692E0AC18BA6134CAECFDBB4501E8C293555527123BAA9CD0C",
        "092577C64C1F56FE4022AEBB7219EC8615F511C1D1DDD739B86CE71E1BBB8741",
        "EDA2E2AFC48E1738BFF7F6D32EB1935C5B88E737D7711D685D645A6BB3F5D832",
        "F0316D8BD168592F40AE0913DD1AC4E124633E88B4E8E3E5449DC8DC5525ADAE",
        "65E06CC2CE2285D78A76853F4A16D503BA13AB7CA33947723FC154F1D5E1CBFA",
        "F56EBE0E5B8738D2583E7853180C18ECDD91B10539C67394F200984D24BD4DE4",
        "D6A6E860F3AEE867162584ECCA82D4331DDCA3F5FF903B35CDD20C1E1F5AEF85",
        "FE7036E2CE8411FF52DD91A8E025972331D6765073ACB8CD1C05FE54F7219F4F",
        "4694382F63A7A2D9C3F3FDE083251CD7C98CACF150CC4047824C091B8267BC93",
        "EA9E2085859123AA865C8BBD22841A2361E408C4E75F4894942933690FFE2E3C",
        "3976FB09FA301A06928657CE2162BDE56B7A2420CE23B1698C6A9D8FA954C9E2",
        "2E6D62EB55B8F5F9C33E29FFB2875C443997F2F6AE597F1CAAA9D9F9676FCEF0",
        "33A1F71B2818E08DB8758C10972699B207C35B5EC86786A8B100189CE01AE4FC",
        "4292059726D9C538B17F66DD30429DA80D4B9946C62F63DDE626E46F614138DD",
        "93F5E7E85D17DCC86082142141F48F5358DAC12243EE184637E32BF7C3E44859",
        "7B45C6DEB93E139895D6A6321CC0CA73328D0B37A1434B44C57B8BF26CF11DC2",
        "EA7FFDC88EF886DAD287898BDB41862FF6EC92C2EA75BB9C5DB071E935F34662",
        "C6826CC4A3719426004CBA69ED721462FC9436FE4A27ECA7B11863B9B5AE0928"
    ];
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Emblem exact twenty ordinary shop resources use native fixed289 through360 core ranges",OrdinaryCores);
        yield return("Emblem resource exceptions reject unknown IDs changed type permissions sockets and special detail",InvalidShapes);
        yield return("Emblem socket device resolves only a complete unambiguous town action",SocketDevices);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual readonly Daphne shop twenty emblem templates prepare with independent pinned hashes",ActualResources);
        yield return("Actual event socket device opens a rare ring for two red emblems and survives reconnect",ActualRing);
    }
    private static async Task ActualRing()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var templates=new LocalPvfItemTemplates(provider);var catalog=new LocalEmblemSocketCatalog(provider);
        const uint ring=100322708,device=490709680,stamina=2500026,intelligence=2500023;
        var now=DateTimeOffset.UtcNow;
        LocalAssetGrant Grant(uint id,uint count)
        {
            templates.PrepareGm(id);
            return LocalGiftBoxRules.Grant(templates.GetGm(id)!,count,now,123456);
        }
        var f=await QuestCinematicTests.Fixture.Create("event-socket");
        var assets=LocalAssetsRules.PlanGrant(f.Account,f.Assets,Grant(ring,1),Grant(device,4),Grant(stamina,4),Grant(intelligence,4));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        LocalItemAsset Item(uint id)=>LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==id);
        var target=Item(ring);
        var open=LocalEquipmentSocketRules.Plan(f.Account,f.Assets,new(1,target.Slot,13,Item(device).Slot),catalog,now.ToUnixTimeSeconds());
        using(var write=await f.Store.PrepareEquipmentSocketAsync(f.Account,f.Assets,open,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var embed=LocalEquipmentEmblemRules.Plan(f.Account,f.Assets,new(2,target.Slot,13,
            [new(Item(stamina).Slot,14,0),new(Item(intelligence).Slot,15,1)]),catalog,now.ToUnixTimeSeconds());
        using(var write=await f.Store.PrepareEquipmentEmblemAsync(f.Account,f.Assets,embed,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.Reconnect(Guid.NewGuid());
        var saved=Item(ring);Check.Equal(target.InstanceId,saved.InstanceId);Check.Equal((byte)2,saved.Raw119[60]);
        Check.Equal(stamina,BinaryPrimitives.ReadUInt32LittleEndian(saved.Raw119.AsSpan(61,4)));
        Check.Equal(intelligence,BinaryPrimitives.ReadUInt32LittleEndian(saved.Raw119.AsSpan(65,4)));
        foreach(uint id in new[]{device,stamina,intelligence})Check.Equal(3u,Item(id).Count);
    }
    private static char Socket(uint id)=>(char)('A'+(id/10000-250));
    private static string Text(uint id)=>"[stackable type]\n`[avatar emblem]` 0\n[minimum level]\n1\n[usable job]\n`[all]`\n"+
        "[attach type]\n`[trade delete]`\n[price]\n10000\n[value]\n10000\n[enchant]\n[physical attack]\n6\n[/enchant]\n"+
        "[avatar emblem target type]\n`["+Socket(id)+" socket]`\n[/avatar emblem target type]\n";
    private static void Core(LocalItemTemplate template,uint id,string hash)
    {
        Check.Equal(id,template.TemplateId);Check.Equal(LocalItemKind.Stackable,template.Kind);
        Check.Equal((ushort)289,template.FirstBagSlot);Check.Equal((ushort)360,template.LastBagSlot);
        Check.Equal(uint.MaxValue,template.StackLimit);Check.Equal(ushort.MaxValue,template.WornSlot);
        Check.Equal((ushort)0,template.MaximumDurability);Check.Equal((byte)1,template.MinimumLevel);
        Check.Equal(ushort.MaxValue,template.UsableJobs);Check.Equal(hash,template.ResourceHash);Check.True(!template.WornSlotIsNative);
    }
    private static Task OrdinaryCores()
    {
        foreach(uint id in Ids)Core(LocalPvfItemTemplates.Parse(id,false,Text(id),SyntheticHash),id,SyntheticHash);
        var declared=LocalPvfItemTemplates.Parse(2500000,false,Text(2500000)+"[stack limit]\n99\n",SyntheticHash);
        Check.Equal(99U,declared.StackLimit);
        var material=LocalPvfItemTemplates.Parse(90001,false,"[stackable type]\n`[material]` 0\n[minimum level]\n1\n[usable job]\n`[all]`\n",SyntheticHash);
        Check.Equal((ushort)121,material.FirstBagSlot);Check.Equal((ushort)176,material.LastBagSlot);
        return Task.CompletedTask;
    }
    private static Task InvalidShapes()
    {
        foreach(uint id in new uint[]{2500000,2510000,2520000,2530000})
        {
            string text=Text(id),target="`["+Socket(id)+" socket]`";
            foreach(string invalid in new[]{text.Replace("[avatar emblem]` 0","[avatar emblem]` 4",StringComparison.Ordinal),
                text.Replace("[avatar emblem]` 0","[material]` 0",StringComparison.Ordinal),
                text.Replace("`[trade delete]`","`[free]`",StringComparison.Ordinal),
                text.Replace("`[all]`","`[swordman]`",StringComparison.Ordinal),
                text.Replace("[minimum level]\n1\n","[minimum level]\n2\n",StringComparison.Ordinal),
                text.Replace("[minimum level]\n1\n","",StringComparison.Ordinal),
                text.Replace(target,"`[S socket]`",StringComparison.Ordinal),
                text.Replace(target,"",StringComparison.Ordinal),
                text+"[expiry]\n1\n",text+"[avatar package]\n1\n",text+"[avatar emblem socket num]\n2\n"})
                Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(id,false,invalid,SyntheticHash));
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(id,true,text+"[equipment type]\n`[coat]`\n",SyntheticHash));
        }
        foreach(uint unknown in new uint[]{2500005,2510005,2540000,490706394})
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(unknown,false,Text(2500000),SyntheticHash));
        return Task.CompletedTask;
    }
    private static Task SocketDevices()
    {
        const string basic="[stackable type]\n`[etc]` 0\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n"
            +"[action type]\n`[add equipment socket]`\n[/action type]\n";
        const string places="[action usable place]\n`[seria room]` `[village]` `[dont use assult]`\n[/action usable place]\n";
        static bool Device(string text)=>LocalEmblemSocketCatalog.IsSocketMaterial(new GiftResourceScript(text));
        Check.True(Device(basic)&&Device(basic+places));
        foreach(string invalid in new[]{basic.Replace("[etc]","[material]"),basic.Replace("[add equipment socket]","[portable upgrade]"),
            basic.Replace("[/action type]",""),basic.Replace("socket]`","socket]` 1"),basic+"[check usable itemlevel]\n55 100\n",
            basic+places.Replace("[village]","[dungeon]")})
            Check.True(!Device(invalid));
        Check.Throws<InvalidDataException>(()=>Device(basic+"[action type]\n`[add equipment socket]`\n[/action type]\n"));
        return Task.CompletedTask;
    }
    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var templates=new LocalPvfItemTemplates(provider);Check.Equal(20,templates.Prepare(Ids));
        Check.True(templates.PreparedTemplateIds.Order().SequenceEqual(Ids.Order()));
        var index=provider.ReadIndex("stackable",1024*1024);
        // The local 4CA336BC resource set was independently checked with the
        // installed reader. Pin the ordered set as a whole, never mix versions.
        var actual=Ids.Select(id=>provider.Probe(index.Entries[id]).Sha256).ToArray();
        var digest=System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(string.Concat(actual)));
        const string local="E148D741F259209B788E9ABE3B3D7A0BDCA7DEF633FC7A80D5BD0CF9D4F7D05B";
        if(Convert.ToHexString(digest)!=local)Check.True(actual.SequenceEqual(PinnedHashes),"Unrecognized Daphne emblem resource set");
        var sockets=new LocalEmblemSocketCatalog(provider);
        foreach(uint device in new uint[]{2749124,490709680})
            Check.Equal(provider.Probe(index.Entries[device]).Sha256,sockets.SocketMaterialHash(device));
        Check.True(sockets.SocketMaterialHash(490709626) is null&&sockets.SocketMaterialHash(2500026) is null);
        Check.True(sockets.SocketEquipment(400330400) is null&&sockets.SocketEquipment(27098) is null);
        Check.True(sockets.SocketEquipment(400070174) is {Rarity:0,WornSlot:14});
        Check.True(sockets.SocketEquipment(100322708) is {Rarity:2,WornSlot:21});
        Check.True(sockets.EquipmentSocketTypes(21).SequenceEqual(new ushort[]{1,1}));
        Check.Equal(1,sockets.EmblemColor(2500026));Check.Equal(1,sockets.EmblemColor(2500023));
        for(int i=0;i<Ids.Length;i++)
        {
            Check.Equal(1<<(Socket(Ids[i])-'A'),sockets.EmblemColor(Ids[i]));
            Core(templates.Get(Ids[i])??throw new InvalidDataException("Pinned shop emblem was not prepared"),Ids[i],actual[i]);
        }
        Check.Equal("stackable/emblem/red/dimemblem_redstr.stk",index.Entries[2500000]);
        Check.Equal(20,templates.Prepare(Ids));return Task.CompletedTask;
    }
}
