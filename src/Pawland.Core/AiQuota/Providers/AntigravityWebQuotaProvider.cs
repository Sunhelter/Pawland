using System.Globalization;
using System.Text.Json;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// Antigravity Web 额度源（ADR-0008）：只保留 <c>GetUserQuotaSummary</c> 响应的纯函数解析与协议常量。
/// </summary>
/// <remarks>
/// <para>数据由篡改猴脚本在浏览器内请求后台接口后推来，应用不再持 Cookie、不连浏览器、不发任何外部请求。
/// 请求形式由 2026-12-02 与真实页面联调确认：<c>POST</c> 空 body，
/// <c>Content-Type: application/json+protobuf</c>，带 <c>x-goog-api-key</c>、
/// <c>x-user-agent: grpc-web-javascript/0.1</c>、<c>Origin: https://antigravity.google.com</c>
/// 与 <c>Authorization: SAPISIDHASH &lt;ts&gt;_&lt;sha1(ts + " " + SAPISID + " " + origin)&gt;</c>；
/// 摘要由脚本在其扩展环境里现算，宿主只保留这些常量作为协议事实的单一出处。</para>
/// <para>接口响应不含套餐名与账号，<c>PlanName</c> 与账号栏留空，不猜。</para>
/// </remarks>
public sealed class AntigravityWebQuotaProvider : IAiQuotaProvider
{
    /// <summary>额度页面地址，引导用户回浏览器登录时使用。</summary>
    public const string RemotePageUrl = "https://antigravity.google.com/remote";

    public const string QuotaApiUrl =
        "https://aicode.clients6.google.com/$rpc/google.gca.aicode.v1alpha.JetskiRemoteAgentProxyService/GetUserQuotaSummary";

    /// <summary>站点源，参与 <c>SAPISIDHASH</c> 计算并作为 <c>Origin</c> 发送。</summary>
    public const string SiteOrigin = "https://antigravity.google.com";

    /// <summary>页面内置的公开 API Key（非用户凭据），接口要求随请求带上。</summary>
    public const string ApiKey = "AIzaSyCUicsvglkMf8CM2MPlGjopIcIxu3VJEDU";

    /// <summary>页面使用的 <c>x-user-agent</c>，接口按此识别调用方。</summary>
    public const string ApiUserAgent = "grpc-web-javascript/0.1";

    /// <summary>多账号下的身份索引，单账号为 0。</summary>
    public const int AuthUserIndex = 0;

    /// <inheritdoc />
    public AiQuotaProviderKind Kind => AiQuotaProviderKind.AntigravityWeb;

    /// <inheritdoc />
    public string DisplayName => "Antigravity";

