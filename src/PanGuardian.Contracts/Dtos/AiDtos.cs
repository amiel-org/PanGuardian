namespace PanGuardian.Contracts.Dtos;

public sealed record AiConfigDto
{
    public string BaseUrl { get; init; } = "https://api.openai.com/v1";
    public string Model { get; init; } = "gpt-4o-mini";
    public string ApiKey { get; init; } = string.Empty;
    public bool MaskUserPaths { get; init; } = true;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(BaseUrl)
        && !string.IsNullOrWhiteSpace(Model)
        && !string.IsNullOrWhiteSpace(ApiKey);
}

public sealed record DirectoryMetadataSummaryDto
{
    public required string MaskedPath { get; init; }
    public required string OriginalPath { get; init; }
    public long TotalBytes { get; init; }
    public long FileCount { get; init; }
    public DateTime? LatestModifiedUtc { get; init; }
    public DateTime? LatestAccessedUtc { get; init; }
    public bool ContainsExecutableOrDll { get; init; }
    public IReadOnlyList<string> TopSubdirectories { get; init; } = [];
    public IReadOnlyList<string> TopExtensions { get; init; } = [];
    public IReadOnlyList<string> RelatedRunningProcesses { get; init; } = [];
}

public sealed record AiDiagnosisResultDto
{
    public bool Success { get; init; }
    public string ErrorMessage { get; init; } = string.Empty;
    public string TargetPath { get; init; } = string.Empty;
    public string Classification { get; init; } = string.Empty;
    public string AiRiskLevel { get; init; } = "Review";
    public string FinalRiskLevel { get; init; } = "Review";
    public bool OverriddenBySafetyGuard { get; init; }
    public string SafetyGuardNote { get; init; } = string.Empty;
    public string Summary { get; init; } = string.Empty;
    public string RecommendedAction { get; init; } = string.Empty;
    public IReadOnlyList<string> SafeToCleanSubpaths { get; init; } = [];
    public IReadOnlyList<string> MustKeepSubpaths { get; init; } = [];
    public string RawRequestPreview { get; init; } = string.Empty;
}

public sealed record AiConnectionTestResultDto
{
    public bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
    public long LatencyMs { get; init; }
}
