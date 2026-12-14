using System.Net;
using Qyokala.Server.Protocol;

namespace Qyokala.Server;

public static class HttpBootstrap
{
    public static object? Response(string path, int port, int gate)
    {
        var root = $"http://127.0.0.1:{port}";
        if (path.EndsWith("/query_client_url", StringComparison.Ordinal)) return new { ReqResult = "OK", Data = new { audit = false, area = "ASIA", urls = new { ASIA = new { worlds = new[] { new { world = 1, name = "Qyokala" } }, urls = new { HotUpdateUrl = root + "/hotupdate", ServerUrl = root + "/server_info", AnnouncementUrl = root + "/announcement", GachaRecordUrl = root + "/records" } } } } };
        if (path.EndsWith("/server_info", StringComparison.Ordinal))
        {
            var address = new { ip = "127.0.0.1", port = gate };
            return new { Code = 200, ErrorMsg = "", server_info = new[] { new { id = 1, world_id = 1, name = "Qyokala", addr = address, addrs = new[] { address }, branch = "1.0", @private = 0, tag = "Release", status = 1 } }, auth_info = new { phone = "", mail = "" } };
        }
        return null;
    }
    public static WebApplication Create(int port, int gate, Action<string, string, int>? onResponse = null, Func<Message>? gachaHistory = null)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] }); builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => { k.Listen(IPAddress.Loopback, port); k.Limits.MaxRequestBodySize = 16384; k.Limits.MaxRequestHeadersTotalSize = 16384; k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10); });
        var app = builder.Build();
        app.Run(async context =>
        {
            if (context.Request.Method is not ("GET" or "POST") || context.Request.Headers.ContainsKey("Transfer-Encoding")) { context.Response.StatusCode = 400; return; }
            var path = context.Request.Path.Value ?? "";
            if (path.EndsWith("/announcement", StringComparison.Ordinal))
            {
                context.Response.StatusCode = 200; context.Response.ContentType = "text/html; charset=utf-8"; context.Response.Headers.CacheControl = "no-store";
                await context.Response.WriteAsync("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>QyokalaPs local notices</title><style>body{font:16px system-ui;max-width:720px;margin:40px auto;padding:20px;line-height:1.6}</style><h1>Local server notices</h1><p>QyokalaPs-silver is an experimental local server.</p><p>Unavailable activities return an explicit error. Features and story progression are still being verified.</p></html>", context.RequestAborted);
                onResponse?.Invoke(context.Request.Method, path, 200); return;
            }
            if (gachaHistory != null && (path.EndsWith("/records", StringComparison.Ordinal) || path.EndsWith("/records.json", StringComparison.Ordinal)))
            {
                var history = gachaHistory(); context.Response.StatusCode = 200;
                context.Response.Headers.CacheControl = "no-store";
                if (path.EndsWith(".json", StringComparison.Ordinal))
                {
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(System.Text.Json.JsonSerializer.Serialize(history), context.RequestAborted);
                }
                else
                {
                    var rows = string.Concat(history.Rows("records").Select(r => $"<tr><td>{r.I("sequence")}</td><td>{r.I("pool")}</td><td>{r.I("item")}</td><td>{WebUtility.HtmlEncode(r.Text("tier"))}</td><td>{DateTimeOffset.FromUnixTimeSeconds(r.I("created")).UtcDateTime:u}</td></tr>"));
                    context.Response.ContentType = "text/html; charset=utf-8";
                    await context.Response.WriteAsync("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>Qyokala Gacha History</title><style>body{font:16px system-ui;max-width:900px;margin:40px auto;padding:16px}table{width:100%;border-collapse:collapse}th,td{padding:12px;text-align:left;border-bottom:1px solid #ddd}</style><h1>Gacha history</h1><table><tr><th>Draw</th><th>Pool</th><th>Reward ID</th><th>Tier</th><th>Time (UTC)</th></tr>" + rows + "</table></html>", context.RequestAborted);
                }
                onResponse?.Invoke(context.Request.Method, path, 200); return;
            }
            var value = Response(path, port, gate); context.Response.StatusCode = value == null ? 404 : 200;
            context.Response.ContentType = "application/json";
            // Keep the client's exact PascalCase contracts; JsonOptions web defaults would change them.
            await context.Response.WriteAsync(System.Text.Json.JsonSerializer.Serialize(value ?? new { error = "route unavailable" }), context.RequestAborted);
            onResponse?.Invoke(context.Request.Method, context.Request.Path.Value ?? "", context.Response.StatusCode);
        }); return app;
    }
}