    /// <returns>快照；结构不符或没有任何额度行时返回失败快照。</returns>
    public static AiQuotaSnapshot ParseQuotaSummary(string? json, DateTimeOffset fetchedAt)
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AntigravityWeb,
            DisplayName = "Antigravity",
            FetchedAt = fetchedAt,
        };

        if (string.IsNullOrWhiteSpace(json))
        {
            return Fail(snapshot, "Antigravity 额度接口没有返回内容，请稍后重试。");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return Fail(snapshot, "Antigravity 额度接口返回的数据不是合法 JSON，接口结构可能已变更。");
        }

        using (document)
        {
            if (!TryFindGroups(document.RootElement, out JsonElement groups))
            {
                return Fail(snapshot, "Antigravity 额度接口返回的数据结构无法识别，接口结构可能已变更。");
            }

            var windows = new List<QuotaWindow>();

            foreach (JsonElement group in groups.EnumerateArray())
            {
                if (group.ValueKind != JsonValueKind.Array || group.GetArrayLength() < 2)
                {
                    continue;
                }

                string groupName = group[1].ValueKind == JsonValueKind.String
                    ? group[1].GetString() ?? string.Empty
                    : string.Empty;

                if (group[0].ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                AppendWindows(group[0], groupName, windows, fetchedAt);
            }

            if (windows.Count == 0)
            {
                return Fail(snapshot, "Antigravity 额度接口没有返回可用的额度行。");
            }

            snapshot.Windows = windows;
            return snapshot;
        }
    }

    /// <summary>把一组的额度行转成窗口。</summary>
    private static void AppendWindows(
        JsonElement entries,
        string groupName,
        List<QuotaWindow> windows,
        DateTimeOffset fetchedAt)
    {
        foreach (JsonElement entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Array || entry.GetArrayLength() < 4)
            {
                continue;
            }

            string label = entry[1].ValueKind == JsonValueKind.String
                ? entry[1].GetString() ?? string.Empty
                : string.Empty;

            // 第 4 项是剩余比例（0–1）：0.914 → 剩 91.4%。缺值时跳过，不补 0。
            if (label.Length == 0
                || entry[3].ValueKind != JsonValueKind.Number
                || !entry[3].TryGetDouble(out double ratio)
                || !double.IsFinite(ratio))
            {
                continue;
            }

            var window = new QuotaWindow
            {
                Group = groupName.Length > 0 ? groupName : null,
                Label = label,
                RemainingPercent = Math.Clamp(ratio, 0.0, 1.0) * 100.0,
            };

            // 第 6 项是重置时刻（Unix 秒字符串数组），第 7 项是说明文案；缺重置信息时留空。
            if (entry.GetArrayLength() >= 6
                && entry[5].ValueKind == JsonValueKind.Array
                && TryReadEpoch(entry[5], out DateTimeOffset resetsAt))
            {
                window.ResetsAt = resetsAt;
                window.ResetPrecision = ResetTimePrecision.Second;

                TimeSpan countdown = resetsAt - fetchedAt;
                window.ResetCountdown = countdown > TimeSpan.Zero
                    ? AiQuotaText.AlignDown(countdown, ResetTimePrecision.Second)
                    : null;
            }

            windows.Add(window);
        }
    }

    /// <summary>读取 Unix 秒时刻（数组首项，字符串或数字）。</summary>
    /// <param name="container">包含时刻的数组。</param>
    /// <param name="value">解析出的时刻。</param>
    /// <returns>解析成功时为 <see langword="true"/>。</returns>
    private static bool TryReadEpoch(JsonElement container, out DateTimeOffset value)
    {
        value = default;

        if (container.GetArrayLength() == 0)
        {
            return false;
        }

        JsonElement first = container[0];
        string? raw = first.ValueKind switch
        {
            JsonValueKind.String => first.GetString(),
            JsonValueKind.Number => first.GetRawText(),
            _ => null,
        };

        if (!long.TryParse(
                raw,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out long epoch)
            || epoch <= 0)
        {
            return false;
        }

        try
        {
            value = DateTimeOffset.FromUnixTimeSeconds(epoch);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    /// <summary>在响应里定位分组数组。</summary>
    /// <returns>找到时为 <see langword="true"/>。</returns>
    /// <remarks>联调得到的形态是 <c>[[[null, [groups...], "说明"]]]</c>：逐层取首项，兼容多包一层的情况。</remarks>
    private static bool TryFindGroups(JsonElement root, out JsonElement groups)
    {
        groups = default;
        JsonElement current = root;

        for (int depth = 0; depth < 4; depth++)
        {
            if (current.ValueKind != JsonValueKind.Array || current.GetArrayLength() == 0)
            {
                return false;
            }

            if (current.GetArrayLength() >= 2
                && current[0].ValueKind == JsonValueKind.Null
                && current[1].ValueKind == JsonValueKind.Array)
            {
                groups = current[1];
                return true;
            }

            current = current[0];
        }

        return false;
    }

    /// <summary>把快照标记为失败。</summary>
    private static AiQuotaSnapshot Fail(AiQuotaSnapshot snapshot, string message)
    {
        snapshot.Succeeded = false;
        snapshot.ErrorMessage = message;
        snapshot.Windows = [];
        return snapshot;
    }
}
