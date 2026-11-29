using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;
using TimeKeeper.Core;
using TimeKeeper.Platform.Windows;
using TimeKeeper.Service;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "windows-child-friend TimeKeeper";
});

var logPath = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
    "windows-child-friend", "logs");
Directory.CreateDirectory(logPath);

builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddFile(Path.Combine(logPath, "service-{Date}.log"));

builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddSingleton<BudgetCalculator>();
builder.Services.AddSingleton<PolicyEvaluator>();
builder.Services.AddSingleton<RuleEngine>();

builder.Services.AddSingleton(_ => new SqliteStore());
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
builder.Services.AddSingleton<IpcServer>();
builder.Services.AddHostedService<TimeKeeperWorker>();

var host = builder.Build();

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
