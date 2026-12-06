using System.Net;
using System.Text.Json;
using Pawland.Core.Capsules;
using Pawland.Core.Security;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// OpenCode Go 额度源（ADR-0007、ADR-0008）：通过 Console 官方只读接口
/// <c>GET https://opencode.ai/inference/go/v1/usage</c>，使用个人 API Key 进行 Bearer 认证。
/// </summary>
/// <remarks>
/// <para>接口返回每个限制项的<b>已用</b>百分比（<c>percent</c>）与重置时刻（<c>resetsAt</c>）；
/// 快照统一以剩余比例表达，写入前换算为 <c>100 - percent</c>。</para>
/// <para>接口不提供独立的订阅续期时间、套餐档位或账户余额；月度重置时刻记录于
/// <c>monthly</c> 窗口，其余缺失字段保持为空，不做推断。</para>
/// </remarks>
public sealed class OpenCodeGoQuotaProvider : IAiQuotaProvider
{
    /// <summary>OpenCode Go 官方用量查询接口地址。</summary>
    public const string UsageApiUrl = "https://opencode.ai/inference/go/v1/usage";

    /// <summary>接口返回的限制项字段名，顺序即展示顺序。</summary>
    private static readonly string[] MeterNames = ["rolling", "weekly", "monthly"];

    private const int MaxRemoteErrorLength = 160;

    private readonly ISecretStore _secretStore;
    private readonly HttpClient _httpClient;

    /// <summary>构造 OpenCode Go 额度源。</summary>
    /// <param name="secretStore">凭据存储，API Key 取自 <see cref="SecretSlots.OpenCodeGoApiKey"/>。</param>
    /// <param name="httpClient">注入的 HTTP 客户端，本类不负责释放。</param>
    public OpenCodeGoQuotaProvider(ISecretStore secretStore, HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(secretStore);
        ArgumentNullException.ThrowIfNull(httpClient);

        _secretStore = secretStore;
        _httpClient = httpClient;
    }

    /// <inheritdoc />
    public AiQuotaProviderKind Kind => AiQuotaProviderKind.OpenCodeGo;

    /// <inheritdoc />
    public string DisplayName => "OpenCode Go";

    /// <summary>由应用主动发起 HTTP 请求的来源：使用个人 API Key 直连，无需浏览器（ADR-0008）。</summary>
    public AiQuotaProviderTransport Transport => AiQuotaProviderTransport.HttpPull;

