using Microsoft.Extensions.Logging;
using ZBack.Core;

var command = args.FirstOrDefault(argument => !argument.StartsWith("--", StringComparison.Ordinal)) ?? "sync";
if (!string.Equals(command, "sync", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("Usage: zback sync [--settings C:\\path\\settings.yml]");
    return 2;
}

var settingsPath = GetOption(args, "--settings") ?? Path.Combine(AppContext.BaseDirectory, "settings.yml");
using var loggerFactory = LoggerFactory.Create(builder => builder.AddSimpleConsole(options =>
{
    options.SingleLine = true;
    options.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
}));

try
{
    var settings = await SettingsLoader.LoadAsync(settingsPath);
    var scanner = new FolderScanner(loggerFactory.CreateLogger<FolderScanner>());
    var engine = new BackupEngine(scanner, loggerFactory.CreateLogger<BackupEngine>());
    var result = await engine.SyncAsync(settings, CancellationToken.None);
    Console.WriteLine($"Completed: {result.RootsProcessed} root(s), {result.UploadedFiles} new version(s), {result.NewlyDeleted} deletion(s), {FormatBytes(result.ActiveBytes)} active.");
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Backup failed: {exception.Message}");
    return 1;
}

static string? GetOption(IReadOnlyList<string> arguments, string name)
{
    var index = Enumerable.Range(0, arguments.Count).FirstOrDefault(index => string.Equals(arguments[index], name, StringComparison.OrdinalIgnoreCase), -1);
    return index >= 0 && index + 1 < arguments.Count ? arguments[index + 1] : null;
}

static string FormatBytes(long bytes)
{
    string[] units = ["B", "KB", "MB", "GB", "TB"];
    var value = (double)bytes;
    var unit = 0;
    while (value >= 1024 && unit < units.Length - 1)
    {
        value /= 1024;
        unit++;
    }

    return $"{value:0.##} {units[unit]}";
}
