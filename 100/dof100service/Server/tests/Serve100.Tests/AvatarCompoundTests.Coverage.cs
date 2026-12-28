using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class AvatarCompoundTests
{
    private static Task Eligibility()
    {
        LocalAvatarCompoundInput Parse(string grade,string flags="",string part="hat")=>
            LocalAvatarCompoundCatalog.ParseInput(12345,
                $"[equipment type]\n`[{part} avatar]` 0\n[grade]\n{grade}\n[attach type]\n`[account]`\n"+flags,Hash);
        Check.True(Parse("1").Allowed);
        Check.True(Parse("2","[impossible contents]\n`gift`\n").Allowed);
        Check.True(Parse("3","[item category]\n`clear avatar`\n") is {Allowed:true,IsClone:true});
        Check.True(!Parse("4").Allowed&&!Parse("").Allowed&&!Parse("2",part:"skin").Allowed);
        Check.True(!Parse("2","[impossible contents]\n`bind cube`\n").Allowed);
        Check.True(!Parse("2","[expiration date]\n2020 1 1\n").Allowed);
        return Task.CompletedTask;
    }

    private static PvfResourceProvider CraftProvider()=>new(
        Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));

    private static Task ActualFamilies()
    {
        using var pvf=CraftProvider();
        var normal=new LocalAvatarCompoundCatalog(pvf);
        var absolute=new LocalAbsoluteAvatarCatalog(pvf,normal);
        var unique=new LocalUniqueAvatarCatalog(pvf,normal,new LocalPlayerMailPolicy(pvf,new LocalPvfItemTemplates(pvf)));
        var bind=new List<uint>();
        var generations=new List<uint>();
        foreach(var (id,path) in pvf.ReadCommerceIndex("stackable").Entries)
        {
            string text=pvf.ReadText(path,1024*1024);
            if(text.Contains("`[bind cube]`",StringComparison.Ordinal))bind.Add(checked((uint)id));
            if(text.Contains("`[absolute bind cube]`",StringComparison.Ordinal))generations.Add(checked((uint)id));
        }
        Check.True(bind.Count>=2&&generations.Count>=23);
        int missing=0,mismatch=0,restricted=0,accepted=0,memory=0,artifacts=0;
        for(byte job=0;job<16;job++)
        {
            void Product(LocalAvatarBoxProduct p)
            {
                Check.True(p.Template.WornSlot<8&&(p.Template.UsableJobs&(1<<job))!=0);
                Check.True(p.Abilities.Any(x=>x.Key<255&&(x.Value&(1<<job))!=0),$"No valid ability {job}/{p.Template.TemplateId}");
            }
            foreach(uint id in bind)
            {
                normal.Prepare(job,id,[]);
                Check.Equal((byte?)5,normal.SourceKind(job,id));
            }
            Check.Equal((byte?)0,normal.SourceKind(job,21));
            Check.Equal((byte?)1,normal.SourceKind(job,899));
            Check.Throws<InvalidDataException>(()=>normal.PrepareSource(job,generations[0]));
            if(job<12)normal.PrepareMemory(job);
            else Check.Throws<InvalidDataException>(()=>normal.PrepareMemory(job));
            for(ushort slot=0;slot<8;slot++)
            {
                var standard=normal.Pool(job,slot)!;
                foreach(var p in standard.Ordinary.Concat(standard.Rare))Product(p);
                var pool=normal.Pool(job,slot,2683630);
                if(job>=12){Check.True(pool is null);continue;}
                Check.True(pool is {Memory:true});
                foreach(var p in pool!.Ordinary.Concat(pool.Rare))Product(p);
                Check.Equal((int)(10*(pool.BaseRate+2*pool.AdvancedRate)),LocalAvatarCompoundRules.Rates(pool,0,2).Sum());
                memory++;
            }
            foreach(uint id in generations)
            {
                try{absolute.Prepare(job,id,[]);}
                catch(InvalidDataException e)when(e.Message=="Absolute compound generation does not support this job")
                {missing++;continue;}
                catch(InvalidDataException e)when(job==12&&e.Message=="Absolute compound product differs from its frozen permanent part/job")
                {mismatch++;continue;}
                var d=absolute.Definition(job,id)!;
                Check.True(d.Grade is 1 or 2&&d.Count is 4 or 8);
                Check.Equal(8,d.Products.Length);
                foreach(var p in d.Products)Product(p);
                if((d.Source.UsableJobs&(1<<job))==0)restricted++;
                else accepted++;
            }
            unique.Prepare(job,[]);
            var u=unique.Definition(job)!;
            Check.Equal(32,u.Products.Length);
            foreach(var p in u.Products){Product(p.Product);artifacts++;}
        }
        Console.WriteLine($"C99 bind={bind.Count} baseParts=128 memoryParts={memory} C1113 tools={generations.Count} allowed={accepted} noJob={missing} badOutput={mismatch} jobMask={restricted} C1787 outputs={artifacts}");
        Check.Equal(96,memory);Check.Equal(512,artifacts);
        Check.Equal(368,missing+mismatch+restricted+accepted);
        Check.Equal(302,accepted);Check.Equal(32,missing);Check.Equal(6,mismatch);Check.Equal(28,restricted);
        return Task.CompletedTask;
    }

    private static Task ActualMaterials()
    {
        using var pvf=CraftProvider();
        string[] parts=["hat","hair","face","coat","pants","shoes","breast","waist"];
        int total=0,blocked=0,clones=0;
        int[] grades=new int[4];
        var coverage=new HashSet<(byte,ushort)>();
        foreach(var (id,path) in pvf.ReadCommerceIndex("equipment").Entries)
        {
            string text=pvf.ReadText(path,1024*1024);
            if(!text.Contains(" avatar]`",StringComparison.Ordinal))continue;
            string type=new GiftResourceScript(text).Last("equipment type");
            if(!parts.Any(x=>type.StartsWith("`["+x+" avatar]`",StringComparison.Ordinal)))continue;
            total++;
            var input=LocalAvatarCompoundCatalog.ParseInput(checked((uint)id),text,Hash);
            if(!input.Allowed){blocked++;continue;}
            grades[input.Grade]++;
            if(input.IsClone)clones++;
            for(byte job=0;job<16;job++)
                if((input.Template.UsableJobs&(1<<job))!=0)coverage.Add((job,input.Template.WornSlot));
        }
        Console.WriteLine($"Avatar material total={total} normal={grades[1]} advanced={grades[2]} rare={grades[3]} blocked={blocked} clones={clones} jobParts={coverage.Count}");
        Check.Equal(128,coverage.Count);
        Check.True(total>=117373&&grades.Skip(1).All(x=>x>0)&&blocked>0&&clones>0);
        return Task.CompletedTask;
    }
}
