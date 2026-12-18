using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Prepare frozen PVF facts before submitting the session command. No archive reads under the SQLite writer.
public sealed class LocalWeaponSkinCatalog(PvfResourceProvider provider,LocalPlayerMailPolicy carrying)
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private ImmutableHashSet<uint>? _weapons;
    private readonly object _gate=new();

    public LocalWeaponSkinDefinition Prepare(uint id,uint recipe)
    {
        lock(_gate)
        {
            _weapons??=Regex.Matches(_resources.Text("etc/weaponskiniteminfo.dat"),@"(?:^|\s)(\d+)\s+\d+\s+`[^`]*`\s+\d+\s+\d+(?=\s|$)",
                RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2)).Select(m=>uint.Parse(m.Groups[1].Value)).ToImmutableHashSet();
            if(!_weapons.Contains(id))throw new InvalidDataException("Weapon is absent from the PVF appearance list");
            string path=_resources.Resolve("equipment",id),text=_resources.Text(path);
            LocalDisassemblyRecipe.RequireDisassemblable(text);
            var tokens=LocalPvfItemTemplates.HasQualificationField(text)?_resources.WeaponRequirementTokens(path):null;
            var weapon=LocalPvfItemTemplates.Parse(id,true,text,_resources.Hash(path),tokens);
            if(weapon.Kind!=LocalItemKind.Weapon)throw new InvalidDataException("Weapon appearance refers to non-weapon equipment");
            return new(weapon,recipe==0?null:Recipe(recipe));
        }
    }

    private LocalWeaponSkinRecipe Recipe(uint id)
    {
        string recipes=Regex.Replace(_resources.Text("skin/weaponskincontainer.etc"),@"\s+"," ").Trim();
        if(recipes!="[make enchanted skin] [recipe] 1 [enchanted result] 490012391 [material] 490704427 `fixed` 1 [/material] [/recipe] "+
            "[recipe] 2 [enchanted result] 10308800 [material] 490704411 `fixed` 1 [/material] [/recipe] [/make enchanted skin]"||id is not (1 or 2))
            throw new InvalidDataException("Linus recipes differ from the matched two fixed moulds");
        uint mould=id==1?490704427u:490704411u,product=id==1?LocalWeaponSkinRules.AccountSkin:LocalWeaponSkinRules.CharacterSkin;
        string source=_resources.Resolve("stackable",mould),result=_resources.Resolve("stackable",product);
        string material=_resources.Text(source),appearance=_resources.Text(result);
        string Field(string name)=>CommerceResourceTexts.Section(appearance,name).Trim();
        if(CommerceResourceTexts.Section(material,"stackable type").Trim()!="`[material]` 0"
            ||CommerceResourceTexts.Section(material,"attach type").Trim()!="`[account]`"
            ||Field("stackable type")!="`[waste]` 0"||Field("attach type")!=(id==1?"`[account]`":"`[trade]`")
            ||Field("action type")!="`[add skin storage]` 40000"||Field("action target")!="`[character]`"
            ||Field("action expiration info")!="`[unlimit]`"||Field("minimum level")!="1"||Field("usable job")!="`[all]`")
            throw new InvalidDataException("Weapon skin product binding or storage action changed");
        var item=new LocalItemTemplate(product,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,1,ushort.MaxValue,_resources.Hash(result))
            {WeaponQualification=LocalWeaponQualification.None};
        carrying.Prepare([mould,product]);
        return new(id,LocalPvfItemTemplates.Parse(mould,false,material,_resources.Hash(source)),item);
    }
}
