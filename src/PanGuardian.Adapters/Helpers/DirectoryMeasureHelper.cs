namespace PanGuardian.Adapters.Helpers;

public sealed record DirectoryMeasureResult(
    long TotalBytes,
    long FileCount,
    int AccessDeniedCount,
    DateTime? LatestModifiedUtc,
    bool IsTruncated);

public static class DirectoryMeasureHelper
{
    public static DirectoryMeasureResult Measure(
        string rootPath,
        CancellationToken cancellationToken = default,
        int? maxFiles = null)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            return new DirectoryMeasureResult(0, 0, 0, null, false);
        }

        if (File.Exists(rootPath))
        {
            try
            {
                var fi = new FileInfo(rootPath);
                return new DirectoryMeasureResult(fi.Length, 1, 0, fi.LastWriteTimeUtc, false);
            }
            catch (UnauthorizedAccessException)
            {
                return new DirectoryMeasureResult(0, 0, 1, null, false);
            }
            catch
            {
                return new DirectoryMeasureResult(0, 0, 0, null, false);
            }
        }

        if (!Directory.Exists(rootPath))
        {
            return new DirectoryMeasureResult(0, 0, 0, null, false);
        }

        long totalBytes = 0;
        long fileCount = 0;
        var denied = 0;
        DateTime? latestWrite = null;
        var truncated = false;

        var stack = new Stack<string>();
        stack.Push(rootPath);

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (maxFiles.HasValue && fileCount >= maxFiles.Value)
            {
                truncated = true;
                break;
            }

            var current = stack.Pop();
            if (IsReparsePoint(current))
            {
                continue;
            }

            try
            {
                foreach (var file in Directory.EnumerateFiles(current))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (maxFiles.HasValue && fileCount >= maxFiles.Value)
                    {
                        truncated = true;
                        break;
                    }

                    try
                    {
                        if (IsReparsePoint(file)) continue;
                        var info = new FileInfo(file);
                        totalBytes += info.Length;
                        fileCount++;
                        if (!latestWrite.HasValue || info.LastWriteTimeUtc > latestWrite)
                        {
                            latestWrite = info.LastWriteTimeUtc;
                        }
                    }
                    catch (UnauthorizedAccessException)
                    {
                        denied++;
                    }
                    catch (IOException)
                    {
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
                denied++;
            }
            catch (IOException)
            {
            }

            try
            {
                foreach (var dir in Directory.EnumerateDirectories(current))
                {
                    if (!IsReparsePoint(dir))
                    {
                        stack.Push(dir);
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
                denied++;
            }
            catch (IOException)
            {
            }
        }

        return new DirectoryMeasureResult(totalBytes, fileCount, denied, latestWrite, truncated);
    }

    public static bool IsReparsePoint(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch
        {
            return false;
        }
    }
}
