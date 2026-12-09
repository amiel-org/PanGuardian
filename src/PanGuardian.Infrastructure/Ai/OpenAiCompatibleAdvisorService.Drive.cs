using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using PanGuardian.Contracts.Dtos;

namespace PanGuardian.Infrastructure.Ai;

public sealed partial class OpenAiCompatibleAdvisorService
{
    public string BuildDrivePromptPreview(
        DashboardSnapshotDto snapshot,
        IReadOnlyList<CleanupCandidateDto> candidates,
        bool maskUserPaths = true)
    {
        string Mask(string path) => maskUserPaths ? MaskPath(path) : path;

        var payload = new
        {
            task = "分析整个 Windows 系统盘，并只从本地扫描给出的候选 ID 中生成自动清理白名单",
            drive = snapshot.DriveName,
            totalSize = FormatSize(snapshot.TotalBytes),
            usedSize = FormatSize(snapshot.UsedBytes),
            freeSize = FormatSize(snapshot.FreeBytes),
            scannedAtUtc = snapshot.ScannedAtUtc,
            scanMode = snapshot.ScanMode,
            systemHealth = new
            {
                rebootPending = snapshot.SystemHealth.IsAnyRebootPending,
                summary = snapshot.SystemHealth.Summary
            },
            topSources = snapshot.TopSources
                .OrderByDescending(x => x.SizeBytes)
                .Take(15)
                .Select(x => new
                {
                    name = x.Name,
                    category = x.Badge,
                    size = FormatSize(x.SizeBytes),
                    delta = x.DeltaBytes.HasValue ? FormatSize(x.DeltaBytes.Value) : null,
                    path = string.IsNullOrWhiteSpace(x.PrimaryPath) ? null : Mask(x.PrimaryPath),
                    description = x.Description
                }),
            topDirectories = snapshot.TopDirectories
                .OrderByDescending(x => x.SizeBytes)
                .Take(30)
                .Select((x, index) => new
                {
                    directoryId = $"D{index + 1:000}",
                    name = x.Name,
                    path = Mask(x.FullPath),
                    category = x.Category,
                    size = FormatSize(x.SizeBytes),
                    fileCount = x.FileCount,
                    isProtected = x.IsProtected,
                    requiresAdmin = x.RequiresAdmin,
                    description = x.Description,
                    directChildDirectories = GetDirectChildDirectoryNames(x.FullPath)
                }),
            cleanupCandidates = candidates
                .OrderBy(x => x.Tier)
                .ThenByDescending(x => x.SizeBytes)
                .Take(60)
                .Select(x => new
                {
                    candidateId = x.Id,
                    name = x.Name,
                    path = Mask(x.FullPath),
                    category = x.Category,
                    tier = x.Tier,
                    risk = x.RiskLevel,
                    size = FormatSize(x.SizeBytes),
                    requiresAdmin = x.RequiresAdmin,
                    rebootBlocked = x.BlockedByRebootPending,
                    archiveOnly = x.IsArchiveOnly,
                    dismAction = x.IsDismAction,
                    description = x.Description,
                    warning = x.WarningNote
                })
        };

        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }

