using System.IO;
using System.Text;
using System.Threading.Tasks;
using DNF115CN.Game.Protocol;
using DNF115CN.Server.Diagnostics;
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace DNF115CN.Server.Api;

public static class BufferRentalGameApi
{
	private const string EmptyFallbackJson = "{\"error\":0,\"buffer_rental\":[],\"buffer_rental_statistic\":[]}";

	public static void Map(WebApplication app, ServerComposition composition)
	{
		app.MapPost("/", HandlePostAsync).WithOrder(-10);
		app.MapPost("/api", HandlePostAsync).WithOrder(-10);
		async Task HandlePostAsync(HttpContext http)
		{
			string text = string.Empty;
			using (StreamReader reader = new StreamReader(http.Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, -1, leaveOpen: true))
			{
				text = await reader.ReadToEndAsync(http.RequestAborted).ConfigureAwait(continueOnCapturedContext: false);
			}
			string text2;
			if (composition.RepresentativeCharacter != null && Cn115RepresentativeCharacterService.IsCharacterInfoRequest(text))
			{
				text2 = composition.RepresentativeCharacter.HandleHttpRequestJson(text);
				composition.Log.Write(LogLevel.Debug, "REPRESENT-CHAR", $"HTTP {http.Request.Method} {http.Request.Path} reqLen={text.Length} respLen={text2.Length}");
			}
			else
			{
				text2 = ((composition.BufferRental == null) ? "{\"error\":0,\"buffer_rental\":[],\"buffer_rental_statistic\":[]}" : composition.BufferRental.HandleHttpRequestJson(text));
				composition.Log.Write(LogLevel.Debug, "BUFFER-RENTAL", $"HTTP {http.Request.Method} {http.Request.Path} reqLen={text.Length} respLen={text2.Length}");
			}
			http.Response.StatusCode = 200;
			http.Response.ContentType = "application/json; charset=utf-8";
			await http.Response.WriteAsync(text2, Encoding.UTF8, http.RequestAborted).ConfigureAwait(continueOnCapturedContext: false);
		}
	}
}
