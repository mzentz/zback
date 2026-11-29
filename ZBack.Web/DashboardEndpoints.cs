using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using ZBack.Core;

namespace ZBack.Web;

public static class DashboardEndpoints
{
    public static WebApplication MapZBackDashboard(this WebApplication app, string settingsPath)
    {
        app.MapGet("/", async (BackupInventory inventory, CancellationToken cancellationToken) =>
        {
            var settings = await SettingsLoader.LoadAsync(settingsPath, cancellationToken);
            var snapshot = await inventory.GetSnapshotAsync(settings, cancellationToken);
            var rows = string.Join(Environment.NewLine, snapshot.Catalog.Roots
                .OrderBy(root => root.SourcePath, StringComparer.OrdinalIgnoreCase)
                .Select(root =>
                {
                    snapshot.Statuses.TryGetValue(root.Id, out var status);
                    var missing = status is null ? "Manifest unavailable" : status.SourceRootMissing
                        ? "Source root unavailable"
                        : status.MissingPaths.Count == 0 ? "Available" : $"{status.MissingPaths.Count:N0} missing";
                    return $"<tr><td><a href=\"/roots/{Uri.EscapeDataString(root.Id)}\">{Encode(root.SourcePath)}</a></td><td>{root.ActiveFileCount:N0}</td><td>{FormatBytes(root.ActiveFileBytes)}</td><td>{Encode(missing)}</td><td>{FormatDate(root.UpdatedUtc)}</td></tr>";
                }));
            return Results.Content(Page("Backed-up folders", $"<h1>Backed-up folders</h1><table><thead><tr><th>Folder</th><th>Files</th><th>Size</th><th>Local status</th><th>Last scan</th></tr></thead><tbody>{rows}</tbody></table>"), "text/html");
        });

        app.MapGet("/roots/{rootId}", async (string rootId, string? path, string? message, BackupInventory inventory, CancellationToken cancellationToken) =>
        {
            var settings = await SettingsLoader.LoadAsync(settingsPath, cancellationToken);
            var snapshot = await inventory.GetSnapshotAsync(settings, cancellationToken);
            if (!snapshot.Roots.TryGetValue(rootId, out var manifest))
            {
                return Results.NotFound(Page("Not found", "<h1>Backup folder not found</h1>"));
            }

            var status = snapshot.Statuses.TryGetValue(rootId, out var rootStatus)
                ? rootStatus
                : new RootInventoryStatus(true, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            var normalizedPath = NormalizePath(path);
            var title = string.IsNullOrEmpty(normalizedPath) ? manifest.SourcePath : $"{manifest.SourcePath}/{normalizedPath}";
            var breadcrumbs = Breadcrumbs(rootId, normalizedPath, manifest.SourcePath);
            var notice = string.IsNullOrWhiteSpace(message) ? string.Empty : $"<p class=\"success\">{Encode(message)}</p>";
            var rootWarning = status.SourceRootMissing
                ? "<p class=\"missing\">The configured source root is unavailable. Choose a replacement target before restoring.</p>"
                : status.MissingPaths.Count == 0 ? string.Empty : $"<p class=\"missing\">{status.MissingPaths.Count:N0} local backup item(s) are missing.</p>";
            var containsRetainedDeletions = manifest.Entries.Values.Any(entry => !entry.Active && entry.DeletedUtc is not null);
            var restoreAll = status.SourceRootMissing || status.MissingPaths.Count > 0 || containsRetainedDeletions
                ? RestoreForm(rootId, normalizedPath, manifest.SourcePath, "Restore all missing content below this folder", containsRetainedDeletions)
                : string.Empty;
            var rows = string.Join(Environment.NewLine, GetChildren(manifest, status, normalizedPath).Select(item =>
            {
                var name = Encode(item.Name);
                var itemName = item.IsDirectory
                    ? $"<a href=\"/roots/{Uri.EscapeDataString(rootId)}?path={Uri.EscapeDataString(item.Path)}\">{name}</a>"
                    : name;
                var localStatus = item.Missing ? "<span class=\"missing\">Missing</span>" : "Available";
                var restore = item.Missing ? RestoreForm(rootId, item.Path, manifest.SourcePath, "Restore") : string.Empty;
                return $"<tr><td>{itemName}</td><td>{(item.IsDirectory ? "Folder" : "File")}</td><td>{FormatBytes(item.Size)}</td><td>{FormatDate(item.BackupUtc)}</td><td>{localStatus}</td><td>{restore}</td></tr>";
            }));

            return Results.Content(Page(Encode(title), $"<p class=\"crumbs\">{breadcrumbs}</p><h1>{Encode(title)}</h1>{notice}{rootWarning}{restoreAll}<table><thead><tr><th>Name</th><th>Type</th><th>Size</th><th>Last backed up</th><th>Local status</th><th>Action</th></tr></thead><tbody>{rows}</tbody></table>"), "text/html");
        });

        app.MapPost("/restore", async (HttpRequest request, BackupInventory inventory, BackupRestoreService restorer, CancellationToken cancellationToken) =>
        {
            var form = await request.ReadFormAsync(cancellationToken);
            var rootId = form["rootId"].ToString();
            var path = form["path"].ToString();
            var targetRoot = form["targetRoot"].ToString();
            var includeDeletedEntries = bool.TryParse(form["includeDeletedEntries"], out var includeDeleted) && includeDeleted;
            if (string.IsNullOrWhiteSpace(rootId) || string.IsNullOrWhiteSpace(targetRoot))
            {
                return Results.BadRequest("A backup root and restore target are required.");
            }

            var settings = await SettingsLoader.LoadAsync(settingsPath, cancellationToken);
            var snapshot = await inventory.GetSnapshotAsync(settings, cancellationToken);
            if (!snapshot.Roots.TryGetValue(rootId, out var manifest))
            {
                return Results.NotFound();
            }

            var result = await restorer.RestoreAsync(settings, manifest, path, targetRoot, includeDeletedEntries, cancellationToken);
            await inventory.RefreshAsync(settings, cancellationToken);
            var resultMessage = $"Restored {result.RestoredFiles} file(s); skipped {result.SkippedExistingFiles} existing file(s).";
            var destination = $"/roots/{Uri.EscapeDataString(rootId)}?path={Uri.EscapeDataString(NormalizePath(path))}&message={Uri.EscapeDataString(resultMessage)}";
            return Results.Redirect(destination);
        });

        app.MapGet("/history", async (CancellationToken cancellationToken) =>
        {
            var settings = await SettingsLoader.LoadAsync(settingsPath, cancellationToken);
            var history = await new BackupManifestReader().GetHistoryAsync(settings, cancellationToken);
            var rows = string.Join(Environment.NewLine, history.Runs
                .OrderByDescending(run => run.CompletedUtc)
                .Select(run => $"<tr><td>{FormatDate(run.CompletedUtc)}</td><td>{FormatDate(run.StartedUtc)}</td><td>{run.RootsProcessed}</td><td>{run.UploadedFiles}</td><td>{run.NewlyDeleted}</td><td>{FormatBytes(run.ActiveBytes)}</td></tr>"));
            return Results.Content(Page("Backup history", "<h1>Backup history</h1><table><thead><tr><th>Completed</th><th>Started</th><th>Roots</th><th>New versions</th><th>Deletions</th><th>Active size</th></tr></thead><tbody>" + rows + "</tbody></table>"), "text/html");
        });

        return app;
    }

    private static IEnumerable<BrowserItem> GetChildren(RootManifest manifest, RootInventoryStatus status, string parentPath)
    {
        var prefix = string.IsNullOrEmpty(parentPath) ? string.Empty : parentPath + "/";
        return manifest.Entries
            .Where(pair => (pair.Value.Active || pair.Value.DeletedUtc is not null) && pair.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(pair => new { OriginalPath = pair.Key, RelativePath = pair.Key[prefix.Length..], pair.Value })
            .Where(item => !string.IsNullOrEmpty(item.RelativePath))
            .GroupBy(item => item.RelativePath.Split('/')[0], StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var name = group.Key;
                var path = string.IsNullOrEmpty(parentPath) ? name : $"{parentPath}/{name}";
                var direct = group.FirstOrDefault(item => string.Equals(item.RelativePath, name, StringComparison.OrdinalIgnoreCase));
                var isDirectory = direct?.Value.Kind == "directory" || group.Any(item => item.RelativePath.Contains('/'));
                var files = group.Where(item => item.Value.Kind == "file").Select(item => item.Value).ToList();
                var backupUtc = files.Select(file => file.Versions.LastOrDefault()?.RecordedUtc ?? file.LastWriteUtc)
                    .Concat(group.Where(item => item.Value.Kind == "directory").Select(item => item.Value.LastWriteUtc))
                    .DefaultIfEmpty(DateTimeOffset.MinValue)
                    .Max();
                return new BrowserItem(
                    name,
                    path,
                    isDirectory,
                    files.Sum(file => file.Size),
                    backupUtc,
                    group.Any(item => !item.Value.Active || status.IsMissing(item.OriginalPath)));
            })
            .OrderByDescending(item => item.IsDirectory)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase);
    }

