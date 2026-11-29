using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;
using TimeKeeper.Core;
using TimeKeeper.Platform.Windows;
using TimeKeeper.Service;

var builder = Host.CreateApplicationBuilder(args);

// Mode dev: `TimeKeeper.Service --dev` ou TIMEKEEPER_DEV=1.
// Pipe name et data folder isolés -> n'interfèrent pas avec une install réelle.
var devMode = args.Contains("--dev") || Environment.GetEnvironmentVariable("TIMEKEEPER_DEV") == "1";

string? dataFolderOverride = null;
string? pipeNameOverride = null;
if (devMode)
{
    dataFolderOverride = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "windows-child-friend-dev");
    Directory.CreateDirectory(dataFolderOverride);
    pipeNameOverride = "windows-child-friend-timekeeper-dev";
}

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "windows-child-friend TimeKeeper";
});

var logPath = Path.Combine(
    dataFolderOverride
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                        "windows-child-friend"),
    "logs");
Directory.CreateDirectory(logPath);

builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddFile(Path.Combine(logPath, "service-{Date}.log"));
if (devMode)
{
    builder.Logging.SetMinimumLevel(LogLevel.Debug);
}

builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddSingleton<BudgetCalculator>();
builder.Services.AddSingleton<PolicyEvaluator>();
builder.Services.AddSingleton<RuleEngine>();

builder.Services.AddSingleton(_ => new SqliteStore(dataFolderOverride));
builder.Services.AddSingleton<PinRateLimiter>();
builder.Services.AddSingleton<ActiveSessionsRegistry>();
builder.Services.AddSingleton<ActionQueue>();
builder.Services.AddSingleton<SessionNotifications>();
builder.Services.AddSingleton<HomeworkModeRegistry>();
builder.Services.AddSingleton<ParentSessionManager>();

var userAgentPath = Path.Combine(
    Path.GetDirectoryName(typeof(Program).Assembly.Location) ?? string.Empty,
    "..", "UserAgent.App", "UserAgent.App.exe");
builder.Services.AddSingleton(sp => new Watchdog(
    sp.GetRequiredService<ILogger<Watchdog>>(),
    sp.GetRequiredService<ActiveSessionsRegistry>(),
    sp.GetRequiredService<SqliteStore>(),
    Path.GetFullPath(userAgentPath)));

builder.Services.AddSingleton<IpcDispatcher>();
builder.Services.AddSingleton(sp => new IpcServer(
    sp.GetRequiredService<ILogger<IpcServer>>(),
    sp.GetRequiredService<IpcDispatcher>(),
    pipeNameOverride));
builder.Services.AddHostedService<TimeKeeperWorker>();

var host = builder.Build();

if (devMode)
{
    var logger = host.Services.GetRequiredService<ILogger<Program>>();
    var store = host.Services.GetRequiredService<SqliteStore>();
    logger.LogInformation("DEV MODE: pipe={Pipe} data={Folder} db={Db}",
        pipeNameOverride, dataFolderOverride, store.DbPath);
}

using (var scope = host.Services.CreateScope())
{
    var store = scope.ServiceProvider.GetRequiredService<SqliteStore>();
    store.EnsureSchemaUpToDate();
}

await host.RunAsync();

namespace TimeKeeper.Service
{
    public partial class Program { }
}