    private static IReadOnlyList<string> GetDirectChildDirectoryNames(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return [];
            return Directory.EnumerateDirectories(path)
                .Take(40)
                .Select(Path.GetFileName)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Cast<string>()
                .ToList();
        }
        catch
        {
            return [];
        }
    }
    public async Task<AiDriveDiagnosisDto> DiagnoseDriveAsync(
        DashboardSnapshotDto snapshot,
        IReadOnlyList<CleanupCandidateDto> candidates,
        AiConfigDto config,
        CancellationToken cancellationToken = default)
    {
        if (!config.IsConfigured)
        {
            return new AiDriveDiagnosisDto
            {
                Success = false,
                ErrorMessage = "尚未配置 OpenAI 兼容 API（请先在设置页填写 Base URL、API Key 和 Model）。"
            };
        }

        var previewJson = BuildDrivePromptPreview(snapshot, candidates, config.MaskUserPaths);
        const string systemPrompt = """
你是 Windows 系统盘治理的总分析师和清理计划制定者。现在分析的是整个系统盘，不是孤立目录。
输入包含整盘容量、空间来源、高占用目录，以及本地扫描器真实发现的 cleanupCandidates。
你的任务是理解全局、确定优先级，并生成一个保守但可执行的自动清理白名单。

严格规则：
1. auto_cleanup_candidate_ids 只能原样复制输入 cleanupCandidates 中的 candidateId，严禁编造 ID、路径、命令或脚本。
2. 只选择能够明确重建的缓存、临时文件和普通历史日志；优先少而准，不追求清理数量。
3. 不得选择个人文档、图片、聊天数据库、凭据、Cookie/登录态、程序内核、模型文件、备份、项目代码或任何不确定项。
4. requiresAdmin=true、rebootBlocked=true、archiveOnly=true、dismAction=true、tier=C 的候选项一律不得进入自动清理，可放入 deferred_candidate_ids。
5. directory_advice 用于解释 .codex、.workbuddy、Program Files 等大目录。safe_to_clean_subpaths 只能列该目录下的直接子目录名，且仅限 .tmp、tmp、Temp、Cache、.cache、Code Cache、GPUCache、Logs、CrashDumps 等明确可重建缓存；不得输出绝对路径、..、个人数据、数据库、插件或程序目录。
6. 只能依据输入元数据判断；信息不足就保持 Review，不要猜测。
7. 只输出一个纯 JSON 对象，不要 Markdown，格式：
{
  "overall_summary": "整盘空间现状与主要占用来源",
  "strategy": "本轮 AI 清理策略与优先级",
  "auto_cleanup_candidate_ids": ["真实 candidateId"],
  "deferred_candidate_ids": ["需要人工处理的真实 candidateId"],
  "directory_advice": [
    {"directory_id":"D001","risk_level":"Safe|Review|Dangerous","summary":"目录判断","recommended_action":"具体建议","safe_to_clean_subpaths":[".tmp"],"must_keep_subpaths":["plugins","memories"]}
  ],
  "warnings": ["风险或限制"]
}
""";
        var originalUserPrompt = $"请基于以下整盘扫描事实生成清理计划 JSON：\n{previewJson}";
        var messages = new List<object>
        {
            new { role = "system", content = systemPrompt },
            new { role = "user", content = originalUserPrompt }
        };
        var combinedContent = new global::System.Text.StringBuilder();
        var totalReasoningLength = 0;
        const int maxRounds = 4;
        const int maxTokensPerRound = 16384;

        try
        {
            var endpoint = ResolveChatCompletionsEndpoint(config.BaseUrl);
            for (var round = 1; round <= maxRounds; round++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var body = new
                {
                    model = config.Model.Trim(),
                    temperature = 0.1,
                    max_tokens = maxTokensPerRound,
                    messages
                };

                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey.Trim());
                req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

                using var resp = await _httpClient.SendAsync(req, cancellationToken);
                var rawResponse = await resp.Content.ReadAsStringAsync(cancellationToken);
                if (!resp.IsSuccessStatusCode)
                {
                    var snippet = rawResponse.Length > 300 ? rawResponse[..300] + "..." : rawResponse;
                    return new AiDriveDiagnosisDto
                    {
                        Success = false,
                        RawRequestPreview = previewJson,
                        ErrorMessage = $"整盘 AI 诊断接口返回 {(int)resp.StatusCode}（第 {round} 轮）：{snippet}"
                    };
                }

                var payload = ExtractAssistantPayload(rawResponse, allowEmptyContent: true);
                totalReasoningLength += payload.ReasoningLength;
                var chunk = payload.Content ?? string.Empty;
                var isTruncated = payload.FinishReason.Equals("length", StringComparison.OrdinalIgnoreCase);
                if (!isTruncated)
                {
                    if (!string.IsNullOrWhiteSpace(chunk)) combinedContent.Append(chunk);
                    var finalContent = combinedContent.ToString();
                    if (string.IsNullOrWhiteSpace(finalContent))
                    {
                        return new AiDriveDiagnosisDto
                        {
                            Success = false,
                            RawRequestPreview = previewJson,
                            ErrorMessage = $"模型返回了空 content（第 {round} 轮，finish_reason={payload.FinishReason}）。未执行任何清理。"
                        };
                    }

                    try
                    {
                        return ParseDriveDiagnosisJson(finalContent, previewJson);
                    }
                    catch (JsonException) when (round > 1 && !string.Equals(finalContent, chunk, StringComparison.Ordinal))
                    {
                        // Some compatible providers restart the JSON instead of continuing it.
                        return ParseDriveDiagnosisJson(chunk, previewJson);
                    }
                }

                if (round == maxRounds) break;
                if (string.IsNullOrWhiteSpace(chunk))
                {
                    messages = new List<object>
                    {
                        new { role = "system", content = systemPrompt },
                        new
                        {
                            role = "user",
                            content = originalUserPrompt
                                + "\n\n上一次请求把输出额度全部用于推理，未返回正文。本轮仍请保持完整分析，但务必为最终纯 JSON 正文预留足够输出空间。"
                        }
                    };
                }
                else
                {
                    combinedContent.Append(chunk);
                    messages.Add(new { role = "assistant", content = chunk });
                    messages.Add(new
                    {
                        role = "user",
                        content = "上一轮 JSON 在输出上限处截断。请从上一轮最后一个字符之后继续，只输出剩余部分；不要重复任何字符，不要 Markdown，不要重新分析。"
                    });
                }
            }

            return new AiDriveDiagnosisDto
            {
                Success = false,
                RawRequestPreview = previewJson,
                ErrorMessage = $"整盘 AI 连续 {maxRounds} 轮仍未返回完整 JSON（finish_reason=length，累计 reasoning_content={totalReasoningLength} 字符）。已丢弃不完整方案，未执行任何清理。"
            };
        }
        catch (Exception ex)
        {
            return new AiDriveDiagnosisDto
            {
                Success = false,
                RawRequestPreview = previewJson,
                ErrorMessage = $"整盘 AI 诊断失败：{ex.Message}"
            };
        }
    }
    private static AiDriveDiagnosisDto ParseDriveDiagnosisJson(string content, string previewJson)
    {
        var cleaned = content.Trim();
        var fenceMatch = global::System.Text.RegularExpressions.Regex.Match(
            cleaned,
            @"```(?:json)?\s*([\s\S]*?)\s*```",
            global::System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (fenceMatch.Success) cleaned = fenceMatch.Groups[1].Value.Trim();

        var startIdx = cleaned.IndexOf('{');
        var endIdx = cleaned.LastIndexOf('}');
        if (startIdx >= 0 && endIdx > startIdx) cleaned = cleaned[startIdx..(endIdx + 1)];

        using var doc = JsonDocument.Parse(cleaned);
        var root = doc.RootElement;
        var advice = new List<AiDriveDirectoryAdviceDto>();
        if (root.TryGetProperty("directory_advice", out var adviceEl) && adviceEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in adviceEl.EnumerateArray().Take(30))
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var risk = GetString(item, "risk_level", "Review");
                if (risk is not ("Safe" or "Review" or "Dangerous")) risk = "Review";
                advice.Add(new AiDriveDirectoryAdviceDto
                {
                    DirectoryId = GetString(item, "directory_id", string.Empty),
                    RiskLevel = risk,
                    Summary = GetString(item, "summary", "未提供目录摘要"),
                    RecommendedAction = GetString(item, "recommended_action", "请人工复查"),
                    SafeToCleanSubpaths = GetStringList(item, "safe_to_clean_subpaths"),
                    MustKeepSubpaths = GetStringList(item, "must_keep_subpaths")
                });
            }
        }

        return new AiDriveDiagnosisDto
        {
            Success = true,
            OverallSummary = GetString(root, "overall_summary", "AI 已完成整盘分析。"),
            Strategy = GetString(root, "strategy", "优先处理明确可重建的缓存与日志。"),
            AutoCleanupCandidateIds = GetStringList(root, "auto_cleanup_candidate_ids").Take(40).ToList(),
            DeferredCandidateIds = GetStringList(root, "deferred_candidate_ids").Take(60).ToList(),
            DirectoryAdvice = advice,
            Warnings = GetStringList(root, "warnings"),
            RawRequestPreview = previewJson
        };
    }
}
