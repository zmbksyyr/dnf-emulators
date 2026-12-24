using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    // Only the PVF catalog is needed. Never probe the server's ImagePacks2 for this route.
    private async Task<IResult> LocalAssetIcons(HttpContext context)
    {
        const int limit=128;
        var seen=new HashSet<uint>();
        var frames=new List<object>();
        try
        {
            string query=context.Request.Query["ids"].ToString();
            foreach(string part in query.Split(',',limit+1).Take(limit))
            {
                if(!uint.TryParse(part,out uint id)||id==0||!seen.Add(id))continue;
                var item=await CatalogItemAsync(id);
                if(item is not {IconPath: {Length: >0 and <=2048} path,IconIndex: >=0 and <=100000}
                    ||!path.EndsWith(".img",StringComparison.OrdinalIgnoreCase)
                    ||path.StartsWith('/')||path.Contains("..",StringComparison.Ordinal)
                    ||path.Contains(':')||path.Contains('\\')||path.Any(char.IsControl))continue;
                frames.Add(new {id,path,index=item.IconIndex});
            }
            context.Response.Headers.CacheControl="private, max-age=600";
            return JsonResult(frames);
        }
        catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            log.LogWarning(error,"GmLocalAssetCatalogUnavailable");
            return Error("物品图标目录暂不可用。",503);
        }
    }
}
