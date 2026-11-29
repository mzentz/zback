using Microsoft.Extensions.Logging;

namespace ZBack.Core;

public sealed class FolderScanner(ILogger<FolderScanner> logger)
{
    public async Task<ScanResult> ScanAsync(SourceSettings source, IEnumerable<string> globalExcludes, CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(source.Path);
        if (!Directory.Exists(root))
        {
            logger.LogError("Source folder does not exist: {SourcePath}", root);
            return new ScanResult([], [], false);
        }

        var matcher = new GlobMatcher(globalExcludes.Concat(source.Exclude));
        var directories = new List<string>();
        var files = new List<ScannedFile>();
        var pending = new Stack<string>();
        pending.Push(root);
        var completed = true;

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            try
            {
                if (!string.Equals(directory, root, StringComparison.OrdinalIgnoreCase))
                {
                    directories.Add(ToRelative(root, directory));
                }

                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var relativePath = ToRelative(root, file);
                    if (matcher.IsMatch(relativePath))
                    {
                        continue;
                    }

                    try
                    {
                        var info = new FileInfo(file);
                        var checksum = await Hashing.Sha256Async(file, cancellationToken);
                        files.Add(new ScannedFile(relativePath, info.Length, info.LastWriteTimeUtc, checksum, file));
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        completed = false;
                        logger.LogWarning(exception, "Could not read file {FilePath}; deletion detection is disabled for this root", file);
                    }
                }

                if (!source.Recursive)
                {
                    continue;
                }

                foreach (var child in Directory.EnumerateDirectories(directory))
                {
                    var attributes = File.GetAttributes(child);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        logger.LogWarning("Skipping reparse-point directory {DirectoryPath}", child);
                        continue;
                    }

                    pending.Push(child);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                completed = false;
                logger.LogWarning(exception, "Could not enumerate directory {DirectoryPath}; deletion detection is disabled for this root", directory);
            }
        }

        return new ScanResult(directories, files, completed);
    }

    private static string ToRelative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
}
