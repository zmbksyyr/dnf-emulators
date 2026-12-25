using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Serve100.Host;

/// <summary>GM 网页接口：拍卖行机器人（配置 / 补货清单 / 立即补货 / 一键下架）。</summary>
public sealed partial class GmWebService
{
    private void MapAuctionBot(WebApplication web)
    {
        web.MapGet("/api/auction-bot", (HttpContext context, CancellationToken token) => AuctionBotGuardAsync(async ct =>
        {
            var svc = AuctionBotService.Instance;
            if (svc is null) return Error("拍卖行机器人服务未启动。", 503);
            var state = await svc.BuildStateAsync(ct);
            await FillAuctionBotNamesAsync(state);
            return JsonResult(new { success = true, state });
        }, token));

        web.MapPost("/api/auction-bot/config", (HttpContext context, CancellationToken token) => AuctionBotWriteAsync(context, token, async (body, ct) =>
        {
            var svc = AuctionBotService.Instance!;
            var (message, state) = await svc.SaveConfigAsync(body, ct);
            return (message, 0, state);
        }));

        web.MapPost("/api/auction-bot/items", (HttpContext context, CancellationToken token) => AuctionBotWriteAsync(context, token, async (body, ct) =>
        {
            var svc = AuctionBotService.Instance!;
            var (message, state) = await svc.SaveItemsAsync(body, ct);
            return (message, state.Items.Count, state);
        }));

        web.MapPost("/api/auction-bot/restock", (HttpContext context, CancellationToken token) => AuctionBotGuardAsync(async ct =>
        {
            var svc = AuctionBotService.Instance;
            if (svc is null) return Error("拍卖行机器人服务未启动。", 503);
            try
            {
                var (message, tick, state) = await svc.RestockNowAsync(ct);
                await FillAuctionBotNamesAsync(state);
                return JsonResult(new { success = true, message, count = tick.Restocked, tick, state });
            }
            catch (InvalidDataException error) { return Error(error.Message, 409); }
            catch (Exception error) when (error is SqliteException or IOException or JsonException or InvalidOperationException or OverflowException or ArgumentException)
            {
                log.LogWarning(error, "GmAuctionBotRestockFailed");
                return Error("立即补货没有完成：" + error.Message, 503);
            }
        }, token));

        web.MapPost("/api/auction-bot/delist", (HttpContext context, CancellationToken token) => AuctionBotWriteAsync(context, token, async (body, ct) =>
        {
            var svc = AuctionBotService.Instance!;
            uint itemId = 0;
            if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("itemId", out var value))
            {
                if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long raw) && raw is >= 0 and <= uint.MaxValue) itemId = (uint)raw;
                else if (value.ValueKind == JsonValueKind.String && uint.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out uint parsed)) itemId = parsed;
                else throw new InvalidDataException("物品 ID 无效。");
            }
            var (message, count, state) = await svc.DelistAsync(itemId, ct);
            return (message, count, state);
        }));
    }

    private async Task FillAuctionBotNamesAsync(AuctionBotState state)
    {
        foreach (var item in state.Items)
        {
            if (item.ItemId is <= 0 or > uint.MaxValue) { item.Name = $"物品 #{item.ItemId}"; continue; }
            try
            {
                var known = await CatalogItemAsync(item.ItemId);
                item.Name = known is null ? $"物品 #{item.ItemId}" : DisplayName(known);
            }
            catch (Exception error) when (error is InvalidDataException or IOException or JsonException or OverflowException or InvalidOperationException)
            {
                item.Name = $"物品 #{item.ItemId}";
            }
        }
    }

    private static async Task<IResult> AuctionBotGuardAsync(Func<CancellationToken, Task<IResult>> work, CancellationToken token)
    {
        try { return await work(token); }
        catch (InvalidDataException error) { return Error(error.Message, 409); }
        catch (Exception error) when (error is SqliteException or IOException or JsonException or InvalidOperationException or OverflowException or ArgumentException)
        {
            return Error("拍卖行机器人操作没有完成：" + error.Message, 503);
        }
    }

    private async Task<IResult> AuctionBotWriteAsync(HttpContext context, CancellationToken token,
        Func<JsonElement, CancellationToken, Task<(string Message, int Count, AuctionBotState State)>> apply)
    {
        if (!NativeEditing) return Error(FullOnly, 501, true);
        if (!operators.LocalGmEnabled) return Error(AuthorizationMessage, 403);
        if (AuctionBotService.Instance is null) return Error("拍卖行机器人服务未启动。", 503);
        var body = await ReadJsonAsync(context, token);
        if (body is not { ValueKind: JsonValueKind.Object }) return Error("请求格式不正确。");
        try
        {
            var (message, count, state) = await apply(body.Value, token);
            await FillAuctionBotNamesAsync(state);
            return JsonResult(new { success = true, message, count, state });
        }
        catch (InvalidDataException error) { return Error(error.Message, 409); }
        catch (Exception error) when (error is SqliteException or IOException or JsonException or InvalidOperationException or OverflowException or ArgumentException)
        {
            log.LogWarning(error, "GmAuctionBotFailed");
            return Error("拍卖行机器人操作没有完成：" + error.Message, 503);
        }
    }
}
