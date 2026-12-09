namespace PanGuardian.Contracts.Dtos;

public sealed record AiDriveDirectoryAdviceDto
{
    public string DirectoryId { get; init; } = string.Empty;
    public string RiskLevel { get; init; } = "Review";
    public string Summary { get; init; } = string.Empty;
    public string RecommendedAction { get; init; } = string.Empty;
    public IReadOnlyList<string> SafeToCleanSubpaths { get; init; } = [];
    public IReadOnlyList<string> MustKeepSubpaths { get; init; } = [];
}

public sealed record AiDriveDiagnosisDto
{
    public bool Success { get; init; }
    public string ErrorMessage { get; init; } = string.Empty;
    public string OverallSummary { get; init; } = string.Empty;
    public string Strategy { get; init; } = string.Empty;
    public IReadOnlyList<string> AutoCleanupCandidateIds { get; init; } = [];
    public IReadOnlyList<string> DeferredCandidateIds { get; init; } = [];
    public IReadOnlyList<AiDriveDirectoryAdviceDto> DirectoryAdvice { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public string RawRequestPreview { get; init; } = string.Empty;
}

public sealed record AiDriveCleanupPlanDto
{
    public bool Success { get; init; }
    public string ErrorMessage { get; init; } = string.Empty;
    public string OverallSummary { get; init; } = string.Empty;
    public string Strategy { get; init; } = string.Empty;
    public IReadOnlyList<CleanupCandidateDto> ExecutableCandidates { get; init; } = [];
    public IReadOnlyList<AiDriveDirectoryAdviceDto> DirectoryAdvice { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public IReadOnlyList<string> ValidationNotes { get; init; } = [];
    public string RawRequestPreview { get; init; } = string.Empty;
    public long EstimatedBytes => ExecutableCandidates.Sum(x => Math.Max(0, x.SizeBytes));
    public bool HasExecutableItems => Success && ExecutableCandidates.Count > 0;
}
