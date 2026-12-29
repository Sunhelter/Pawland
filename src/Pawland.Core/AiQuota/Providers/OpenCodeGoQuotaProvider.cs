using System.Net;
using System.Text.Json;
using Pawland.Core.Capsules;
using Pawland.Core.Security;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// OpenCode Go 额度源
/// </summary>
public sealed class OpenCodeGoQuotaProvider : IAiQuotaProvider
{
    public const string UsageApiUrl = "https://opencode.ai/inference/go/v1/usage";

    private static readonly string[] MeterNames = ["rolling", "weekly", "monthly"];

    private const int MaxRemoteErrorLength = 160;

    private readonly ISecretStore _secretStore;
    private readonly HttpClient _httpClient;

    public OpenCodeGoQuotaProvider(ISecretStore secretStore, HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(secretStore);
        ArgumentNullException.ThrowIfNull(httpClient);

        _secretStore = secretStore;
        _httpClient = httpClient;
    }

    public AiQuotaProviderKind Kind => AiQuotaProviderKind.OpenCodeGo;

    public string DisplayName => "OpenCode Go";

    public AiQuotaProviderTransport Transport => AiQuotaProviderTransport.HttpPull;

    public static AiQuotaSnapshot ParseUsage(string? json, DateTimeOffset fetchedAt)
    {
        AiQuotaSnapshot snapshot = AiQuotaText.CreateSnapshot(AiQuotaProviderKind.OpenCodeGo, "OpenCode Go", fetchedAt);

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

    public async Task<AiQuotaSnapshot> FetchAsync(
        AiQuotaFetchContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        DateTimeOffset now = context.Now;
        string accountId = context.AccountId;
        string accountLabel = context.Settings.GetAccountLabel(
            QuotaEntryKey.Create(accountId, AiQuotaProviderKind.OpenCodeGo));
        string secretSlot = SecretSlots.OpenCodeGoApiKeyFor(accountId);

        string? apiKey;
        try
        {
            apiKey = _secretStore.ReadString(secretSlot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Failure(now, "读取 OpenCode Go API Key 失败，请重新保存 API Key 后重试。", accountId, accountLabel);
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return Failure(now, "未配置 OpenCode Go API Key，请在设置中填写后重试。", accountId, accountLabel);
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
            return Failure(now, "请求 OpenCode Go 额度接口超时，请稍后重试。", accountId, accountLabel);
        }
        catch (HttpRequestException)
        {
            return Failure(now, "访问 OpenCode Go 额度接口失败，请检查网络后重试。", accountId, accountLabel);
        }

        using (response)
        {
            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                    return Failure(now, "OpenCode Go API Key 无效或已过期，请重新填写。", accountId, accountLabel);

                case HttpStatusCode.Forbidden:
                    return Failure(
                        now,
                        await DescribeForbiddenAsync(response, cancellationToken).ConfigureAwait(false),
                        accountId,
                        accountLabel);

                case HttpStatusCode.TooManyRequests:
                    return Failure(now, "OpenCode Go 额度接口请求过于频繁，请稍后重试。", accountId, accountLabel);

                default:
                    if (!response.IsSuccessStatusCode)
                    {
                        return Failure(
                            now,
                            $"OpenCode Go 额度接口返回 HTTP {(int)response.StatusCode}，请稍后重试。",
                            accountId,
                            accountLabel);
                    }

                    break;
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            AiQuotaSnapshot parsed = ParseUsage(body, now);
            parsed.AccountId = accountId;
            parsed.AccountLabel = accountLabel;
            return parsed;
        }
    }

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

            string raw = AiQuotaText.TryGetProperty(root, "error", out JsonElement error)
                ? error.ValueKind switch
                {
                    JsonValueKind.Object => AiQuotaText.ReadString(error, "message"),
                    JsonValueKind.String => error.GetString() ?? string.Empty,
                    _ => string.Empty,
                }
                : string.Empty;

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

    private static string MapMeterLabel(string meter) => meter switch
    {
        "rolling" => "滚动 5 小时",
        "weekly" => "每周",
        "monthly" => "每月",
        _ => meter,
    };

    private static AiQuotaSnapshot Failure(
        DateTimeOffset now,
        string message,
        string accountId,
        string accountLabel)
    {
        AiQuotaSnapshot snapshot = AiQuotaSnapshot.CreateFailure(
            AiQuotaProviderKind.OpenCodeGo,
            "OpenCode Go",
            now,
            message,
            accountId);
        snapshot.AccountLabel = accountLabel;
        return snapshot;
    }
}
