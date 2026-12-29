using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private void MapSavedDataRoutes(WebApplication web)
    {
        web.MapGet("/api/characters/{id:long}/save-values",(long id)=>SaveGuard(id,_=>Task.FromResult(JsonResult(ReadSaveValues(id)))));
        web.MapPost("/api/characters/{id:long}/save-values",(long id,HttpContext context,CancellationToken token)=>SaveValues(id,context,token));
        web.MapGet("/api/characters/{id:long}/save-table",(long id,string name)=>SaveGuard(id,_=>Task.FromResult(ReadSaveTable(id,name))));
        web.MapPost("/api/characters/{id:long}/save-table",(long id,HttpContext context,CancellationToken token)=>EditSaveTable(id,context,token));
    }
}
