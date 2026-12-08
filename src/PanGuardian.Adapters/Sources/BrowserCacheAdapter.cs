using PanGuardian.Adapters.Helpers;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Adapters.Sources;

public sealed class BrowserCacheAdapter : ISourceAdapter
{
    private static readonly string[] SafeCacheSubfolders =
    [
        "Cache",
        "Code Cache",
        "GPUCache",
        "GrShaderCache",
        "ShaderCache"
    ];

    private readonly string _localAppData;

    public BrowserCacheAdapter(string? localAppDataOverride = null)
    {
        _localAppData = localAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    }

    public string SourceName => "浏览器真缓存";
    public string Badge => "安全可清";
    public int Priority => 30;

    public SourceUsageDto ScanUsage(CancellationToken cancellationToken = default)
    {
        var items = DiscoverCleanupCandidates(new SystemHealthStatusDto(), cancellationToken);
        return new SourceUsageDto
        {
            Name = SourceName,
            Badge = Badge,
            RiskLevel = "Safe",
            SizeBytes = items.Sum(x => x.SizeBytes),
            PrimaryPath = items.FirstOrDefault()?.FullPath,
            Description = "仅统计 Edge / Chrome 的 Cache、Code Cache、GPUCache，严格保留 Cookie(Network)、Local Storage 与书签。"
        };
    }

    public IReadOnlyList<CleanupCandidateDto> DiscoverCleanupCandidates(SystemHealthStatusDto health, CancellationToken cancellationToken = default)
    {
        var list = new List<CleanupCandidateDto>();
        var browserRoots = new (string Label, string UserDataPath)[]
        {
            ("Microsoft Edge", Path.Combine(_localAppData, "Microsoft", "Edge", "User Data")),
            ("Google Chrome", Path.Combine(_localAppData, "Google", "Chrome", "User Data"))
        };

        foreach (var (label, userData) in browserRoots)
        {
            if (!Directory.Exists(userData)) continue;

            var profileDirs = new List<string>();
            var defaultProfile = Path.Combine(userData, "Default");
            if (Directory.Exists(defaultProfile)) profileDirs.Add(defaultProfile);

            try
            {
                profileDirs.AddRange(Directory.EnumerateDirectories(userData, "Profile *"));
            }
            catch
            {
            }

            foreach (var profile in profileDirs)
            {
                var profileName = Path.GetFileName(profile);
                foreach (var sub in SafeCacheSubfolders)
                {
                    var cacheDir = Path.Combine(profile, sub);
                    if (!Directory.Exists(cacheDir)) continue;
                    var res = DirectoryMeasureHelper.Measure(cacheDir, cancellationToken);
                    if (res.TotalBytes < 5L * 1024 * 1024) continue;

                    list.Add(new CleanupCandidateDto
                    {
                        Id = $"browser-{label}-{profileName}-{sub}".Replace(' ', '-').ToLowerInvariant(),
                        Tier = "A",
                        RiskLevel = "Safe",
                        Category = "浏览器缓存",
                        Name = $"{label} ({profileName}) - {sub}",
                        FullPath = cacheDir,
                        IsDirectory = true,
                        ClearContentsOnly = true,
                        DefaultSelected = true,
                        SizeBytes = res.TotalBytes,
                        FileCount = res.FileCount,
                        LastModifiedUtc = res.LatestModifiedUtc,
                        Description = "纯网页/脚本/着色器缓存，清理不丢登录态（保留 Network/Local Storage）。"
                    });
                }
            }
        }

        return list.OrderByDescending(x => x.SizeBytes).ToList();
    }
}
