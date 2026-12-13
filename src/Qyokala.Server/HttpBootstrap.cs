using System.Net;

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
    public static WebApplication Create(int port, int gate, Action<string, string, int>? onResponse = null)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] }); builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => { k.Listen(IPAddress.Loopback, port); k.Limits.MaxRequestBodySize = 16384; k.Limits.MaxRequestHeadersTotalSize = 16384; k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10); });
        var app = builder.Build();
        app.Run(async context =>
        {
            if (context.Request.Method is not ("GET" or "POST") || context.Request.Headers.ContainsKey("Transfer-Encoding")) { context.Response.StatusCode = 400; return; }
            var value = Response(context.Request.Path.Value ?? "", port, gate); context.Response.StatusCode = value == null ? 404 : 200;
            context.Response.ContentType = "application/json";
            // Keep the client's exact PascalCase contracts; JsonOptions web defaults would change them.
            await context.Response.WriteAsync(System.Text.Json.JsonSerializer.Serialize(value ?? new { error = "route unavailable" }), context.RequestAborted);
            onResponse?.Invoke(context.Request.Method, context.Request.Path.Value ?? "", context.Response.StatusCode);
        }); return app;
    }
}
