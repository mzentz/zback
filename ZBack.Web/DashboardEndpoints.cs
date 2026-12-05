using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using ZBack.Core;

namespace ZBack.Web;

public static class DashboardEndpoints
{
    public static WebApplication MapZBackDashboard(this WebApplication app, string settingsPath)
    {
        app.MapGet("/health", async (CancellationToken cancellationToken) =>
        {
            var settings = await SettingsLoader.LoadAsync(settingsPath, cancellationToken);
            return Results.Ok(new { configured = SettingsLoader.IsBackupConfigured(settings) });
        });

        app.MapGet("/api/backup-status", (IBackupRunCoordinator backupRuns) => Results.Ok(backupRuns.GetStatus()));

        app.MapPost("/api/backup-now", (IBackupRunCoordinator backupRuns) =>
        {
            if (!backupRuns.TryStartNow())
            {
                return Results.Conflict(new { started = false, status = backupRuns.GetStatus() });
            }

            return Results.Accepted("/api/backup-status", new { started = true, status = backupRuns.GetStatus() });
        });

        app.MapGet("/", async (BackupInventory inventory, CancellationToken cancellationToken) =>
        {
            var settings = await SettingsLoader.LoadAsync(settingsPath, cancellationToken);
            if (!SettingsLoader.IsBackupConfigured(settings))
            {
                return Results.Content(Page("Setup required", "<h1>Backup setup required</h1><p>Configure an Azure Storage connection and at least one source folder before backups can run.</p><p><a href=\"/settings\">Open setup</a></p>"), "text/html");
            }

            var snapshot = await inventory.GetSnapshotAsync(settings, cancellationToken);
            var rows = string.Join(Environment.NewLine, snapshot.Catalog.Roots
                .OrderBy(root => root.SourcePath, StringComparer.OrdinalIgnoreCase)
                .Select(root =>
                {
                    snapshot.Statuses.TryGetValue(root.Id, out var status);
                    snapshot.Roots.TryGetValue(root.Id, out var manifest);
                    var deletedFiles = manifest?.Entries.Values.Count(entry => !entry.Active && entry.Kind == "file" && entry.DeletedUtc is not null) ?? 0;
                    var missing = status is null ? "Manifest unavailable" : status.SourceRootMissing
                        ? "Source root unavailable"
                        : DescribeRootState(status.MissingPaths.Count, deletedFiles);
                    var state = status?.Paused == true ? "Paused" : "Active";
                    var action = status?.Paused == true
                        ? RootActionForm(root.Id, "resume", "Resume backups")
                        : RootActionForm(root.Id, "pause", "Pause backups");
                    return $"<tr><td><a href=\"/roots/{Uri.EscapeDataString(root.Id)}\">{Encode(root.SourcePath)}</a></td><td>{state}</td><td>{root.ActiveFileCount:N0}</td><td>{FormatBytes(root.ActiveFileBytes)}</td><td>{Encode(missing)}</td><td>{FormatDate(root.UpdatedUtc)}</td><td>{action}{RootActionForm(root.Id, "remove", "Remove")}</td></tr>";
                }));
            return Results.Content(Page("Backed-up folders", $"<h1>Backed-up folders</h1>{BackupNowControls()}<p><a class=\"button\" href=\"/folders/add\">Add Backup Folder</a> <a class=\"button\" href=\"/folders/restore\">Restore Folder</a></p><table><thead><tr><th>Folder</th><th>Status</th><th>Files</th><th>Size</th><th>Cloud / local state</th><th>Last scan</th><th>Actions</th></tr></thead><tbody>{rows}</tbody></table>"), "text/html");
        });

        app.MapGet("/settings", async (string? message, CancellationToken cancellationToken) =>
        {
            var settings = await SettingsLoader.LoadAsync(settingsPath, cancellationToken);
            var sourcePaths = string.Join(Environment.NewLine, settings.Sources.Select(source => source.Path));
            var notice = string.IsNullOrWhiteSpace(message) ? string.Empty : $"<p class=\"success\">{Encode(message)}</p>";
            var configured = SettingsLoader.IsBackupConfigured(settings) ? "Configured" : "Setup required";
            var connectionHint = string.IsNullOrWhiteSpace(settings.Storage.ConnectionString)
                ? "No connection string is stored in this file."
                : "A connection string is already stored. Leave the field blank to keep it.";
            var body = $"<h1>Backup settings</h1>{notice}<p><strong>Status:</strong> {configured}</p><form class=\"settings\" method=\"post\" action=\"/settings\"><label>Azure Storage connection string<input type=\"password\" name=\"connectionString\" autocomplete=\"off\" placeholder=\"{Encode(connectionHint)}\"></label><label>Source folders (one per line)<textarea name=\"sourcePaths\" rows=\"8\">{Encode(sourcePaths)}</textarea></label><label>Daily backup time<input name=\"dailyTimeLocal\" value=\"{Encode(settings.Schedule.DailyTimeLocal)}\"></label><button type=\"submit\">Save settings</button></form><p class=\"hint\">The service checks this file again automatically. Sources default to recursive scanning.</p>";
            return Results.Content(Page("Settings", body), "text/html");
        });

        app.MapPost("/settings", async (HttpRequest request, BackupInventory inventory, CancellationToken cancellationToken) =>
        {
            var existing = await SettingsLoader.LoadAsync(settingsPath, cancellationToken);
            var form = await request.ReadFormAsync(cancellationToken);
            var connectionString = form["connectionString"].ToString();
            var sourcePaths = form["sourcePaths"].ToString()
                .Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(path =>
                {
                    var prior = existing.Sources.FirstOrDefault(source => string.Equals(source.Path, path, StringComparison.OrdinalIgnoreCase));
                    return new SourceSettings { Path = path, Recursive = prior?.Recursive ?? true, Paused = prior?.Paused ?? false, Exclude = prior?.Exclude ?? [] };
                })
                .ToList();
            var dailyTime = form["dailyTimeLocal"].ToString();
            var updated = new BackupSettings
            {
                Storage = new StorageSettings
                {
                    ConnectionString = string.IsNullOrWhiteSpace(connectionString) ? existing.Storage.ConnectionString : connectionString,
                    ConnectionStringEnvironmentVariable = string.IsNullOrWhiteSpace(connectionString) ? existing.Storage.ConnectionStringEnvironmentVariable : null,
                    AccessTier = existing.Storage.AccessTier,
                },
                GlobalExclude = existing.GlobalExclude,
                Sources = sourcePaths,
                Retention = existing.Retention,
                Schedule = new ScheduleSettings
                {
                    DailyTimeLocal = string.IsNullOrWhiteSpace(dailyTime) ? existing.Schedule.DailyTimeLocal : dailyTime,
                    RunOnStartup = existing.Schedule.RunOnStartup,
                    RepeatSeconds = existing.Schedule.RepeatSeconds,
                },
                Web = existing.Web,
            };
            await SettingsLoader.SaveAsync(settingsPath, updated, cancellationToken);
            if (SettingsLoader.IsBackupConfigured(updated))
            {
                try
                {
                    await inventory.RefreshAsync(updated, cancellationToken);
                }
                catch
                {
                    // The worker will log connection failures and retry after settings are corrected.
                }
            }

            return Results.Redirect("/settings?message=Settings%20saved.");
        });

        app.MapGet("/folders/add", (string? path) => Results.Content(Page("Add Backup Folder", FolderBrowser("add", path, null)), "text/html"));

        app.MapPost("/folders/add", async (HttpRequest request, CancellationToken cancellationToken) =>
        {
            var form = await request.ReadFormAsync(cancellationToken);
            var folderPath = form["folderPath"].ToString();
            if (!Directory.Exists(folderPath))
            {
                return Results.BadRequest("Select an existing folder.");
            }

            var settings = await SettingsLoader.LoadAsync(settingsPath, cancellationToken);
            var fullPath = Path.GetFullPath(folderPath);
            if (settings.Sources.Any(source => string.Equals(Path.GetFullPath(source.Path), fullPath, PathComparison)))
            {
                return Results.BadRequest("This folder is already configured for backup.");
            }

            settings.Sources.Add(new SourceSettings { Path = fullPath, Recursive = true });
            await SettingsLoader.SaveAsync(settingsPath, settings, cancellationToken);
            return Results.Redirect("/?message=Backup%20folder%20added.");
        });

        app.MapPost("/roots/{rootId}/{action}", async (string rootId, string action, BackupInventory inventory, CancellationToken cancellationToken) =>
        {
            if (action is not ("pause" or "resume" or "remove"))
            {
                return Results.BadRequest("Unknown root action.");
            }

            var settings = await SettingsLoader.LoadAsync(settingsPath, cancellationToken);
            var source = settings.Sources.FirstOrDefault(item => string.Equals(Hashing.StableId(Path.GetFullPath(item.Path)), rootId, StringComparison.OrdinalIgnoreCase));
            if (source is null)
            {
                return Results.NotFound();
            }

            if (action == "remove")
            {
                settings.Sources.Remove(source);
            }
            else
            {
                var updated = new SourceSettings { Path = source.Path, Recursive = source.Recursive, Exclude = source.Exclude, Paused = action == "pause" };
                settings.Sources[settings.Sources.IndexOf(source)] = updated;
            }

            await SettingsLoader.SaveAsync(settingsPath, settings, cancellationToken);
            if (SettingsLoader.IsBackupConfigured(settings))
            {
                try { await inventory.RefreshAsync(settings, cancellationToken); } catch { }
            }

            return Results.Redirect("/");
        });

        app.MapGet("/folders/restore", async (string? ids, string? targetRoot, string? message, CancellationToken cancellationToken) =>
        {
            var settings = await SettingsLoader.LoadAsync(settingsPath, cancellationToken);
            if (!SettingsLoader.IsBackupConfigured(settings))
            {
                return Results.Content(Page("Restore Folder", "<h1>Restore Folder</h1><p>Configure Azure Storage before restoring.</p>"), "text/html");
            }

            var configuredIds = settings.Sources.Select(source => Hashing.StableId(Path.GetFullPath(source.Path))).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var allRoots = await new BackupManifestReader().GetAllRootsAsync(settings, cancellationToken);
            var selectedIds = ParseIds(ids);
            var notice = string.IsNullOrWhiteSpace(message) ? string.Empty : $"<p class=\"success\">{Encode(message)}</p>";
            if (selectedIds.Count == 0)
            {
                var options = string.Join(Environment.NewLine, allRoots.Where(root => !configuredIds.Contains(root.RootId)).Select(root =>
                    $"<label><input type=\"checkbox\" name=\"rootIds\" value=\"{Encode(root.RootId)}\"> {Encode(root.SourcePath)} <span class=\"hint\">({Encode(root.MachineName)})</span></label>"));
                var body = $"<h1>Restore Folder</h1>{notice}<p>Select one or more stored roots that are not currently configured for backup on this computer.</p><form class=\"settings\" method=\"post\" action=\"/folders/choose-restore-target\">{options}<button type=\"submit\">Choose restore target</button></form>";
                return Results.Content(Page("Restore Folder", body), "text/html");
            }

            var selectedRoots = allRoots.Where(root => selectedIds.Contains(root.RootId)).ToList();
            if (string.IsNullOrWhiteSpace(targetRoot))
            {
                var idsValue = Uri.EscapeDataString(string.Join(",", selectedIds));
                return Results.Content(Page("Choose restore target", $"<h1>Choose restore target</h1><p>{selectedRoots.Count} root(s) selected. Choose a new local folder. Each selected root will be restored into its own subfolder.</p><p><a class=\"button\" href=\"/folders/browse?purpose=restore&ids={idsValue}\">Browse folders</a></p>"), "text/html");
            }

            var list = string.Join("", selectedRoots.Select(root => $"<li>{Encode(root.SourcePath)}</li>"));
            var confirmationBody = $"<h1>Confirm restore</h1><p>Selected roots will restore beneath <strong>{Encode(targetRoot)}</strong>.</p><ul>{list}</ul><form method=\"post\" action=\"/folders/restore-selected\"><input type=\"hidden\" name=\"ids\" value=\"{Encode(string.Join(",", selectedIds))}\"><input type=\"hidden\" name=\"targetRoot\" value=\"{Encode(targetRoot)}\"><button type=\"submit\">Restore selected folders</button></form>";
            return Results.Content(Page("Confirm restore", confirmationBody), "text/html");
        });

        app.MapPost("/folders/choose-restore-target", async (HttpRequest request, CancellationToken cancellationToken) =>
        {
            var form = await request.ReadFormAsync(cancellationToken);
            var ids = string.Join(",", form["rootIds"].ToArray());
            if (string.IsNullOrWhiteSpace(ids))
            {
                return Results.BadRequest("Select at least one stored root.");
            }

            return Results.Redirect($"/folders/browse?purpose=restore&ids={Uri.EscapeDataString(ids)}");
        });

        app.MapGet("/folders/browse", (string? purpose, string? ids, string? path) =>
        {
            if (purpose == "restore" && !string.IsNullOrWhiteSpace(ids))
            {
                return Results.Content(Page("Choose restore target", FolderBrowser("restore", path, ids)), "text/html");
            }

            return Results.NotFound();
        });

        app.MapPost("/folders/restore-selected", async (HttpRequest request, BackupRestoreService restorer, CancellationToken cancellationToken) =>
        {
            var form = await request.ReadFormAsync(cancellationToken);
            var targetRoot = form["targetRoot"].ToString();
            var selectedIds = ParseIds(form["ids"].ToString());
            if (!Directory.Exists(targetRoot) || selectedIds.Count == 0)
            {
                return Results.BadRequest("Select stored roots and an existing restore target.");
            }

            var settings = await SettingsLoader.LoadAsync(settingsPath, cancellationToken);
            var fullTarget = Path.GetFullPath(targetRoot);
            if (settings.Sources.Any(source => string.Equals(Path.GetFullPath(source.Path), fullTarget, PathComparison)))
            {
                return Results.BadRequest("The restore target cannot be an existing backup root.");
            }

            var manifests = await new BackupManifestReader().GetAllRootsAsync(settings, cancellationToken);
            var selectedRoots = manifests.Where(root => selectedIds.Contains(root.RootId)).ToList();
            var restored = 0;
            var skipped = 0;
            foreach (var manifest in selectedRoots)
            {
                var folderName = RestoreFolderName(manifest);
                var result = await restorer.RestoreAsync(settings, manifest, null, Path.Combine(fullTarget, folderName), false, false, cancellationToken);
                restored += result.RestoredFiles;
                skipped += result.SkippedExistingFiles;
            }

            return Results.Redirect($"/folders/restore?message={Uri.EscapeDataString($"Restored {restored} file(s); skipped {skipped} existing file(s).")}");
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
                : new RootInventoryStatus(true, new HashSet<string>(StringComparer.OrdinalIgnoreCase), false);
            var normalizedPath = NormalizePath(path);
            var title = string.IsNullOrEmpty(normalizedPath) ? manifest.SourcePath : $"{manifest.SourcePath}/{normalizedPath}";
            var breadcrumbs = Breadcrumbs(rootId, normalizedPath, manifest.SourcePath);
            var notice = string.IsNullOrWhiteSpace(message) ? string.Empty : $"<p class=\"success\">{Encode(message)}</p>";
            var rootWarning = status.SourceRootMissing
                ? "<p class=\"missing\">The configured source root is unavailable. Choose a replacement target before restoring.</p>"
                : status.MissingPaths.Count == 0 ? string.Empty : $"<p class=\"pending\">{status.MissingPaths.Count:N0} local backup item(s) are absent. They will be marked deleted only after a successful complete backup scan.</p>";
            var containsRetainedDeletions = manifest.Entries.Values.Any(entry => !entry.Active && entry.DeletedUtc is not null);
            var retainedDeletionCount = manifest.Entries.Values.Count(entry => !entry.Active && entry.Kind == "file" && entry.DeletedUtc is not null);
            var retainedDeletionNotice = retainedDeletionCount == 0
                ? string.Empty
                : $"<p class=\"deleted\">{retainedDeletionCount:N0} file(s) were deleted from the source and are retained for restoration.</p>";
            var restoreAll = status.SourceRootMissing || status.MissingPaths.Count > 0 || containsRetainedDeletions
                ? RestoreForm(rootId, normalizedPath, manifest.SourcePath, RestoreAllLabel(status, containsRetainedDeletions), containsRetainedDeletions)
                : string.Empty;
            var rows = string.Join(Environment.NewLine, GetChildren(manifest, status, normalizedPath).Select(item =>
            {
                var name = Encode(item.Name);
                var itemName = item.IsDirectory
                    ? $"<a href=\"/roots/{Uri.EscapeDataString(rootId)}?path={Uri.EscapeDataString(item.Path)}\">{name}</a>"
                    : name;
                var restore = item.CanRestore
                    ? RestoreForm(rootId, item.Path, manifest.SourcePath, item.State is BrowserItemState.Deleted or BrowserItemState.ContainsDeletedContent ? "Restore deleted content" : "Restore", item.State is BrowserItemState.Deleted or BrowserItemState.ContainsDeletedContent)
                    : string.Empty;
                return $"<tr><td>{itemName}</td><td>{(item.IsDirectory ? "Folder" : "File")}</td><td>{FormatBytes(item.Size)}</td><td>{FormatDate(item.BackupUtc)}</td><td>{ItemStateMarkup(item)}</td><td>{restore}</td></tr>";
            }));

            return Results.Content(Page(Encode(title), $"<p class=\"crumbs\">{breadcrumbs}</p><h1>{Encode(title)}</h1>{notice}{rootWarning}{retainedDeletionNotice}{restoreAll}<table><thead><tr><th>Name</th><th>Type</th><th>Size</th><th>Last backed up</th><th>State</th><th>Action</th></tr></thead><tbody>{rows}</tbody></table>"), "text/html");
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

            var restoringToOriginalSource = PathsEqual(targetRoot, manifest.SourcePath);
            var result = await restorer.RestoreAsync(settings, manifest, path, targetRoot, includeDeletedEntries, restoringToOriginalSource, cancellationToken);
            await inventory.RefreshAsync(settings, cancellationToken);
            var resultMessage = restoringToOriginalSource
                ? $"Restored {result.RestoredFiles} file(s); skipped {result.SkippedExistingFiles} existing file(s); reactivated {result.ReactivatedEntries} backup item(s)."
                : $"Restored {result.RestoredFiles} file(s); skipped {result.SkippedExistingFiles} existing file(s). The original backup remains marked deleted because this was restored to a different folder.";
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
                var activeEntries = group.Where(item => item.Value.Active).ToList();
                var deletedEntries = group.Where(item => !item.Value.Active && item.Value.DeletedUtc is not null).ToList();
                var itemState = activeEntries.Count == 0 && deletedEntries.Count > 0
                    ? BrowserItemState.Deleted
                    : status.SourceRootMissing
                        ? BrowserItemState.SourceUnavailable
                        : activeEntries.Any(item => status.IsMissing(item.OriginalPath))
                            ? BrowserItemState.PendingDeletion
                            : deletedEntries.Count > 0
                                ? BrowserItemState.ContainsDeletedContent
                                : BrowserItemState.Available;
                return new BrowserItem(
                    name,
                    path,
                    isDirectory,
                    files.Sum(file => file.Size),
                    backupUtc,
                    itemState,
                    deletedEntries.Select(item => item.Value.DeletedUtc).Max());
            })
            .OrderByDescending(item => item.IsDirectory)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase);
    }

    private static string DescribeRootState(int pendingDeletionCount, int retainedDeletionCount)
    {
        var states = new List<string>();
        if (pendingDeletionCount > 0)
        {
            states.Add($"{pendingDeletionCount:N0} pending deletion");
        }

        if (retainedDeletionCount > 0)
        {
            states.Add($"{retainedDeletionCount:N0} deleted (retained)");
        }

        return states.Count == 0 ? "Available" : string.Join("; ", states);
    }

    private static string RestoreAllLabel(RootInventoryStatus status, bool containsRetainedDeletions) => status.SourceRootMissing
        ? "Restore all content below this folder"
        : status.MissingPaths.Count > 0
            ? "Restore absent content below this folder"
            : containsRetainedDeletions
                ? "Restore deleted content below this folder"
                : "Restore";

    private static string ItemStateMarkup(BrowserItem item) => item.State switch
    {
        BrowserItemState.PendingDeletion => "<span class=\"pending\">Pending deletion confirmation</span>",
        BrowserItemState.Deleted => $"<span class=\"deleted\">Deleted from source {FormatDate(item.DeletedUtc ?? DateTimeOffset.MinValue)}</span>",
        BrowserItemState.ContainsDeletedContent => "<span class=\"deleted\">Contains retained deleted content</span>",
        BrowserItemState.SourceUnavailable => "<span class=\"missing\">Source unavailable</span>",
        _ => "Available",
    };

    private static string RestoreForm(string rootId, string path, string sourcePath, string label, bool includeDeletedEntries = false) =>
        $"<form class=\"restore\" method=\"post\" action=\"/restore\"><input type=\"hidden\" name=\"rootId\" value=\"{Encode(rootId)}\"><input type=\"hidden\" name=\"path\" value=\"{Encode(path)}\"><input type=\"hidden\" name=\"includeDeletedEntries\" value=\"{includeDeletedEntries.ToString().ToLowerInvariant()}\"><input name=\"targetRoot\" value=\"{Encode(sourcePath)}\" aria-label=\"Restore target folder\"><button type=\"submit\">{Encode(label)}</button></form>";

    private static string RootActionForm(string rootId, string action, string label)
    {
        var confirmation = action == "remove"
            ? " onclick=\"return confirm('Remove this folder from backup? Its retained cloud data will remain available for restoration.');\""
            : string.Empty;
        return $"<form class=\"inline\" method=\"post\" action=\"/roots/{Uri.EscapeDataString(rootId)}/{action}\"><button type=\"submit\"{confirmation}>{Encode(label)}</button></form>";
    }

    private static string BackupNowControls() => """
        <section class="backup-now">
          <button id="backup-now" type="button">Backup now</button>
          <span id="backup-now-status" role="status">Checking backup status…</span>
          <progress id="backup-now-progress" max="100" value="0" hidden></progress>
        </section>
        <script>
        (() => {
          const button = document.getElementById('backup-now');
          const statusText = document.getElementById('backup-now-status');
          const progress = document.getElementById('backup-now-progress');
          let timer;
          const showStatus = status => {
            const running = status.isRunning === true;
            const percent = Math.max(0, Math.min(100, status.percentComplete || 0));
            button.disabled = running;
            progress.hidden = !running;
            progress.value = percent;
            const source = status.currentSource ? ` — ${status.currentSource}` : '';
            const detail = status.error || status.message || status.state || 'Idle';
            statusText.textContent = running ? `${percent}%: ${detail}${source}` : detail;
            window.clearTimeout(timer);
            if (running) timer = window.setTimeout(refresh, 1000);
          };
          const refresh = async () => {
            try {
              const response = await fetch('/api/backup-status', { cache: 'no-store' });
              showStatus(await response.json());
            } catch {
              statusText.textContent = 'Backup status is unavailable.';
            }
          };
          button.addEventListener('click', async () => {
            button.disabled = true;
            statusText.textContent = 'Starting backup…';
            try {
              const response = await fetch('/api/backup-now', { method: 'POST' });
              const payload = await response.json();
              showStatus(payload.status);
            } catch {
              button.disabled = false;
              statusText.textContent = 'Could not start the backup.';
            }
          });
          refresh();
        })();
        </script>
        """;

    private static string FolderBrowser(string purpose, string? path, string? ids)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            var drives = OperatingSystem.IsWindows()
                ? DriveInfo.GetDrives().Where(drive => drive.IsReady).Select(drive => drive.RootDirectory.FullName)
                : [Path.GetPathRoot(Environment.CurrentDirectory) ?? "/"];
            var links = string.Join("", drives.Select(drive => $"<li><a href=\"/folders/browse?purpose={purpose}&ids={Uri.EscapeDataString(ids ?? string.Empty)}&path={Uri.EscapeDataString(drive)}\">{Encode(drive)}</a></li>"));
            if (purpose == "add")
            {
                links = string.Join("", drives.Select(drive => $"<li><a href=\"/folders/add?path={Uri.EscapeDataString(drive)}\">{Encode(drive)}</a></li>"));
            }

            return $"<h1>{(purpose == "add" ? "Add Backup Folder" : "Choose restore target")}</h1><p>Select a drive to browse.</p><ul>{links}</ul>";
        }

        if (!Directory.Exists(path))
        {
            return "<h1>Folder unavailable</h1><p>The selected folder is unavailable to the service account.</p>";
        }

        var fullPath = Path.GetFullPath(path);
        var parent = Directory.GetParent(fullPath)?.FullName;
        var parentLink = string.IsNullOrWhiteSpace(parent) ? string.Empty : purpose == "add"
            ? $"<a href=\"/folders/add?path={Uri.EscapeDataString(parent)}\">Up one folder</a>"
            : $"<a href=\"/folders/browse?purpose=restore&ids={Uri.EscapeDataString(ids ?? string.Empty)}&path={Uri.EscapeDataString(parent)}\">Up one folder</a>";
        string directories;
        try
        {
            directories = string.Join("", Directory.EnumerateDirectories(fullPath)
                .OrderBy(directory => directory, PathComparer)
                .Select(directory => purpose == "add"
                    ? $"<li><a href=\"/folders/add?path={Uri.EscapeDataString(directory)}\">{Encode(Path.GetFileName(directory))}</a></li>"
                    : $"<li><a href=\"/folders/browse?purpose=restore&ids={Uri.EscapeDataString(ids ?? string.Empty)}&path={Uri.EscapeDataString(directory)}\">{Encode(Path.GetFileName(directory))}</a></li>"));
        }
        catch (UnauthorizedAccessException)
        {
            directories = "<li>Access denied.</li>";
        }
        catch (IOException)
        {
            directories = "<li>Folder could not be read.</li>";
        }

        var select = purpose == "add"
            ? $"<form method=\"post\" action=\"/folders/add\"><input type=\"hidden\" name=\"folderPath\" value=\"{Encode(fullPath)}\"><button type=\"submit\">Use this folder for backup</button></form>"
            : $"<p><a class=\"button\" href=\"/folders/restore?ids={Uri.EscapeDataString(ids ?? string.Empty)}&targetRoot={Uri.EscapeDataString(fullPath)}\">Use this as restore target</a></p>";
        return $"<h1>{(purpose == "add" ? "Add Backup Folder" : "Choose restore target")}</h1><p><strong>{Encode(fullPath)}</strong></p><p>{parentLink}</p>{select}<h2>Subfolders</h2><ul>{directories}</ul>";
    }

    private static HashSet<string> ParseIds(string? value) => (value ?? string.Empty)
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string RestoreFolderName(RootManifest manifest)
    {
        var name = manifest.SourcePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, '\\', '/')
            .Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault();
        return string.IsNullOrWhiteSpace(name) ? manifest.RootId : $"{name}-{manifest.RootId[..8]}";
    }

    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly IComparer<string> PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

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

    private static bool PathsEqual(string first, string second) =>
        string.Equals(Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), PathComparison);

    private static string Page(string title, string body) => $"<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>{title} | ZBack</title><style>body{{font-family:system-ui,sans-serif;margin:2rem;color:#1f2937}}nav{{margin-bottom:2rem}}nav a{{margin-right:1rem}}table{{border-collapse:collapse;width:100%;max-width:1100px}}th,td{{padding:.65rem;text-align:left;border-bottom:1px solid #d1d5db;vertical-align:top}}th{{background:#f3f4f6}}.crumbs{{font-size:.9rem}}.missing{{color:#b91c1c;font-weight:650}}.pending{{color:#a16207;font-weight:650}}.deleted{{color:#6d28d9;font-weight:650}}.success{{color:#166534;font-weight:650}}.restore{{display:flex;gap:.4rem;align-items:center}}.restore input{{min-width:12rem}}.inline{{display:inline-block;margin-right:.35rem}}.settings{{display:grid;gap:1rem;max-width:700px}}.settings label{{display:grid;gap:.35rem;font-weight:600}}.settings input,.settings textarea{{font:inherit;padding:.5rem}}.button,button{{display:inline-block;padding:.45rem .7rem}}.hint{{color:#4b5563}}.backup-now{{display:flex;align-items:center;gap:.6rem;margin:.8rem 0 1.2rem}}.backup-now progress{{width:12rem}}</style></head><body><nav><a href=\"/\">Folders</a><a href=\"/folders/add\">Add Backup Folder</a><a href=\"/folders/restore\">Restore Folder</a><a href=\"/history\">Backup log</a><a href=\"/settings\">Settings</a></nav>{body}</body></html>";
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

    private sealed record BrowserItem(string Name, string Path, bool IsDirectory, long Size, DateTimeOffset BackupUtc, BrowserItemState State, DateTimeOffset? DeletedUtc)
    {
        public bool CanRestore => State is not BrowserItemState.Available;
    }

    private enum BrowserItemState
    {
        Available,
        PendingDeletion,
        Deleted,
        ContainsDeletedContent,
        SourceUnavailable,
    }
}
