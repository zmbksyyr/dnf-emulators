using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    internal PvfResourceProvider? WardrobeResources {get;init;}
    private static readonly string[] AvatarJobs=["sm","ft","gn","mg","pr","gg","th","fm","mm","sm","mg","sg","kn","dl","pg","gb"];
    private static readonly string[] AvatarParts=["cap","hair","face","neck","coat","belt","pants","shoes","skin","weapon","aura"];
    private sealed record Fitting(GmCatalogItem Item,string Part);
    private sealed record WardrobeFrame(int Index,int Delay);
    private sealed record WardrobeMotion(string Key,WardrobeFrame[] Frames);
    private readonly ConcurrentDictionary<(int Job,bool Local),WardrobeMotion[]> wardrobeMotions=new();
    private static readonly (string Key,string Section)[] WardrobeActions=
    [
        ("stand","waiting"),("walk","move"),("dash","dash"),("rest","rest"),
        ("attack","attack"),("sit","sit")
    ];

    // Frame indices are local to the class's body atlas. In particular, frame 0 is
    // an attack for the swordsman, not a universal idle pose.
    private WardrobeMotion[] ReadWardrobeMotions((int Job,bool Local) request)
    {
        var (job,local)=request;
        const int budget=1024*1024;
        var resources=WardrobeResources;
        if(resources==null)return [];
        string character,folder;
        try
        {
            if(!resources.ReadIndex("character",budget).Entries.TryGetValue(job,out var path))return [];
            character=resources.ReadText(path,budget);
            folder=path[..(path.LastIndexOf('/')+1)];
        }
        catch(Exception e) when(e is IOException or InvalidDataException){return [];}

        List<WardrobeMotion> result=[];
        foreach(var (key,section) in WardrobeActions)
        {
            var match=Regex.Match(character,@"(?im)^\["+section+@" motion\]\s*`([^`]+\.ani)`");
            if(!match.Success)continue;
            try
            {
                string animation=resources.ReadText(folder+match.Groups[1].Value,budget);
                var frames=new List<WardrobeFrame>();
                foreach(var block in Regex.Split(animation,@"(?i)\[FRAME\d+\]").Skip(1))
                {
                    var image=Regex.Match(block,@"\[IMAGE EX\]\s+0\s+(\d+)");
                    var delay=Regex.Match(block,@"\[DELAY\]\s+(\d+)");
                    int index=ParseInt(image.Groups[1].Value,-1),ms=ParseInt(delay.Groups[1].Value,0);
                    if(index is <0 or >500||ms<=0){frames.Clear();break;}
                    // A long hold waits for game input. Show the actual held pose
                    // instead of inventing a timer for that action in the viewer.
                    if(ms>=5000){frames.Clear();frames.Add(new(index,ms));break;}
                    frames.Add(new(index,ms));
                }
                // In browser-local mode the image archive lives on the administrator's machine.
                if(frames.Count!=0&&(local||TryFittingLayer(job,"skin","body",job==9?10:0,0,frames[0].Index,out _)))
                    result.Add(new(key,frames.ToArray()));
            }
            catch(Exception e) when(e is IOException or InvalidDataException){/* Other poses can still load. */}
        }
        return result.ToArray();
    }

    private readonly ConcurrentDictionary<int,Dictionary<long,Fitting>> closets=new();
    private async Task<Dictionary<long,Fitting>> Closet(int job)
    {
        if(closets.TryGetValue(job,out var closet))return closet;
        var catalog=await CatalogAsync();
        return closets.GetOrAdd(job,j=>
        {
            Dictionary<long,Fitting> result=new();
            foreach(var row in catalog)
            {
                if(!row.Path.Contains("avatar/",StringComparison.OrdinalIgnoreCase)
                    ||row.Jobs!="all"&&!row.Jobs.Split(',').Contains(JobLabels[j]))continue;
                var segments=row.Path.Split('/');
                if(segments.Length<6||segments[3] is not ("avatar" or "at_avatar")||!AvatarParts.Contains(segments[4]))continue;
                result.TryAdd(row.Id,new(row,segments[4]));
            }
            return result;
        });
    }

    private void MapWardrobe(WebApplication web)
    {
        web.MapGet("/api/wardrobe/{job:int}/{view}",async (int job,string view,HttpContext context)=>
        {
            if(job<0||job>=AvatarJobs.Length)return NotFound();
            var q=context.Request.Query;
            int Param(string name,int fallback=0)=>ParseInt(q[name],fallback);
            if(view=="profile")
            {
                return JsonResult(new {motions=wardrobeMotions.GetOrAdd((job,q["local"]=="1"),ReadWardrobeMotions)});
            }
            if(view=="frame")return FittingFrame(job,q["part"].ToString(),q["layer"].ToString(),
                Param("variation"),Param("palette"),Param("frame"),context);
            var closet=await Closet(job);
            if(view=="sets")
            {
                var sets=closet.Values.Where(r=>r.Item.SetId>0).GroupBy(r=>r.Item.SetId)
                    .Where(g=>g.Select(r=>r.Part).Distinct().Count()>=3)
                    .Select(g=>new {number=g.Key,items=g.DistinctBy(r=>r.Part).Select(r=>r.Item.Id).Take(9)})
                    .OrderBy(g=>g.number);
                return JsonResult(sets);
            }
            if(view!="items")return NotFound();
            string part=q["part"].ToString(),term=q["q"].ToString().Trim();
            int offset=Math.Max(0,Param("offset")),limit=Math.Clamp(Param("limit",24),1,100);
            var results=closet.Values.Where(r=>r.Part==part&&(term.Length==0||r.Item.Id.ToString().Contains(term,StringComparison.Ordinal)
                ||r.Item.Name.Contains(term,StringComparison.OrdinalIgnoreCase))).ToArray();
            return JsonResult(new {total=results.Length,items=results.Skip(offset).Take(limit)
                .Select(r=>new {id=r.Item.Id,name=DisplayName(r.Item),part=r.Part,hasPreview=WardrobeResources!=null&&part is not ("aura" or "weapon")})});
        });
        web.MapGet("/api/wardrobe/{job:int}/items/{id:long}",async (int job,long id)=>
        {
            if(job<0||job>=AvatarJobs.Length||!(await Closet(job)).TryGetValue(id,out var row))return NotFound();
            return JsonResult(new {id,name=DisplayName(row.Item),part=row.Part,look=Look(job,row)});
        });
    }
    private object? Look(int job,Fitting row)
    {
        if(WardrobeResources==null||row.Part is "weapon" or "aura")return null;
        try
        {
            string script=WardrobeResources.ReadText(row.Item.Path,1024*1024);
            var sections=script.Split("[animation job]");
            // Some outfits repeat the class header before the actual variation.
            string text=sections.FirstOrDefault(s=>s.TrimStart().StartsWith("`["+JobLabels[job]+"]`",StringComparison.OrdinalIgnoreCase)
                &&s.Contains("[variation]",StringComparison.Ordinal))??sections.Last();
            var variant=Regex.Match(text,@"\[variation\]\s+(\d+)\s+(\d+)");
            if(!variant.Success)return null;
            // A garment can repeat [layer variation] before and behind the body.
            // Skin resources specify a variation on the body, not a clothing layer.
            var parts=Regex.Matches(text,@"\[layer variation\]\s*([^\[]+)")
                .SelectMany(layer=>Regex.Matches(layer.Groups[1].Value,@"(-?\d+)\s+`([a-zA-Z0-9_]+)`"))
                .Select(m=>new{order=ParseInt(m.Groups[1].Value,0),name=m.Groups[2].Value.ToLowerInvariant()})
                .Distinct().ToArray();
            if(row.Part=="skin")parts=[new{order=0,name="body"}];
            if(parts.Length==0)return null;
            return new {part=row.Part,variation=ParseInt(variant.Groups[1].Value,0),palette=ParseInt(variant.Groups[2].Value,0),layers=parts};
        }
        catch(Exception e) when(e is IOException or InvalidDataException){return null;}
    }
    private IResult FittingFrame(int job,string part,string layer,int variant,int palette,int frame,HttpContext context)
    {
        if(!AvatarParts.Contains(part)||variant is <0 or >9999||palette is <0 or >9999||frame is <0 or >500
            ||layer.Length>32||!Regex.IsMatch(layer,"^[a-z0-9_]+$"))return NotFound();
        if(!TryFittingLayer(job,part,layer,variant,palette,frame,out var png))return NotFound();
        context.Response.Headers.CacheControl="private,max-age=3600";
        return Results.File(png,"image/png");
    }

    private bool TryFittingLayer(int job,string part,string layer,int variant,int palette,int frame,out byte[] png)
    {
        string folder=job switch{13=>"demoniclancer",15=>"gunblader",_=>JobLabels[job].Split(' ')[^1]};
        string equipment=JobLabels[job].StartsWith("at ",StringComparison.Ordinal)?"atequipment":"equipment";
        var split=layer.Split('_',2);
        string suffix=split.Length==2?split[1]:"";
        string prefix=$"character/{folder}/{equipment}/avatar/{part}/{AvatarJobs[job]}_{split[0]}";
        string path=$"{prefix}{variant:00}{palette:00}{suffix}.img";
        return icons.TryLayer(path,frame,0,out png)
            ||palette!=0&&icons.TryLayer($"{prefix}{variant:00}00{suffix}.img",frame,palette,out png);
    }
}