    private static string RestoreForm(string rootId, string path, string sourcePath, string label, bool includeDeletedEntries = false) =>
        $"<form class=\"restore\" method=\"post\" action=\"/restore\"><input type=\"hidden\" name=\"rootId\" value=\"{Encode(rootId)}\"><input type=\"hidden\" name=\"path\" value=\"{Encode(path)}\"><input type=\"hidden\" name=\"includeDeletedEntries\" value=\"{includeDeletedEntries.ToString().ToLowerInvariant()}\"><input name=\"targetRoot\" value=\"{Encode(sourcePath)}\" aria-label=\"Restore target folder\"><button type=\"submit\">{Encode(label)}</button></form>";

    private static string Breadcrumbs(string rootId, string path, string rootPath)
    {
        var parts = new List<string> { $"<a href=\"/roots/{Uri.EscapeDataString(rootId)}\">{Encode(rootPath)}</a>" };
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < segments.Length; index++)
        {
            var current = string.Join('/', segments.Take(index + 1));
            parts.Add($"<a href=\"/roots/{Uri.EscapeDataString(rootId)}?path={Uri.EscapeDataString(current)}\">{Encode(segments[index])}</a>");
        }

        return string.Join(" / ", parts);
    }

    private static string NormalizePath(string? path) => string.Join('/', (path ?? string.Empty)
        .Replace('\\', '/')
        .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(segment => segment != "." && segment != ".."));

    private static string Page(string title, string body) => $"<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>{title} | ZBack</title><style>body{{font-family:system-ui,sans-serif;margin:2rem;color:#1f2937}}nav{{margin-bottom:2rem}}nav a{{margin-right:1rem}}table{{border-collapse:collapse;width:100%;max-width:1100px}}th,td{{padding:.65rem;text-align:left;border-bottom:1px solid #d1d5db;vertical-align:top}}th{{background:#f3f4f6}}.crumbs{{font-size:.9rem}}.missing{{color:#b91c1c;font-weight:650}}.success{{color:#166534;font-weight:650}}.restore{{display:flex;gap:.4rem;align-items:center}}.restore input{{min-width:12rem}}</style></head><body><nav><a href=\"/\">Folders</a><a href=\"/history\">Backup log</a></nav>{body}</body></html>";
    private static string Encode(string value) => WebUtility.HtmlEncode(value);
    private static string FormatDate(DateTimeOffset value) => value == DateTimeOffset.MinValue ? "-" : WebUtility.HtmlEncode(value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz"));
    private static string FormatBytes(long bytes)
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

    private sealed record BrowserItem(string Name, string Path, bool IsDirectory, long Size, DateTimeOffset BackupUtc, bool Missing);
}
