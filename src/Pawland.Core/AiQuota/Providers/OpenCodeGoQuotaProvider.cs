using System.Net;
using System.Text.Json;
using Pawland.Core.Capsules;
using Pawland.Core.Security;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// OpenCode Go 额度源（ADR-0007）。走 Console 官方只读接口
/// <c>GET https://opencode.ai/inference/go/v1/usage</c>，用个人 API Key 做 Bearer 认证，
/// 不再依赖浏览器远程调试。
/// </summary>
/// <remarks>
/// <para>接口返回每个限制项的**已用**百分比（<c>percent</c>）与重置时刻（<c>resetsAt</c>）；
/// 快照统一用剩余比例表达，因此写入前换算成 <c>100 - percent</c>。</para>
/// <para>该接口不提供独立的订阅续期信息、套餐档位（Go / Go Plus）与账户余额；
/// 月度额度重置时刻已经落在 <c>monthly</c> 窗口上，不再单独记录续期时间，
/// 其余缺失字段一律留空，不用猜测值填充。</para>
/// </remarks>
public sealed class OpenCodeGoQuotaProvider : IAiQuotaProvider
{
    /// <summary>Go 额度查询端点。</summary>
    public const string UsageApiUrl = "https://opencode.ai/inference/go/v1/usage";

    /// <summary>接口里的三个限制项字段名，顺序即展示顺序。</summary>
    private static readonly string[] MeterNames = ["rolling", "weekly", "monthly"];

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

    /// <inheritdoc />
    public bool RequiresBrowser => false;

    /// <summary>解析额度接口的响应。</summary>
    /// <param name="json">响应正文，可以为 <see langword="null"/>。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <returns>快照；没有任何限制项时返回失败快照，不抛异常。</returns>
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
            return Fail(snapshot, "OpenCode Go 额度接口没有返回内容。");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return Fail(snapshot, "OpenCode Go 额度接口返回的数据不是合法 JSON。");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Fail(snapshot, "OpenCode Go 额度接口返回的数据结构无法识别。");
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

                // 被限流但没给百分比时按「已用满」处理，与接口把 rate-limited 与 100 配对的语义一致。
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

                    // 接口返回的是 ISO 时间戳，不存在页面文案那种精度损失。
                    ResetPrecision = resetsAt is null ? ResetTimePrecision.Unknown : ResetTimePrecision.Second,
                    ResetCountdown = resetsAt is DateTimeOffset at && at > fetchedAt
                        ? AiQuotaText.AlignDown(at - fetchedAt, ResetTimePrecision.Second)
                        : null,
                });
            }

            if (windows.Count == 0)
            {
                return Fail(snapshot, "OpenCode Go 额度接口没有返回滚动 / 每周 / 每月中的任何一项，接口结构可能已变更。");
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
            return Failure(now, "读取 OpenCode Go API Key 失败，请重新保存 Key 后重试。");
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

    /// <summary>把 403 响应翻译成中文原因，优先使用服务端给出的说明。</summary>
    /// <param name="response">403 响应。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    private static async Task<string> DescribeForbiddenAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        string message = ReadErrorMessage(body);

        return message.Length > 0
            ? $"OpenCode Go 拒绝了该 API Key：{message}"
            : "该 API Key 无法读取 Go 额度，请确认它属于有效的 Go 订阅，并有 Usage 读取权限。";
    }

    /// <summary>从错误响应里取服务端说明。</summary>
    /// <param name="body">响应正文。</param>
    /// <returns>错误说明；解析不到时为空串。</returns>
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

            if (AiQuotaText.TryGetProperty(root, "error", out JsonElement error))
            {
                if (error.ValueKind == JsonValueKind.Object)
                {
                    string nested = AiQuotaText.ReadString(error, "message");
                    if (nested.Length > 0)
                    {
                        return nested;
                    }
                }
                else if (error.ValueKind == JsonValueKind.String)
                {
                    return error.GetString() ?? string.Empty;
                }
            }

            return AiQuotaText.ReadString(root, "message");
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    /// <summary>把接口的限制项名映射成中文标签。</summary>
    /// <param name="meter">限制项名。</param>
    private static string MapMeterLabel(string meter) => meter switch
    {
        "rolling" => "滚动 5 小时",
        "weekly" => "每周",
        "monthly" => "每月",
        _ => meter,
    };

    /// <summary>构造失败快照。</summary>
    /// <param name="now">快照时刻。</param>
    /// <param name="message">中文原因。</param>
    private static AiQuotaSnapshot Failure(DateTimeOffset now, string message) => Fail(
        new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.OpenCodeGo,
            DisplayName = "OpenCode Go",
            FetchedAt = now,
        },
        message);

    /// <summary>把快照标记为失败。</summary>
    /// <param name="snapshot">目标快照。</param>
    /// <param name="message">中文原因。</param>
    private static AiQuotaSnapshot Fail(AiQuotaSnapshot snapshot, string message)
    {
        snapshot.Succeeded = false;
        snapshot.ErrorMessage = message;
        snapshot.Windows = [];
        return snapshot;
    }
}
