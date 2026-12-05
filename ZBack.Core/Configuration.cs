using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using Azure.Storage.Blobs.Models;

namespace ZBack.Core;

public sealed class BackupSettings
{
    public StorageSettings Storage { get; init; } = new();
    public List<string> GlobalExclude { get; init; } = [];
    public List<SourceSettings> Sources { get; init; } = [];
    public RetentionSettings Retention { get; init; } = new();
    public ScheduleSettings Schedule { get; init; } = new();
    public WebSettings Web { get; init; } = new();
}

public sealed class StorageSettings
{
    public string? ConnectionString { get; init; }
    public string? ConnectionStringEnvironmentVariable { get; init; }
    public string AccessTier { get; init; } = "Cold";
}

public sealed class SourceSettings
{
    public string Path { get; init; } = string.Empty;
    public bool Recursive { get; init; } = true;
    public bool Paused { get; init; }
    public List<string> Exclude { get; init; } = [];
}

public sealed class RetentionSettings
{
    public int DeletedAndPreviousVersionDays { get; init; } = 365;
    public int MassDeletionThresholdPercent { get; init; } = 25;
    public int MassDeletionMinimumFiles { get; init; } = 10;
}

public sealed class ScheduleSettings
{
    public string DailyTimeLocal { get; init; } = "02:00";
    public bool RunOnStartup { get; init; }
    public int RepeatSeconds { get; init; }
}

public sealed class WebSettings
{
    public bool Enabled { get; init; } = true;
    public List<string> Urls { get; init; } = ["http://127.0.0.1:5080"];
}

public static class SettingsLoader
{
    public static async Task<BackupSettings> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Settings file was not found: {path}", path);
        }

        var yaml = await File.ReadAllTextAsync(path, cancellationToken);
        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();
        var settings = deserializer.Deserialize<BackupSettings>(yaml) ?? throw new InvalidOperationException("Settings file is empty.");
        Validate(settings);
        return settings;
    }

    public static string GetConnectionString(StorageSettings storage)
    {
        if (!string.IsNullOrWhiteSpace(storage.ConnectionString))
        {
            return storage.ConnectionString;
        }

        if (!string.IsNullOrWhiteSpace(storage.ConnectionStringEnvironmentVariable))
        {
            var value = Environment.GetEnvironmentVariable(storage.ConnectionStringEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        throw new InvalidOperationException("Set storage.connectionString or storage.connectionStringEnvironmentVariable.");
    }

    public static bool IsBackupConfigured(BackupSettings settings) =>
        settings.Sources.Count > 0 &&
        (!string.IsNullOrWhiteSpace(settings.Storage.ConnectionString) ||
         (!string.IsNullOrWhiteSpace(settings.Storage.ConnectionStringEnvironmentVariable) &&
          !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(settings.Storage.ConnectionStringEnvironmentVariable))));

    public static async Task SaveAsync(string path, BackupSettings settings, CancellationToken cancellationToken = default)
    {
        Validate(settings);
        var serializer = new SerializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
            .Build();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await File.WriteAllTextAsync(path, serializer.Serialize(settings), cancellationToken);
    }

    public static void EnsureBackupConfigured(BackupSettings settings)
    {
        if (!IsBackupConfigured(settings))
        {
            throw new InvalidOperationException("Backup setup is incomplete. Configure a connection string and at least one source folder in the dashboard.");
        }
    }

    public static AccessTier GetAccessTier(StorageSettings storage) => storage.AccessTier.ToLowerInvariant() switch
    {
        "cold" => AccessTier.Cold,
        "hot" => AccessTier.Hot,
        _ => throw new InvalidOperationException("storage.accessTier must be Cold or Hot."),
    };

    public static string GetContainerName(StorageSettings storage) => MachineContainerName.FromMachineName(Environment.MachineName);

    private static void Validate(BackupSettings settings)
    {
        if (!string.Equals(settings.Storage.AccessTier, "Cold", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(settings.Storage.AccessTier, "Hot", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("storage.accessTier must be Cold or Hot.");
        }

        if (settings.Sources.Any(source => string.IsNullOrWhiteSpace(source.Path)))
        {
            throw new InvalidOperationException("Each configured source requires a path.");
        }

        if (settings.Retention.DeletedAndPreviousVersionDays < 1 ||
            settings.Retention.MassDeletionThresholdPercent is < 1 or > 100 ||
            settings.Retention.MassDeletionMinimumFiles < 1 ||
            settings.Schedule.RepeatSeconds < 0)
        {
            throw new InvalidOperationException("Retention values are outside their allowed range.");
        }

        if (settings.Web.Enabled && settings.Web.Urls.Count == 0)
        {
            throw new InvalidOperationException("At least one web URL is required when the dashboard is enabled.");
        }
    }
}

public static class MachineContainerName
{
    public static string FromMachineName(string machineName)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var character in machineName.ToLowerInvariant())
        {
            if (character is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                builder.Append(character);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var normalized = builder.ToString().Trim('-');
        if (normalized.Length < 3)
        {
            normalized = string.IsNullOrEmpty(normalized) ? "zback" : $"zback-{normalized}";
        }

        if (normalized.Length <= 63)
        {
            return normalized;
        }

        var suffix = "-" + Hashing.StableId(machineName)[..8];
        return normalized[..(63 - suffix.Length)].TrimEnd('-') + suffix;
    }
}
