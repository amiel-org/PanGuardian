using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Application.Services;

public sealed class ByteSizeFormatter : IStorageFormatter
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    public string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        double size = bytes;
        var idx = 0;
        while (size >= 1024 && idx < Units.Length - 1)
        {
            size /= 1024;
            idx++;
        }

        return $"{size:0.##} {Units[idx]}";
    }

    public string FormatSignedBytes(long bytes)
    {
        if (bytes == 0) return "0 B";
        var prefix = bytes > 0 ? "+" : "-";
        return prefix + FormatBytes(Math.Abs(bytes));
    }
}
