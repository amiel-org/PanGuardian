using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Infrastructure.Ai;

public sealed partial class OpenAiCompatibleAdvisorService : IAiAdvisorService
{
    private readonly HttpClient _httpClient;
    private readonly ISafetyGuard _safetyGuard;
    private readonly ISystemPlatformService _platformService;

    public OpenAiCompatibleAdvisorService(
        ISafetyGuard safetyGuard,
        ISystemPlatformService platformService,
        HttpClient? httpClient = null)
    {
        _safetyGuard = safetyGuard;
        _platformService = platformService;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(300) };
    }

    public DirectoryMetadataSummaryDto CollectMetadata(string directoryPath, bool maskUserPaths = true, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(directoryPath);
        long totalBytes = 0;
        long fileCount = 0;
        DateTime? latestWrite = null;
        DateTime? latestAccess = null;
        var hasExecOrDll = false;

        var extSizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var topSubdirs = new List<(string Name, long Size)>();

        if (Directory.Exists(fullPath))
        {
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(fullPath).Take(30))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (IsReparsePoint(sub)) continue;

                    var (subBytes, subFiles, subHasExec, subWrite, subAccess) = ProbeSubtree(sub, extSizes, cancellationToken, maxFiles: 15_000);
                    totalBytes += subBytes;
                    fileCount += subFiles;
                    hasExecOrDll |= subHasExec;
                    if (subWrite.HasValue && (!latestWrite.HasValue || subWrite > latestWrite)) latestWrite = subWrite;
                    if (subAccess.HasValue && (!latestAccess.HasValue || subAccess > latestAccess)) latestAccess = subAccess;
                    topSubdirs.Add((Path.GetFileName(sub), subBytes));
                }

                foreach (var file in Directory.EnumerateFiles(fullPath).Take(2000))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var info = new FileInfo(file);
                        totalBytes += info.Length;
                        fileCount++;
                        var ext = string.IsNullOrEmpty(info.Extension) ? "(无后缀)" : info.Extension.ToLowerInvariant();
                        extSizes[ext] = extSizes.GetValueOrDefault(ext) + info.Length;
                        if (ext is ".exe" or ".dll" or ".sys") hasExecOrDll = true;
                        if (!latestWrite.HasValue || info.LastWriteTimeUtc > latestWrite) latestWrite = info.LastWriteTimeUtc;
                        if (!latestAccess.HasValue || info.LastAccessTimeUtc > latestAccess) latestAccess = info.LastAccessTimeUtc;
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }

        var folderToken = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var running = _platformService.GetRunningProcessNames()
            .Where(p => !string.IsNullOrWhiteSpace(folderToken)
                && folderToken.Length >= 3
                && p.Contains(folderToken, StringComparison.OrdinalIgnoreCase))
            .Take(8)
            .ToList();

        return new DirectoryMetadataSummaryDto
        {
            OriginalPath = fullPath,
            MaskedPath = maskUserPaths ? MaskPath(fullPath) : fullPath,
            TotalBytes = totalBytes,
            FileCount = fileCount,
            LatestModifiedUtc = latestWrite,
            LatestAccessedUtc = latestAccess,
            ContainsExecutableOrDll = hasExecOrDll,
            TopSubdirectories = topSubdirs
                .OrderByDescending(x => x.Size)
                .Take(12)
                .Select(x => $"{x.Name} ({FormatSize(x.Size)})")
                .ToList(),
            TopExtensions = extSizes
                .OrderByDescending(kv => kv.Value)
                .Take(10)
                .Select(kv => $"{kv.Key}: {FormatSize(kv.Value)}")
                .ToList(),
            RelatedRunningProcesses = running
        };
    }

    public string BuildPromptPreview(DirectoryMetadataSummaryDto metadata)
    {
        var payload = new
        {
            path = metadata.MaskedPath,
            totalSize = FormatSize(metadata.TotalBytes),
            fileCount = metadata.FileCount,
            latestModifiedUtc = metadata.LatestModifiedUtc?.ToString("yyyy-MM-dd HH:mm"),
            latestAccessedUtc = metadata.LatestAccessedUtc?.ToString("yyyy-MM-dd HH:mm"),
            containsExecutableOrDll = metadata.ContainsExecutableOrDll,
            topSubdirectories = metadata.TopSubdirectories,
            topExtensions = metadata.TopExtensions,
            relatedRunningProcesses = metadata.RelatedRunningProcesses
        };

        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }

    public async Task<AiConnectionTestResultDto> TestConnectionAsync(AiConfigDto config, CancellationToken cancellationToken = default)
    {
        if (!config.IsConfigured)
        {
            return new AiConnectionTestResultDto { Success = false, Message = "请先完整填写 Base URL、API Key 和 Model。" };
        }

        var sw = Stopwatch.StartNew();
        try
        {
            var endpoint = ResolveChatCompletionsEndpoint(config.BaseUrl);
            var body = new
            {
                model = config.Model.Trim(),
                messages = new[]
                {
                    new { role = "user", content = "Reply with OK only." }
                },
                max_tokens = 8,
                temperature = 0
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey.Trim());
            req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

            using var resp = await _httpClient.SendAsync(req, cancellationToken);
            sw.Stop();

            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync(cancellationToken);
                var snippet = err.Length > 240 ? err[..240] + "..." : err;
                return new AiConnectionTestResultDto
                {
                    Success = false,
                    LatencyMs = sw.ElapsedMilliseconds,
                    Message = $"接口返回 {(int)resp.StatusCode}：{snippet}"
                };
            }

            return new AiConnectionTestResultDto
            {
                Success = true,
                LatencyMs = sw.ElapsedMilliseconds,
                Message = $"连接成功（{sw.ElapsedMilliseconds} ms，模型：{config.Model.Trim()}）。"
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new AiConnectionTestResultDto
            {
                Success = false,
                LatencyMs = sw.ElapsedMilliseconds,
                Message = $"连接失败：{ex.Message}"
            };
        }
    }

    public async Task<AiDiagnosisResultDto> DiagnoseDirectoryAsync(string directoryPath, AiConfigDto config, CancellationToken cancellationToken = default)
    {
        if (!config.IsConfigured)
        {
            return new AiDiagnosisResultDto
            {
                Success = false,
                TargetPath = directoryPath,
                ErrorMessage = "尚未配置 OpenAI 兼容 API（请先在设置页填写 Base URL、API Key 和 Model）。"
            };
        }

        var metadata = CollectMetadata(directoryPath, config.MaskUserPaths, cancellationToken);
        var previewJson = BuildPromptPreview(metadata);
        var health = _platformService.GetSystemHealth();

        try
        {
            var endpoint = ResolveChatCompletionsEndpoint(config.BaseUrl);
            var systemPrompt = """
你是 Windows 磁盘空间安全治理专家。用户会给你一个脱敏后的目录元数据摘要（不含任何文件内容）。
你必须严格遵守以下原则：
1. 严禁把包含 .exe/.dll 的程序本体或浏览器内核（如 DotNetBrowser/chromium）误判为“可整体删除的缓存”。
2. 若目录是“程序本体 + 缓存混合目录”，请明确区分 safe_to_clean_subpaths（仅限 Cache/Code Cache/GPUCache/Logs 等真缓存）与 must_keep_subpaths（内核、登录态 Cookie/Network、Local Storage、数据库）。
3. 只输出一个纯 JSON 对象，不要附加解释文字，格式如下：
{
  "classification": "真缓存 | 历史日志 | 安装包残留 | 程序内核本体 | 混合目录 | 个人数据",
  "risk_level": "Safe | Review | Dangerous",
  "summary": "一句话讲清这是什么、为什么占空间",
  "recommended_action": "给出保守且可落地的处理建议",
  "safe_to_clean_subpaths": ["子目录相对名"],
  "must_keep_subpaths": ["必须保留的子目录或文件类型"]
}
""";

            var body = new
            {
                model = config.Model.Trim(),
                temperature = 0.1,
                messages = new[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = $"请分析该目录元数据并返回 JSON：\n{previewJson}" }
                }
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey.Trim());
            req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

            using var resp = await _httpClient.SendAsync(req, cancellationToken);
            var rawResponse = await resp.Content.ReadAsStringAsync(cancellationToken);
            if (!resp.IsSuccessStatusCode)
            {
                var snippet = rawResponse.Length > 260 ? rawResponse[..260] + "..." : rawResponse;
                return new AiDiagnosisResultDto
                {
                    Success = false,
                    TargetPath = directoryPath,
                    RawRequestPreview = previewJson,
                    ErrorMessage = $"模型接口返回 {(int)resp.StatusCode}：{snippet}"
                };
            }

            var content = ExtractAssistantContent(rawResponse);
            var parsed = ParseDiagnosisJson(content, directoryPath, previewJson);

            return _safetyGuard.EnforceOnAiDiagnosis(parsed, metadata, health);
        }
        catch (Exception ex)
        {
            return new AiDiagnosisResultDto
            {
                Success = false,
                TargetPath = directoryPath,
                RawRequestPreview = previewJson,
                ErrorMessage = $"AI 诊断失败：{ex.Message}"
            };
        }
    }

    public static string ResolveChatCompletionsEndpoint(string baseUrl)
    {
        var trimmed = baseUrl.Trim().TrimEnd('/');
        if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        return trimmed + "/chat/completions";
    }

    public static string MaskPath(string fullPath)
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile) &&
            fullPath.StartsWith(userProfile, StringComparison.OrdinalIgnoreCase))
        {
            var userName = Path.GetFileName(userProfile.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrWhiteSpace(userName))
            {
                return Regex.Replace(
                    fullPath,
                    @"([\\/])" + Regex.Escape(userName) + @"(?=[\\/]|$)",
                    "$1<USER>",
                    RegexOptions.IgnoreCase);
            }
        }

        return Regex.Replace(fullPath, @"(?i)(:\\Users\\)([^\\]+)", "$1<USER>");
    }

    private static string ExtractAssistantContent(string rawResponse)
        => ExtractAssistantPayload(rawResponse).Content;

    private static (string Content, string FinishReason, int ReasoningLength) ExtractAssistantPayload(
        string rawResponse,
        bool allowEmptyContent = false)
    {
        if (string.IsNullOrWhiteSpace(rawResponse))
        {
            throw new InvalidOperationException("模型接口返回了空 HTTP 响应。");
        }

        using var doc = JsonDocument.Parse(rawResponse);
        if (!doc.RootElement.TryGetProperty("choices", out var choices)
            || choices.ValueKind != JsonValueKind.Array
            || choices.GetArrayLength() == 0)
        {
            throw new InvalidOperationException("模型响应中没有 choices。");
        }

        var choice = choices[0];
        var finishReason = choice.TryGetProperty("finish_reason", out var finish)
            ? finish.GetString() ?? string.Empty
            : string.Empty;
        if (!choice.TryGetProperty("message", out var message))
        {
            throw new InvalidOperationException("模型响应中没有 message。");
        }

        var reasoningLength = 0;
        if (message.TryGetProperty("reasoning_content", out var reasoning)
            && reasoning.ValueKind == JsonValueKind.String)
        {
            reasoningLength = reasoning.GetString()?.Length ?? 0;
        }

        var content = string.Empty;
        if (message.TryGetProperty("content", out var contentEl))
        {
            if (contentEl.ValueKind == JsonValueKind.String)
            {
                content = contentEl.GetString() ?? string.Empty;
            }
            else if (contentEl.ValueKind == JsonValueKind.Array)
            {
                var parts = new List<string>();
                foreach (var part in contentEl.EnumerateArray())
                {
                    if (part.ValueKind == JsonValueKind.String)
                    {
                        parts.Add(part.GetString() ?? string.Empty);
                    }
                    else if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("text", out var text))
                    {
                        if (text.ValueKind == JsonValueKind.String) parts.Add(text.GetString() ?? string.Empty);
                        if (text.ValueKind == JsonValueKind.Object && text.TryGetProperty("value", out var value)
                            && value.ValueKind == JsonValueKind.String) parts.Add(value.GetString() ?? string.Empty);
                    }
                }
                content = string.Join("\n", parts);
            }
        }

        if (!allowEmptyContent && string.IsNullOrWhiteSpace(content))
        {
            var reason = finishReason.Equals("length", StringComparison.OrdinalIgnoreCase)
                ? $"模型把输出 token 额度耗尽在推理阶段，尚未输出 JSON（finish_reason=length，reasoning_content={reasoningLength} 字符）。"
                : $"模型返回了空 content（finish_reason={finishReason}，reasoning_content={reasoningLength} 字符）。";
            throw new InvalidOperationException(reason);
        }

        return (content, finishReason, reasoningLength);
    }
    private static AiDiagnosisResultDto ParseDiagnosisJson(string content, string targetPath, string previewJson)
    {
        var cleaned = content.Trim();
        var fenceMatch = Regex.Match(cleaned, @"```(?:json)?\s*([\s\S]*?)\s*```", RegexOptions.IgnoreCase);
        if (fenceMatch.Success)
        {
            cleaned = fenceMatch.Groups[1].Value.Trim();
        }

        var startIdx = cleaned.IndexOf('{');
        var endIdx = cleaned.LastIndexOf('}');
        if (startIdx >= 0 && endIdx > startIdx)
        {
            cleaned = cleaned[startIdx..(endIdx + 1)];
        }

        using var doc = JsonDocument.Parse(cleaned);
        var root = doc.RootElement;

        var risk = GetString(root, "risk_level", "Review");
        if (risk is not ("Safe" or "Review" or "Dangerous"))
        {
            risk = "Review";
        }

        return new AiDiagnosisResultDto
        {
            Success = true,
            TargetPath = targetPath,
            Classification = GetString(root, "classification", "未分类"),
            AiRiskLevel = risk,
            FinalRiskLevel = risk,
            Summary = GetString(root, "summary", "未提供摘要"),
            RecommendedAction = GetString(root, "recommended_action", "请人工核对后再决定是否清理"),
            SafeToCleanSubpaths = GetStringList(root, "safe_to_clean_subpaths"),
            MustKeepSubpaths = GetStringList(root, "must_keep_subpaths"),
            RawRequestPreview = previewJson
        };
    }

    private static string GetString(JsonElement el, string prop, string fallback)
    {
        return el.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.String
            ? val.GetString() ?? fallback
            : fallback;
    }

    private static IReadOnlyList<string> GetStringList(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var val) || val.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<string>();
        foreach (var item in val.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
            {
                list.Add(item.GetString()!);
            }
        }

        return list;
    }

    private static (long Bytes, long Files, bool HasExec, DateTime? WriteUtc, DateTime? AccessUtc) ProbeSubtree(
        string root,
        Dictionary<string, long> extSizes,
        CancellationToken cancellationToken,
        int maxFiles)
    {
        long bytes = 0;
        long files = 0;
        var hasExec = false;
        DateTime? writeUtc = null;
        DateTime? accessUtc = null;

        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0 && files < maxFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = stack.Pop();
            if (IsReparsePoint(current)) continue;

            try
            {
                foreach (var f in Directory.EnumerateFiles(current))
                {
                    if (files >= maxFiles) break;
                    try
                    {
                        var info = new FileInfo(f);
                        bytes += info.Length;
                        files++;
                        var ext = string.IsNullOrEmpty(info.Extension) ? "(无后缀)" : info.Extension.ToLowerInvariant();
                        extSizes[ext] = extSizes.GetValueOrDefault(ext) + info.Length;
                        if (ext is ".exe" or ".dll" or ".sys") hasExec = true;
                        if (!writeUtc.HasValue || info.LastWriteTimeUtc > writeUtc) writeUtc = info.LastWriteTimeUtc;
                        if (!accessUtc.HasValue || info.LastAccessTimeUtc > accessUtc) accessUtc = info.LastAccessTimeUtc;
                    }
                    catch
                    {
                    }
                }

                foreach (var d in Directory.EnumerateDirectories(current))
                {
                    if (!IsReparsePoint(d)) stack.Push(d);
                }
            }
            catch
            {
            }
        }

        return (bytes, files, hasExec, writeUtc, accessUtc);
    }

    private static bool IsReparsePoint(string path)
    {
        try { return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint); }
        catch { return false; }
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double val = Math.Max(0, bytes);
        var idx = 0;
        while (val >= 1024 && idx < units.Length - 1)
        {
            val /= 1024;
            idx++;
        }

        return $"{val:0.##} {units[idx]}";
    }
}
