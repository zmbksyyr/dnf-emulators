using System;
using System.Globalization;
using System.IO;
using System.Security.Claims;
using System.Threading.Tasks;
using DNF115CN.Game.Accounts;
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DNF115CN.Server.Api;

internal static class GmPlayerAccess
{
	private const string Scheme = CookieAuthenticationDefaults.AuthenticationScheme;
	private const string Login = "/gm/ui/login.html";
	private const string Home = "/gm/ui/v2/index.html";
	private sealed record Credentials(string? Account, string? Password);

	internal static void Configure(IServiceCollection services)
	{
		services.AddDataProtection().UseEphemeralDataProtectionProvider();
		services.AddAuthentication(Scheme).AddCookie(options =>
		{
			options.Cookie.Name = "DNF115.GmPlayer";
			options.Cookie.HttpOnly = true;
			options.Cookie.SameSite = SameSiteMode.Strict;
			options.ExpireTimeSpan = TimeSpan.FromHours(4);
		});
	}

	internal static long AccountId(HttpContext http) =>
		long.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out long id) ? id : 0;

	internal static void Map(WebApplication app, ServerComposition c, string root)
	{
		app.UseRouting();
		app.UseAuthentication();
		app.Use(async (HttpContext http, Func<Task> next) =>
		{
			var request = http.Request;
			var path = request.Path;
			long owner = AccountId(http);
			if (path == "/" || path == "/index.html" || path == "/gm" || path == "/gm/ui/v2/")
			{
				http.Response.Redirect(owner > 0 ? Home : Login);
				return;
			}
			// The console can open the local CDK generator without selecting a game account.
			if (path == Login || path == "/gm/ui/login.css" || path == "/gm/ui/js/player-login.js" ||
				path == "/gm/player-login" || path == "/gm/player-logout" ||
				path == "/cdk.html" || path == "/js/cdk.js" || path == "/api/cdk/generate" || path == "/api/items/page")
			{
				await next();
				return;
			}
			if (owner <= 0)
			{
				if (path.StartsWithSegments("/gm/ui")) http.Response.Redirect(Login);
				else http.Response.StatusCode = StatusCodes.Status401Unauthorized;
				return;
			}
			bool Owned(string? id) => long.TryParse(id, out long cid) && GmV18Host.ResolveAccountId(c, cid) == owner;
			bool Self(string? id) => long.TryParse(id, out long aid) && aid == owner;
			if (request.RouteValues.TryGetValue("characterId", out var character) && !Owned(character?.ToString()) ||
				request.RouteValues.TryGetValue("accountId", out var account) && !Self(account?.ToString()) ||
				request.Query.TryGetValue("cid", out var cid) && !Owned(cid.ToString()) ||
				request.Query.TryGetValue("characterId", out var id) && !Owned(id.ToString()) ||
				request.Query.TryGetValue("accountId", out var aid) && !Self(aid.ToString()))
			{
				http.Response.StatusCode = StatusCodes.Status403Forbidden;
				return;
			}
			await next();
		});

		app.MapGet(Login, () => Results.File(Path.Combine(root, "login.html"), "text/html; charset=utf-8"));
		app.MapGet("/gm/ui/login.css", () => Results.File(Path.Combine(root, "login.css"), "text/css"));
		app.MapGet("/gm/ui/js/player-login.js", () => Results.File(Path.Combine(root, "js/player-login.js"), "text/javascript"));
		app.MapGet("/cdk.html", () => Results.File(Path.Combine(root, "cdk.html"), "text/html; charset=utf-8"));
		app.MapGet("/js/cdk.js", () => Results.File(Path.Combine(root, "js/cdk.js"), "text/javascript"));
		app.MapPost("/gm/player-login", async Task<IResult> (HttpContext http, Credentials input) =>
		{
			var (outcome, owner) = c.Accounts.VerifyCredentials(input.Account?.Trim() ?? "", input.Password ?? "");
			if (outcome != LoginOutcome.Ok || owner == null)
				return Results.Json(new { error = "游戏账号或密码不正确。" }, statusCode: 401);
			var id = new Claim(ClaimTypes.NameIdentifier, owner.AccountId.ToString(CultureInfo.InvariantCulture));
			await http.SignInAsync(Scheme, new ClaimsPrincipal(new ClaimsIdentity([id], Scheme)));
			return Results.Json(new { accountId = owner.AccountId });
		});
		app.MapPost("/gm/player-logout", async (HttpContext http) =>
		{
			await http.SignOutAsync(Scheme);
			return Results.Redirect(Login);
		});
	}
}