    /// <summary>解析 OpenCode Go 用量接口 JSON 响应。</summary>
    /// <param name="json">响应正文，可以为 <see langword="null"/>。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <returns>额度快照；无任何限制项时返回失败快照，不抛出异常。</returns>
    public static AiQuotaSnapshot ParseUsage(string? json, DateTimeOffset fetchedAt)
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.OpenCodeGo,
            DisplayName = "OpenCode Go",
            FetchedAt = fetchedAt,
        };

        if (string.IsNullOrWhiteSpace(json))
        {
            return snapshot.AsFailure("OpenCode Go 额度接口未返回内容。");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return snapshot.AsFailure("OpenCode Go 额度接口返回的内容无法解析。");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return snapshot.AsFailure("OpenCode Go 额度接口返回的数据结构无法识别。");
            }

            JsonElement usage = root;
            if (AiQuotaText.TryGetProperty(root, "usage", out JsonElement usageElement)
                && usageElement.ValueKind == JsonValueKind.Object)
            {
                usage = usageElement;
            }

            var windows = new List<QuotaWindow>(MeterNames.Length);

            foreach (string meter in MeterNames)
            {
                if (!AiQuotaText.TryGetProperty(usage, meter, out JsonElement meterElement)
                    || meterElement.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                double? usedPercent = AiQuotaText.ReadNumber(meterElement, "percent");
                string status = AiQuotaText.ReadString(meterElement, "status");

                // 被限流且未返回百分比时按「已用满」处理。
                if (usedPercent is null
                    && string.Equals(status, "rate-limited", StringComparison.OrdinalIgnoreCase))
                {
                    usedPercent = 100.0;
                }

                if (usedPercent is not double usedValue || !double.IsFinite(usedValue))
                {
                    continue;
                }

                DateTimeOffset? resetsAt = AiQuotaText.ReadTimestamp(meterElement, "resetsAt", "resets_at");

                windows.Add(new QuotaWindow
                {
                    Label = MapMeterLabel(meter),
                    RemainingPercent = 100.0 - Math.Clamp(usedValue, 0.0, 100.0),
                    ResetsAt = resetsAt,

                    // 接口直接返回 ISO 时间戳，精度为秒。
                    ResetPrecision = resetsAt is null ? ResetTimePrecision.Unknown : ResetTimePrecision.Second,
                    ResetCountdown = resetsAt is DateTimeOffset at && at > fetchedAt
                        ? AiQuotaText.AlignDown(at - fetchedAt, ResetTimePrecision.Second)
                        : null,
                });
            }

            if (windows.Count == 0)
            {
                return snapshot.AsFailure("OpenCode Go 额度接口未返回滚动、每周或每月中的任何一项，接口结构可能已变更。");
            }

            snapshot.Windows = windows;
            return snapshot;
        }
    }

    /// <inheritdoc />
    public async Task<AiQuotaSnapshot> FetchAsync(
        AiQuotaFetchContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        DateTimeOffset now = context.Now;

        string? apiKey;
        try
        {
            apiKey = _secretStore.ReadString(SecretSlots.OpenCodeGoApiKey);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Failure(now, "读取 OpenCode Go API Key 失败，请重新保存 API Key 后重试。");
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return Failure(now, "未配置 OpenCode Go API Key，请在设置中填写后重试。");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, UsageApiUrl);
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Failure(now, "请求 OpenCode Go 额度接口超时，请稍后重试。");
        }
        catch (HttpRequestException)
        {
            return Failure(now, "访问 OpenCode Go 额度接口失败，请检查网络后重试。");
        }

        using (response)
        {
            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                    return Failure(now, "OpenCode Go API Key 无效或已过期，请重新填写。");

                case HttpStatusCode.Forbidden:
                    return Failure(now, await DescribeForbiddenAsync(response, cancellationToken).ConfigureAwait(false));

                case HttpStatusCode.TooManyRequests:
                    return Failure(now, "OpenCode Go 额度接口请求过于频繁，请稍后重试。");

                default:
                    if (!response.IsSuccessStatusCode)
                    {
                        return Failure(
                            now,
                            $"OpenCode Go 额度接口返回 HTTP {(int)response.StatusCode}，请稍后重试。");
                    }

                    break;
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParseUsage(body, now);
        }
    }

    /// <summary>将 403 响应翻译为中文原因，优先附带清洗后的服务端说明。</summary>
    private static async Task<string> DescribeForbiddenAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        string message = ReadErrorMessage(body);

        return message.Length > 0
            ? $"OpenCode Go 拒绝了该 API Key：{message}"
            : "该 API Key 无法读取 OpenCode Go 额度，请确认其对应有效的 Go 订阅且具备 Usage 读取权限。";
    }

    /// <summary>从错误响应中提取并清洗服务端说明（移除控制字符并限长）。</summary>
    /// <returns>清洗后的错误说明；无法解析时为空串。</returns>
    private static string ReadErrorMessage(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return string.Empty;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return string.Empty;
            }

            string raw = string.Empty;

            if (AiQuotaText.TryGetProperty(root, "error", out JsonElement error))
            {
                if (error.ValueKind == JsonValueKind.Object)
                {
                    string nested = AiQuotaText.ReadString(error, "message");
                    if (nested.Length > 0)
                    {
                        raw = nested;
                    }
                }
                else if (error.ValueKind == JsonValueKind.String)
                {
                    raw = error.GetString() ?? string.Empty;
                }
            }

            if (raw.Length == 0)
            {
                raw = AiQuotaText.ReadString(root, "message");
            }

            return SanitizeRemoteMessage(raw);
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    /// <summary>过滤远端错误消息中的控制字符并截断超长文本。</summary>
    private static string SanitizeRemoteMessage(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return string.Empty;
        }

        Span<char> buffer = stackalloc char[Math.Min(message.Length, MaxRemoteErrorLength)];
        int written = 0;

        foreach (char ch in message.Trim())
        {
            if (char.IsControl(ch))
            {
                continue;
            }

            buffer[written++] = ch;
            if (written == MaxRemoteErrorLength)
            {
                break;
            }
        }

        return new string(buffer[..written]);
    }

    /// <summary>将接口限制项标识映射为中文标签。</summary>
    private static string MapMeterLabel(string meter) => meter switch
    {
        "rolling" => "滚动 5 小时",
        "weekly" => "每周",
        "monthly" => "每月",
        _ => meter,
    };

    /// <summary>构造失败快照。</summary>
    private static AiQuotaSnapshot Failure(DateTimeOffset now, string message)
        => AiQuotaSnapshot.CreateFailure(AiQuotaProviderKind.OpenCodeGo, "OpenCode Go", now, message);
}
