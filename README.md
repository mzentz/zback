# ZBack

ZBack is a small, daily family-file backup application for Azure Blob Storage's Cold tier. It has a platform-neutral core, a manual console host, and a Windows Service host. A future Linux host can reference `ZBack.Core` without moving backup logic.

## Design

- `settings.yml` declares source folders, recursive scanning, and global or per-source file wildcard exclusions.
- Every source is scanned and hashed with SHA-256. Reparse-point directories are skipped to prevent traversal loops.
- Each machine has its own Blob container, derived from that machine's name. Within that container, `manifests/catalog.json` is the master source list and `manifests/roots/<id>.json` is the source-level file and folder list. Both record the current computer name, derived container name, and every computer name previously observed for that backup.
- File blobs are immutable and checksum-addressed. A modification uploads a fresh blob and appends a version in that file's manifest entry.
- Deleted files and prior file versions remain for 365 days by default. A later successful scan prunes expired content.
- If a completed scan would delete at least 25% of a source's active files *and* at least 10 files, it stops before writing anything. Adjust `retention.massDeletionThresholdPercent` and `retention.massDeletionMinimumFiles` only after reviewing the cause.

Cold is an online access tier, so the app can read its manifests each day. It does not use the Archive tier.

## Configure

1. Edit the shipped `settings.yml` (or place a customized copy beside the executable), especially its source paths.
2. Set a machine-level environment variable for the account connection string (the sample uses `ZBACK_STORAGE_CONNECTION_STRING`). The service account must be able to read that variable. A direct `storage.connectionString` is supported but should not be committed.
3. The service derives its Blob container name from the current computer name. It lowercases the value, replaces unsupported characters with dashes, and truncates long values with a stable suffix to satisfy Azure's 3-63 character container-name rules.

Wildcards match either the normalized path relative to a source (`Camera/preview.tmp`) or just the file name (`preview.tmp`). They exclude files, not directories.

## Run manually

```powershell
$env:ZBACK_STORAGE_CONNECTION_STRING = "DefaultEndpointsProtocol=https;..."
dotnet run --project .\ZBack.Console -- sync --settings .\settings.yml
```

## Build and install the Windows Service

Publish it, put `settings.yml` beside `ZBack.WindowsService.exe`, and install from an elevated PowerShell window:

```powershell
dotnet publish .\ZBack.WindowsService -c Release -r win-x64 --self-contained false -o C:\ZBack
sc.exe create ZBack binPath= "C:\ZBack\ZBack.WindowsService.exe" start= auto
sc.exe start ZBack
```

The service evaluates `schedule.dailyTimeLocal` after startup and runs once at that local time each day. Its operational messages are available through the Windows Event Log.

## Windows installer

The installer installs a self-contained Windows Service, creates an unconfigured runtime settings file at `C:\ProgramData\ZBack\settings.yml`, and adds the ZBack notification-area tray app to the installing user's Startup folder. The tray icon opens the dashboard and reports whether the local service is reachable.

Install Inno Setup 6, then create the distributable installer:

    task windows-installer

The output is `artifacts/installer/ZBack-Setup.exe`. Its uninstaller stops and removes the Windows Service and application files, but deliberately preserves the ProgramData settings file so an uninstall cannot erase the Azure connection configuration or backup setup.

After installation, open the tray icon and choose **Open ZBack dashboard**. Use **Settings** to save the Azure Storage connection string and one or more source folders; until then, the service stays running but does not scan or write backups.

## Dashboard

The service downloads the catalog and every root manifest before its backup worker starts. The local-only dashboard at the first URL in `web.urls` (by default, http://127.0.0.1:5080) compares that inventory to the configured source roots. It lists backed-up roots and their active sizes, supports folder-by-folder navigation, flags unavailable roots and missing files/folders, and includes a backup-history tab. Successful backup runs are retained in manifests/history.json, newest first.

Use **Backup now** on the Folders page to start an immediate asynchronous scan. The dashboard polls `GET /api/backup-status` every second while it runs; `POST /api/backup-now` starts it and returns `202 Accepted`. Scheduled and user-requested runs share one coordinator, so a second click (or a scheduled time reached during a manual run) never starts a competing backup.

For a missing item, use its Restore form. The target defaults to the recorded source root; change it to a replacement drive or folder when recovering a failed drive. Restore recreates required directories, downloads the newest backed-up version, verifies its SHA-256 checksum, and never overwrites an existing local file. Restoring to the original source root reactivates the verified item immediately; restoring to another folder creates a recovery copy while preserving the original deleted status. Deleted items remain visible and restoreable for the configured retention period.

The web endpoint lives in the reusable ZBack.Web project, while ZBack.WindowsService only hosts it. A future Linux daemon can reference ZBack.Web and expose the same interface.

## Local Docker development

Run task dev-up to start an Azurite Blob Storage emulator and the same long-running ZBack worker used by the Windows Service project. The worker runs immediately and rescans every 10 seconds in development. It mounts the project-local dev/backup-source Windows folder at /backup-source, so add, edit, or delete files there to exercise the backup behavior.

    task dev-up
    docker compose logs --follow zback
    task dev-down

The development settings use Azurite's well-known local-only credentials and the Hot tier because Azurite is a Blob emulator, not a storage-cost/tier emulator. Production settings.yml continues to use the Cold tier. The emulator's Blob endpoint is also exposed at http://localhost:10010. Docker assigns the ZBack container the hostname zback-dev, so its development Blob container is predictably named zback-dev.

The Docker dashboard is available at http://localhost:5189.

## Recovery notes

The application intentionally creates a durable version history. Recovery tooling is not part of this first implementation; use Azure Storage Explorer to download the blob named by the desired manifest version. Keep the connection string secret and consider enabling Azure Blob soft-delete and versioning as account-level defense in depth.
