using Microsoft.EntityFrameworkCore;
using MoldChecker;
using Serilog;
using Serilog.Events;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    WebRootPath = Directory.Exists("../dist") ? Path.GetFullPath("../dist") : "wwwroot"
});
var token = Environment.GetEnvironmentVariable("MOLDCHECKER_TOKEN");
var desktop = !string.IsNullOrEmpty(token);
if (desktop) builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 256 * 1024);
builder.Services.AddSerilog(config => config.MinimumLevel.Warning()
    .MinimumLevel.Override("Microsoft.AspNetCore.Hosting.Diagnostics", LogEventLevel.Error)
    .WriteTo.Console(standardErrorFromLevel: LogEventLevel.Warning));
var folder = builder.Configuration["MOLDCHECKER_DATA"] ?? Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoldChecker");
Directory.CreateDirectory(folder);
var sqlite = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "scans.db") };
builder.Services.AddDbContextFactory<Database>(options => options.UseSqlite(sqlite.ToString()));
builder.Services.AddSingleton(new Mode(desktop));
builder.Services.AddSingleton<Storage>();
Raider.Register(builder.Services);
builder.Services.AddSingleton<Scanner>();
builder.Services.AddSingleton<Jobs>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Jobs>());
builder.Services.AddSignalR();

var app = builder.Build();
await using (var db = app.Services.GetRequiredService<IDbContextFactory<Database>>().CreateDbContext())
    await db.Database.EnsureCreatedAsync();

if (!desktop)
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}
app.Use(async (context, next) =>
{
    var request = context.Request;
    if (desktop)
    {
        if (request.Headers.Authorization != $"Bearer {token}")
        {
            context.Response.StatusCode = 401;
            return;
        }
        context.Items["owner"] = "desktop";
    }
    else
    {
        if (request.Headers.Origin.Count > 0 && request.Headers.Origin != $"{request.Scheme}://{request.Host}")
        {
            context.Response.StatusCode = 403;
            return;
        }
        if (!Guid.TryParseExact(request.Cookies["mold"], "N", out var owner))
        {
            owner = Guid.NewGuid();
            context.Response.Cookies.Append("mold", owner.ToString("N"),
                new() { HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = request.IsHttps });
        }
        context.Items["owner"] = owner.ToString("N");
    }
    context.Response.Headers.CacheControl = "no-store";
    await next();
});
static string Owner(HttpContext ctx) => (string)ctx.Items["owner"]!;
app.MapHub<ProgressHub>("/progress");
app.MapGet("/api/status", (HttpContext ctx, Jobs jobs) => Results.Json(new { job = jobs.Status(Owner(ctx)) }));
app.MapPost("/api/scans", (Links links, HttpContext ctx, Jobs jobs) =>
{
    try
    {
        return jobs.Enqueue(Owner(ctx), links) is { } status ? Results.Ok(status) : Results.Conflict();
    }
    catch (FormatException) { return Results.BadRequest(); }
});
app.MapGet("/api/scans/{id:guid}", (Guid id, HttpContext ctx, Jobs jobs) =>
    jobs.Result(Owner(ctx), id) is { } batch ? Results.Ok(batch) : Results.NotFound());
app.MapPost("/api/scans/{id:guid}/stop", (Guid id, bool now, HttpContext ctx, Jobs jobs) =>
    jobs.Stop(Owner(ctx), id, now) is { } status ? Results.Ok(status) : Results.NotFound());

if (desktop)
{
    app.MapGet("/api/library", (Storage storage) => storage.Read());
    app.MapDelete("/api/library/{section}", (string section, string? key, Storage storage) =>
        storage.Delete(section, key));
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        Console.WriteLine("READY " + app.Urls.Single());
        _ = Task.Run(async () =>
        {
            await Console.In.ReadLineAsync();
            app.Lifetime.StopApplication();
        });
    });
}
await app.RunAsync();

public partial class Program;
