using ZBack.WindowsService;
using ZBack.Core;
using ZBack.Web;

var settingsPath = ZBackPaths.GetSettingsPath();
var startupSettings = await SettingsLoader.LoadAsync(settingsPath);
var builder = WebApplication.CreateBuilder(args);
if (startupSettings.Web.Enabled)
{
    builder.WebHost.UseUrls(startupSettings.Web.Urls.ToArray());
}

if (OperatingSystem.IsWindows())
{
    builder.Services.AddWindowsService(options => options.ServiceName = "ZBack");
    builder.Logging.AddEventLog();
}
builder.Logging.AddSimpleConsole(options =>
{
    options.SingleLine = true;
    options.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
});
builder.Services.AddSingleton<BackupInventory>();
builder.Services.AddSingleton<BackupRestoreService>();
builder.Services.AddSingleton<BackupRunCoordinator>();
builder.Services.AddSingleton<IBackupRunCoordinator>(services => services.GetRequiredService<BackupRunCoordinator>());
builder.Services.AddHostedService<ManifestStartupLoader>();
builder.Services.AddHostedService<DailyBackupWorker>();

var app = builder.Build();
if (startupSettings.Web.Enabled)
{
    app.MapZBackDashboard(settingsPath);
}

await app.RunAsync();
