#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115IndependentWeekly
{
    private bool specialAttached;

    // [SERVER_POLICY V5-W96-5] Opt-in local mission, not an assertion about the native 8734 menu.
    // Removed quest IDs are never synthesized in character_finished_quest. For Gent, the five current
    // same-map repeat quests 12186..12190 all use 12122. For the level-100 pair we require the real
    // Oculus chapter 12167 as a conservative local gate, NOT a proven equivalent of 12185.
    private sealed record SpecialRoute(int Mission, int Listed, int Gate, int Goal, int Level,
        int Counter, int Limit, byte FirstDifficulty, int[] Aliases);

    public void AttachSpecialRewards(SqliteCharacterStore characters,Cn115ContentRewards rewards)
    {
        if(characters.WeeklyChallengeProjection!=null || characters.WeeklySpecialProjection!=null)throw new InvalidOperationException("Duplicate special projection");
        var routes=new SpecialRoute[]{
            new(1,12121,12122,12,96,100000002,6,0,[]),
            new(8,12143,12143,18,98,100000176,3,1,[]),
            new(8,12143,12143,18,98,100000177,3,1,[]),
            new(26,12185,12167,12,100,100000178,2,2,[]),
            new(26,12185,12167,12,100,100000179,2,2,[100000180,100000181])
        };
        var pvf=new PvfDungeonSpecialRewardCatalog(live.Source.Read(PvfDungeonSpecialRewardCatalog.Path));
        var pools=new Dictionary<(uint,byte),SpecialRoute>();
        var recipes=new Dictionary<uint,PvfContentRewardRecipe>();
        foreach(var route in routes)
        {
            var m=catalog.Missions[route.Mission];
            var entry=pvf.Dungeons[route.Counter];
            if(m.Type!=5 || m.ClearQuest!=route.Listed || m.Target!=route.Goal || m.Values is not [0] ||
               entry.Id!=route.Counter || entry.Limit!=route.Limit || !entry.Aliases.SequenceEqual(route.Aliases))
                throw new InvalidDataException("Unexpected weekly special definition");
            // Only the authored kind-0 pool. No guess about kind-1 eligibility or historical dates.
            foreach(int id in entry.Aliases.Prepend(entry.Id))
            {
                string name=live.Documents.Resolve("dungeon",live.Documents.Index("dungeon")[id]);
                string type=Cn115DungeonKinds.ReadPvfType(live.Source.Read(name))??"";
                if(!m.Dungeons.Contains(type,StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException("Weekly special dungeon mismatch");
                for(byte diff=route.FirstDifficulty;diff<=route.FirstDifficulty+1;diff++)
                {
                    var pool=entry.Roots.Where(x=>x.Kind==0 && x.Difficulty==diff && x.Subselector==0 && x.Weight>0).ToArray();
                    if(pool.Length!=(route.Mission==1?2:3) || pool.Any(x=>x.Count!=1 || x.Condition!=null))
                        throw new InvalidDataException("Weekly special root mismatch");
                    foreach(var row in pool)
                    {
                        if(recipes.ContainsKey(row.Recipe))continue;
                        var recipe=row.Recipe is 10313337 or 10313338 or 10313339 or 10313348 or 10313349 or 10313350
                            ? PvfContentRewardRecipe.WeeklySmart(live.Items.FindStackable(checked((int)row.Recipe))??throw new InvalidDataException("Missing smart reward"),type)
                            : live.GetContentRewardRecipe(row.Recipe);
                        if(recipe.Id!=row.Recipe)throw new InvalidDataException("Weekly special recipe drift");
                        recipes.Add(row.Recipe,recipe);
                    }
                    pools.Add(((uint)id,diff),route);
                }
            }
        }
        characters.WeeklySpecialProjection=(db,tx,account,actor,run,dungeon,difficulty)=>
        {
            // [SERVER_POLICY] Trace has no 9650 pool in this baseline. Recipe 0 is an
            // explicit direct-material receipt, never passed to the PVF recipe resolver.
            bool trace=dungeon==9650 && difficulty==1;
            if(!pools.TryGetValue((dungeon,difficulty),out var t) && !trace)return;
            var instant=Now(account,actor);var stamp=period(instant);
            void Current(){if(period(Now(account,actor))!=stamp)throw new InvalidDataException("Special reward period changed");}
            if(trace)
            {
                WeeklySpecialDraw Direct()=>new(0,planner(10312874,1)??throw new InvalidDataException("Missing Trace material"));
                store.ProjectSpecial(db,tx,account,actor,run,dungeon,difficulty,9650,15,25,12167,100,
                    stamp,instant.ToUnixTimeSeconds(),definitions,Direct,planner,Current);
                return;
            }
            if(t==null)return;
            WeeklySpecialDraw Draw()
            {
                var random=Random.Shared;var root=pvf.RollNormal(t.Counter,difficulty,0,random);
                var selected=recipes[root.Recipe].Roll(root.Count,random);
                var grants=rewards.ResolveSelections(selected,"weekly96-special",random);
                Cn115ContentRewards.Validate(grants);
                return new(root.Recipe,grants.Select(g=>g.Item).ToArray());
            }
            store.ProjectSpecial(db,tx,account,actor,run,dungeon,difficulty,t.Counter,t.Limit,t.Mission,t.Gate,
                t.Level,stamp,instant.ToUnixTimeSeconds(),definitions,Draw,planner,Current);
        };
        characters.WeeklyChallengeProjection=(db,tx,account,actor,chain,week)=>
        {
            var now=Now(account,actor);
            // An old last-room snapshot can finish after rollover but never awards the new week.
            if(period(now).Week!=week)return;
            void Current(){if(period(Now(account,actor)).Week!=week)throw new InvalidDataException("Challenge week changed");}
            string key="siroco-challenge:"+chain;
            string marker=FormattableString.Invariant($"{key}:{account}:{actor}:{week}:100000539");
            string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(marker)));
            var fact=new Weekly96Fact(key,hash,new Dictionary<int,int>{{37,1}});
            var view=store.Run(account,actor,week,now.ToUnixTimeSeconds(),catalog.Level,definitions,null,0,fact,planner,Current,db,tx);
            if(!view.Enabled || view.Slots.Count(s=>s.Mission==37)!=1)throw new InvalidDataException("Challenge assignment changed");
        };
        specialAttached=true;
    }
}
