using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Preheated PVF shop/NPC edges and ordinary recovery products. No handler interprets resource tokens.</summary>
public sealed partial class LocalCommerceCatalog : ILocalCommerceCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly Dictionary<(ushort Town,ushort Area,uint Npc,uint Shop,byte Job,uint Item),LocalNpcOffer> _npc=[];
    private readonly Dictionary<(ushort Town,ushort Area,uint Npc),byte> _placements=[];
    private readonly HashSet<(uint Npc,uint Shop)> _dungeonShops=[];
    private readonly Dictionary<(uint Npc,uint Shop,byte Job,uint Item),LocalNpcOffer> _dungeonNpc=[];
    private readonly Dictionary<uint,LocalCashOffer> _cash=[];
    private readonly Dictionary<uint,uint> _sale=[];
    private readonly Dictionary<uint,LocalDisassemblyRecipe> _disassembly=[];
    private bool _prepared;
    private ImmutableDictionary<uint,LocalCashPackageOffer> _packages=ImmutableDictionary<uint,LocalCashPackageOffer>.Empty;
    public ImmutableArray<uint> TemplateIds=>_npc.Values.Concat(_dungeonNpc.Values).SelectMany(o=>o.Materials.Select(m=>m.TemplateId).Append(o.TemplateId)).Concat(_cash.Values.Where(o=>o.TargetBagExpansion==0 && !o.RevivalCoins && o.PetTemplate is null).Select(o=>o.TemplateId))
        .Concat(_packages.Values.SelectMany(package=>package.Contents.Select(r=>r.Template.TemplateId)))
        .Concat(_cash.Values.SelectMany(offer=>offer.BonusItems.Select(bonus=>bonus.TemplateId)))
        .Concat(_disassembly.Values.SelectMany(r=>r.Additional.Append(r.Cube).Append(r.Expanded).Where(id=>id!=0))).Distinct().ToImmutableArray();
    public LocalCommerceCatalog(PvfResourceProvider resources)=>_resources=new(resources);
    public static LocalCommerceCatalog Parse(IReadOnlyDictionary<string,string> texts,IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices)
        =>new(new CommerceResourceTexts(texts,indices));
    private LocalCommerceCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public int Prepare()
    {
        if(_prepared)return _npc.Count+_dungeonNpc.Count+_cash.Count;
        string town=_resources.Text(_resources.Resolve("town",38));var npcCatalog=new LocalPvfNpcShopCatalog(_resources);
        var supported=new HashSet<uint>();
        foreach(Match block in Regex.Matches(town,@"(?ims)^\[area\]\s*(.*?)^\[/area\]"))
        {
            string body=block.Groups[1].Value;var header=Regex.Match(body,@"^\s*(\d+)\s+`([^`]+\.map)`");
            if(!header.Success || !ushort.TryParse(header.Groups[1].Value,out ushort area) || area>2 || Regex.IsMatch(body,@"(?im)^\[(?:phase|need quest|need quest or|except quest)\]"))continue;
            double level=CommerceResourceTexts.Number(body,"need level",-1);if(level is <1 or >255 || level!=Math.Truncate(level))continue;
            string path=header.Groups[2].Value.Replace('\\','/');if(!path.StartsWith("map/",StringComparison.OrdinalIgnoreCase))path="map/"+path;
            string placement=CommerceResourceTexts.Block(_resources.Text(path),"NPC");
            var placementRows=Regex.Matches(placement,@"\G\s*(\d+)\s+`\[(?:left|right)\]`\s+-?\d+\s+-?\d+\s+-?\d+");
            int consumed=placementRows.Count==0?0:placementRows[^1].Index+placementRows[^1].Length;
            if(!string.IsNullOrWhiteSpace(placement[consumed..]))continue;
            foreach(Match row in placementRows)
            {
                uint npc=uint.Parse(row.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);_placements[(38,area,npc)]=(byte)level;
                string script=_resources.Text(_resources.Resolve("npc",npc));
                foreach(Match role in Regex.Matches(CommerceResourceTexts.Block(script,"role"),@"`\[item shop\]`\s+(\d+)",RegexOptions.IgnoreCase))
                {
                    uint shop=uint.Parse(role.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);string shopScript=_resources.Text(_resources.Resolve("itemshop",shop));
                    for(byte job=0;job<16;job++)
                    {
                        HashSet<long> items;try{items=LocalPvfNpcShopCatalog.ParseProducts(shopScript,job);}catch(InvalidDataException){continue;}
                        var character=new LocalCharacter(1,0,"catalog",job,255,0,0,new(ImmutableDictionary<string,long>.Empty),38,area,0,0,0,0,"");
                        foreach(long id in items)
                        {
                            try{var offer=npcCatalog.Resolve(character,npc,shop,id);_npc[(38,area,npc,shop,job,(uint)id)]=new((uint)id,checked((uint)offer.UnitPrice),offer.Equipment);supported.Add((uint)id);}
                            catch(InvalidDataException){/* Unsupported products remain unavailable; no partial delivery. */}
                        }
                    }
                }
            }
        }
        PrepareEmblemShop(supported,npcCatalog);
        PrepareSkyCastleMerchant();
        // Only the matched native clear-visible Delilah role is admitted.
        // Placement remains a fact of the current parsed dungeon room.
        if(_resources.TryResolve("npc",1000) is {} delilahPath)
        {
            string npcScript=_resources.Text(delilahPath);
            var roles=Regex.Matches(CommerceResourceTexts.Block(npcScript,"role"),@"`\[simple shop\]`\s+(\d+)",RegexOptions.IgnoreCase);
            if(CommerceResourceTexts.Section(npcScript,"visible on dungeon clear").Trim()=="1")
                foreach(Match role in roles)
                {
                    uint shop=uint.Parse(role.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);
                    if(shop!=1000)continue;
                    string script=_resources.Text(_resources.Resolve("itemshop",shop));
                    if(CommerceResourceTexts.Section(script,"NPC").Trim()!="1000")continue;
                    // Validate the closed shop grammar even when no product is supported.
                    try{LocalPvfNpcShopCatalog.ParseProducts(script,0);}catch(InvalidDataException){continue;}
                    _dungeonShops.Add((1000,shop));
                    for(byte job=0;job<16;job++)
                        foreach(long id in LocalPvfNpcShopCatalog.ParseProducts(script,job))
                        {
                            try
                            {
                                bool equipment=_resources.TryResolve("equipment",id) is {};
                                string definition=_resources.Text(_resources.Resolve(equipment?"equipment":"stackable",id));
                                var offer=LocalPvfNpcShopCatalog.DungeonOffer((uint)id,definition,equipment);
                                foreach(var material in offer.Materials)
                                    if(_resources.TryResolve("equipment",material.TemplateId) is not null || _resources.TryResolve("stackable",material.TemplateId) is null)
                                        throw new InvalidDataException("Dungeon shop purchase material is not stackable");
                                _dungeonNpc[(1000,shop,job,(uint)id)]=offer;supported.Add((uint)id);
                                foreach(var material in offer.Materials)supported.Add(material.TemplateId);
                            }
                            catch(InvalidDataException){/* Unsupported products remain unavailable without relaxing merchant placement. */}
                        }
                }
        }
        var cashCatalog=new LocalPvfCashShopCatalog(_resources);
        foreach(uint commodity in cashCatalog.Commodities)
        {
            var character=new LocalCharacter(1,0,"catalog",0,255,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
            try{var offer=cashCatalog.Resolve(character,commodity);_cash.Add(commodity,new(commodity,(uint)offer.Item,(uint)offer.Count,(uint)offer.Cera));supported.Add((uint)offer.Item);}
            catch(InvalidDataException){ }
        }
        foreach(var offer in cashCatalog.Coins())_cash.Add(offer.Commodity,offer);
        foreach(var offer in cashCatalog.PetEggs())_cash.Add(offer.Commodity,offer);
        foreach(var offer in LocalPvfCashPackageCatalog.Prepare(_resources)){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        _packages=LocalPvfCashPackageUse.Prepare(_resources).ToImmutableDictionary(package=>package.Template.TemplateId);
        foreach(var offer in LocalPvfCashDisguiseCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);
        foreach(var offer in LocalPvfCashMaterialCatalog.Prepare(_resources)){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalPvfInventoryExpansionCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);
        _resources.Text("etc/disjoint.etc");
        foreach(uint id in supported)PreheatItem(id);
        _prepared=true;return _npc.Count+_dungeonNpc.Count+_cash.Count;
    }
    // Explicit startup preload also covers already saved ordinary instances and reward inputs.
    public void PreheatItem(uint id)
    {
        bool equipment=_resources.TryResolve("equipment",id) is {};string text=_resources.Text(_resources.Resolve(equipment?"equipment":"stackable",id));
        double raw=CommerceResourceTexts.Number(text,"value",CommerceResourceTexts.Number(text,"price",-1));
        if(raw<0 || raw>uint.MaxValue || raw!=Math.Truncate(raw) || CommerceResourceTexts.Number(text,"not for sale")!=0 || CommerceResourceTexts.Number(text,"cannot sell")!=0)return;
        long value=(long)raw;if(equipment)
        {var rates=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(_resources.Text("equipment/pricetable.tbl"),"rate"));if(rates.Length==0 || rates[0] is <=0 or >1000 || rates[0]!=Math.Truncate(rates[0]))throw new InvalidDataException("Equipment sell rate invalid");_sale[id]=(uint)Math.Max(1,checked(value*(long)rates[0])/1000);
            try{var recipe=LocalDisassemblyRecipe.Parse(id,text,_resources.Text("etc/disjoint.etc"));foreach(uint reward in recipe.Additional.Append(recipe.Cube).Append(recipe.Expanded).Where(x=>x!=0))
                    if(_resources.TryResolve("equipment",reward)!=null || _resources.TryResolve("stackable",reward)==null)throw new InvalidDataException("Disassembly reward is not stackable");
                _disassembly[id]=recipe;}catch(InvalidDataException){ }}
        else _sale[id]=(uint)(value/5);
    }
    private void Ready(){if(!_prepared)throw new InvalidOperationException("Commerce catalog must be prepared before accepting requests");}
    public void RequireNpc(LocalCharacter character,uint npc)
    {
        Ready();
        if(character.Town==40&&character.Area==7&&npc==317)
        {RequireSkyCastleMerchant(character);return;}
        if(character.Town==40&&character.Area==3&&npc==30)
        {RequireEmblemArea(character);return;}
        if(!_placements.TryGetValue((character.Town,character.Area,npc),out byte minimum) || character.Level<minimum)throw new InvalidDataException("NPC is absent or current area is not eligible");
    }
    public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)
    {RequireNpc(character,npc);return _npc.GetValueOrDefault((character.Town,character.Area,npc,shop,character.Job,template))??throw new InvalidDataException("NPC/shop/job/product is unavailable or has unsupported rules");}
    public void RequireDungeonShop(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop)
    {
        Ready();
        if(string.IsNullOrWhiteSpace(dungeon.ResourceHash) || !LocalDungeonNavigation.OrderedRooms(dungeon).Contains(room)
            || !HasDungeonMerchant(dungeon,room,npc) || !_dungeonShops.Contains((npc,shop)))
            throw new InvalidDataException("NPC/shop is absent from the cleared dungeon room");
    }
    private static bool HasDungeonMerchant(LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc)
    {
        if(room.NpcTemplates.Contains(npc))return true;
        // The matched client exposes Delilah after quest3170 clears map57918,
        // although that map has no static NPC row. Keep this observed exception
        // scoped to its exact quest maze and boss room; run/clear gates stay in Game.
        return npc==1000 && dungeon.Id==13 && dungeon.MazeIndex==2
            && dungeon.QuestConnections.SetEquals(new ushort[]{3170})
            && room.MapId==57918 && room.X==dungeon.BossX && room.Y==dungeon.BossY;
    }
    public LocalNpcOffer ResolveDungeonNpc(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop,uint template)
    {
        RequireDungeonShop(character,dungeon,room,npc,shop);
        return _dungeonNpc.GetValueOrDefault((npc,shop,character.Job,template))??throw new InvalidDataException("Dungeon NPC product is unavailable or has unsupported pricing rules");
    }
    public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)
    {Ready();return _cash.GetValueOrDefault(commodity)??throw new InvalidDataException("Cash recovery product is unavailable or requires a special delivery owner");}
    public LocalCashPackageOffer ResolvePackage(uint template)
    {Ready();return _packages.GetValueOrDefault(template)??throw new InvalidDataException("Cash package opening is unavailable");}
    public uint SalePrice(uint template)
    {Ready();return _sale.TryGetValue(template,out uint price)?price:throw new InvalidDataException("Sale product is unavailable or requires unsupported rules");}
    public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)
    {
        Ready();if(!_disassembly.TryGetValue(template,out var recipe))throw new InvalidDataException("Equipment disassembly product is unavailable or has unsupported rules");
        return recipe.Roll(random);
    }
}
