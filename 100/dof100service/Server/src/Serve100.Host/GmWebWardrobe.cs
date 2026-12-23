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
                return JsonResult(new {motions=new[]{new {key="stand",frames=new[]{new {index=0,delay=250}}}}});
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
            string text=sections.FirstOrDefault(s=>s.TrimStart().StartsWith("`["+JobLabels[job]+"]`",StringComparison.OrdinalIgnoreCase))??sections.Last();
            var variant=Regex.Match(text,@"\[variation\]\s+(\d+)\s+(\d+)");
            var layers=Regex.Match(text,@"\[layer variation\]\s*([^\[]+)");
            if(!variant.Success||!layers.Success)return null;
            var parts=Regex.Matches(layers.Groups[1].Value,@"(-?\d+)\s+`([a-zA-Z0-9_]+)`")
                .Select(m=>new{order=ParseInt(m.Groups[1].Value,0),name=m.Groups[2].Value.ToLowerInvariant()}).ToArray();
            if(parts.Length==0)return null;
            return new {part=row.Part,variation=ParseInt(variant.Groups[1].Value,0),palette=ParseInt(variant.Groups[2].Value,0),layers=parts};
        }
        catch(Exception e) when(e is IOException or InvalidDataException){return null;}
    }
    private IResult FittingFrame(int job,string part,string layer,int variant,int palette,int frame,HttpContext context)
    {
        if(!AvatarParts.Contains(part)||variant is <0 or >9999||palette is <0 or >9999||frame is <0 or >500
            ||layer.Length>32||!Regex.IsMatch(layer,"^[a-z0-9_]+$"))return NotFound();
        string folder=JobLabels[job].Split(' ')[^1];
        string equipment=JobLabels[job].StartsWith("at ",StringComparison.Ordinal)?"atequipment":"equipment";
        var split=layer.Split('_',2);
        string suffix=split.Length==2?split[1]:"";
        string prefix=$"character/{folder}/{equipment}/avatar/{part}/{AvatarJobs[job]}_{split[0]}";
        string path=$"{prefix}{variant:00}{palette:00}{suffix}.img";
        if(icons.TryLayer(path,frame,0,out var png)
            ||palette!=0&&icons.TryLayer($"{prefix}{variant:00}00{suffix}.img",frame,palette,out png))
        {
            context.Response.Headers.CacheControl="private,max-age=3600";
            return Results.File(png,"image/png");
        }
        return NotFound();
    }
}
