using System.Globalization;
using System.Text.Json;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// Gemini API 结算赠金与本月费用来源
/// </summary>
public sealed class AiStudioBillingWebQuotaProvider : IAiQuotaProvider
{
    public const string UsagePageUrl = "https://aistudio.google.com/billing";
    public const string AvailableBalanceLabel = "可用余额";
    public const string ExpiringSoonLabel = "7 天内过期余额";
    public const string OtherCreditsLabel = "其他赠金";
    public const string MonthlySpendLabel = "本月费用";

    private const string PrepayBucketName = "充值余额";
    private const double PrepayResidualTolerance = 0.005;
    private static readonly TimeSpan ExpiringHorizon = TimeSpan.FromDays(7);
    private static readonly string[] PrepayExpiryFormats =
    [
        "MMM d, yyyy",
        "MMMM d, yyyy",
        "MMM dd, yyyy",
        "MMMM dd, yyyy",
        "yyyy-MM-dd",
        "yyyy年M月d日",
    ];

    private const int NameIndex = 0;
    private const int TotalMoneyIndex = 2;
    private const int UsedMoneyIndex = 3;
    private const int AvailMoneyIndex = 4;
    private const int ScopesIndex = 6;
    private const int ExpireTimestampIndex = 8;

    private const int EligibleScopeId = 1;
    private const double NanosPerUnit = 1_000_000_000.0;

    private const string ExpiredMessage = "Gemini API 网页登录已失效，请在浏览器中重新登录 aistudio.google.com 后重新同步。";
    private const string ParseErrorMessage = "Gemini API 额度接口返回的内容无法解析，接口结构可能已变更。";
    private const string StructureErrorMessage = "Gemini API 额度接口返回的数据结构无法识别，接口结构可能已变更。";
    private const string EmptyDataMessage = "Gemini API 额度接口未返回可用的赠金或费用数据。";

    public AiQuotaProviderKind Kind => AiQuotaProviderKind.AiStudioBillingWeb;

    public string DisplayName => "Gemini API";

    /// <summary>
    /// 解析 BatchGetCredits 与可选 GetSdui 响应为赠金和本月费用快照
    /// </summary>
    public static AiQuotaSnapshot ParseBillingResponse(
        string? creditsJson,
        string? costSduiJson,
        DateTimeOffset fetchedAt)
        => ParseBillingResponse(creditsJson, costSduiJson, prepayJson: null, fetchedAt);

    /// <summary>
    /// 解析 BatchGetCredits、可选 GetSdui 与可选充值余额响应为完整结算快照
    /// </summary>
    public static AiQuotaSnapshot ParseBillingResponse(
        string? creditsJson,
        string? costSduiJson,
        string? prepayJson,
        DateTimeOffset fetchedAt)
    {
        AiQuotaSnapshot snapshot = AiQuotaText.CreateSnapshot(AiQuotaProviderKind.AiStudioBillingWeb, "Gemini API", fetchedAt);
        var windows = new List<QuotaWindow>(4);
        var eligibleBuckets = new List<CreditBucket>();
        var otherBuckets = new List<CreditBucket>();

        if (!string.IsNullOrWhiteSpace(creditsJson))
        {
            string trimmed = GeminiWebQuotaProvider.StripAntiHijackPrefix(creditsJson);
            if (trimmed.Length > 0)
            {
                if (trimmed[0] == '<')
                {
                    return snapshot.AsFailure(ExpiredMessage);
                }

                JsonDocument document;
                try
                {
                    document = JsonDocument.Parse(trimmed);
                }
                catch (JsonException)
                {
                    return snapshot.AsFailure(
                        WizBatchExecuteParser.LooksLikeLoginPage(trimmed) ? ExpiredMessage : ParseErrorMessage);
                }

                using (document)
                {
                    if (document.RootElement.ValueKind != JsonValueKind.Array)
                    {
                        return snapshot.AsFailure(StructureErrorMessage);
                    }

                    CollectCreditBuckets(document.RootElement, fetchedAt, eligibleBuckets, otherBuckets);
                }
            }
        }

        List<CreditBucket> prepayBuckets = ParsePrepayBuckets(
            prepayJson,
            fetchedAt,
            out bool hasZeroPrepayFallback,
            out string zeroPrepayUnit);
        eligibleBuckets.AddRange(prepayBuckets);

        AppendAvailableWindows(eligibleBuckets, fetchedAt, windows);
        AppendOtherCreditsWindow(otherBuckets, fetchedAt, windows);

        if (TryParseMonthlySpend(costSduiJson, out QuotaWindow? spendWindow) && spendWindow is not null)
        {
            windows.Add(spendWindow);
        }

        if (windows.Count == 0 && hasZeroPrepayFallback)
        {
            windows.Add(new QuotaWindow
            {
                Label = AvailableBalanceLabel,
                RemainingAmount = 0.0,
                TotalAmount = 0.0,
                Unit = zeroPrepayUnit,
            });
        }

        if (windows.Count == 0)
        {
            return snapshot.AsFailure(EmptyDataMessage);
        }

        snapshot.Windows = windows;
        return snapshot;
    }

    private static void CollectCreditBuckets(
        JsonElement root,
        DateTimeOffset fetchedAt,
        List<CreditBucket> eligibleBuckets,
        List<CreditBucket> otherBuckets)
    {
        if (root.GetArrayLength() == 0 || root[0].ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement item in root[0].EnumerateArray())
        {
            if (TryParseCreditBucket(item, out CreditBucket bucket)
                && (bucket.ExpiresAt is null || bucket.ExpiresAt > fetchedAt))
            {
                if (bucket.IsEligible)
                {
                    eligibleBuckets.Add(bucket);
                }
                else
                {
                    otherBuckets.Add(bucket);
                }
            }
        }
    }

    private static void AppendAvailableWindows(
        List<CreditBucket> buckets,
        DateTimeOffset fetchedAt,
        List<QuotaWindow> windows)
    {
        List<CreditBucket> sameCurrency = FilterPrimaryCurrency(buckets, out string primaryUnit);
        if (sameCurrency.Count == 0)
        {
            return;
        }

        CreditBucketMetrics metrics = CreditBucketSummary.Aggregate(sameCurrency, fetchedAt, ExpiringHorizon);
        if (!metrics.HasBuckets)
        {
            return;
        }

        if (metrics.ExpiringRemaining > 0.0)
        {
            double? expiringTotal = metrics.ExpiringTotal > 0.0
                ? Math.Max(metrics.ExpiringTotal, metrics.ExpiringRemaining)
                : null;
            double? expiringUsed = metrics.ExpiringTotal > 0.0
                ? Math.Max(0.0, metrics.ExpiringTotal - metrics.ExpiringRemaining)
                : null;
            double? expiringPercent = expiringTotal is double total && total > 0.0
                ? Math.Clamp(metrics.ExpiringRemaining / total * 100.0, 0.0, 100.0)
                : null;

            windows.Add(new QuotaWindow
            {
                Label = ExpiringSoonLabel,
                RemainingAmount = metrics.ExpiringRemaining,
                UsedAmount = expiringUsed,
                TotalAmount = expiringTotal,
                RemainingPercent = expiringPercent,
                Unit = primaryUnit,
                ResetsAt = metrics.ExpiringNearestExpiry,
                ResetPrecision = metrics.ExpiringNearestExpiry.HasValue ? ResetTimePrecision.Day : ResetTimePrecision.Unknown,
            });
        }

        windows.Add(new QuotaWindow
        {
            Label = AvailableBalanceLabel,
            RemainingAmount = metrics.TotalRemaining,
            UsedAmount = metrics.TotalUsed,
            TotalAmount = metrics.TotalCapacity > 0.0 ? metrics.TotalCapacity : null,
            RemainingPercent = metrics.RemainingPercent,
            Unit = primaryUnit,
            ResetsAt = metrics.NearestExpiry,
            ResetPrecision = metrics.NearestExpiry.HasValue ? ResetTimePrecision.Day : ResetTimePrecision.Unknown,
        });
    }

    private static void AppendOtherCreditsWindow(
        List<CreditBucket> buckets,
        DateTimeOffset fetchedAt,
        List<QuotaWindow> windows)
    {
        List<CreditBucket> sameCurrency = FilterPrimaryCurrency(buckets, out string primaryUnit);
        if (sameCurrency.Count == 0)
        {
            return;
        }

        CreditBucketMetrics metrics = CreditBucketSummary.Aggregate(sameCurrency, fetchedAt, expiringWindow: null);
        if (!metrics.HasBuckets)
        {
            return;
        }

        windows.Add(new QuotaWindow
        {
            Label = OtherCreditsLabel,
            RemainingAmount = metrics.TotalRemaining,
            UsedAmount = metrics.TotalUsed,
            TotalAmount = metrics.TotalCapacity > 0.0 ? metrics.TotalCapacity : null,
            RemainingPercent = metrics.RemainingPercent,
            Unit = primaryUnit,
            ResetsAt = metrics.NearestExpiry,
            ResetPrecision = metrics.NearestExpiry.HasValue ? ResetTimePrecision.Day : ResetTimePrecision.Unknown,
        });
    }

    private static List<CreditBucket> FilterPrimaryCurrency(List<CreditBucket> buckets, out string primaryUnit)
    {
        primaryUnit = string.Empty;
        if (buckets.Count == 0)
        {
            return [];
        }

        string unit = string.Empty;
        foreach (CreditBucket bucket in buckets)
        {
            if (!string.IsNullOrWhiteSpace(bucket.Unit))
            {
                unit = bucket.Unit;
                break;
            }
        }

        primaryUnit = unit;
        return unit.Length == 0
            ? buckets
            : [.. buckets.Where(bucket => string.Equals(bucket.Unit, unit, StringComparison.Ordinal))];
    }

    private static bool TryParseCreditBucket(JsonElement item, out CreditBucket bucket)
    {
        bucket = default;

        if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() <= AvailMoneyIndex)
        {
            return false;
        }

        string name = item[NameIndex].ValueKind == JsonValueKind.String
            ? item[NameIndex].GetString() ?? string.Empty
            : string.Empty;

        bool hasTotal = TryParseMoney(item[TotalMoneyIndex], out string totalUnit, out double totalValue);
        bool hasUsed = TryParseMoney(item[UsedMoneyIndex], out string usedUnit, out double usedValue);
        bool hasAvail = TryParseMoney(item[AvailMoneyIndex], out string availUnit, out double availValue);

        string unit = FirstNonEmpty(availUnit, totalUnit, usedUnit);
        if (unit.Length == 0 || (!hasAvail && !hasTotal))
        {
            return false;
        }

        double total = hasTotal ? totalValue : 0.0;
        double used = hasUsed ? usedValue : 0.0;
        double avail = hasAvail ? availValue : Math.Max(0.0, total - used);

        if (!hasUsed && hasTotal)
        {
            used = Math.Max(0.0, total - avail);
        }

        if (!double.IsFinite(avail) || avail < 0.0
            || !double.IsFinite(used) || used < 0.0
            || !double.IsFinite(total) || total < 0.0)
        {
            return false;
        }

        bool isEligible = item.GetArrayLength() > ScopesIndex && HasEligibleScope(item[ScopesIndex]);
        DateTimeOffset? expiresAt = item.GetArrayLength() > ExpireTimestampIndex
            ? ParseTimestamp(item[ExpireTimestampIndex])
            : null;

        bucket = new CreditBucket(name, avail, used, total, unit, expiresAt, isEligible);
        return true;
    }

    private static bool TryParseMoney(JsonElement element, out string unitSymbol, out double value)
    {
        unitSymbol = string.Empty;
        value = 0.0;

        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() == 0)
        {
            return false;
        }

        if (element[0].ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string code = (element[0].GetString() ?? string.Empty).Trim();
        if (code.Length == 0)
        {
            return false;
        }

        unitSymbol = MapCurrencySymbol(code);
        long units = element.GetArrayLength() > 1 ? ReadInt64OrZero(element[1]) : 0;
        long nanos = element.GetArrayLength() > 2 ? ReadInt64OrZero(element[2]) : 0;

        double combined = units + (nanos / NanosPerUnit);
        if (!double.IsFinite(combined))
        {
            return false;
        }

        value = combined;
        return true;
    }

    private static DateTimeOffset? ParseTimestamp(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() == 0)
        {
            return null;
        }

        if (ReadInt64(element[0]) is not long seconds || seconds <= 0)
        {
            return null;
        }

        long nanos = element.GetArrayLength() > 1 ? ReadInt64OrZero(element[1]) : 0;

        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(seconds).AddTicks(nanos / 100);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static bool HasEligibleScope(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (JsonElement item in element.EnumerateArray())
        {
            if (ReadInt64(item) == EligibleScopeId)
            {
                return true;
            }
        }

        return false;
    }

    private static List<CreditBucket> ParsePrepayBuckets(
        string? prepayJson,
        DateTimeOffset fetchedAt,
        out bool hasZeroPrepayFallback,
        out string zeroPrepayUnit)
    {
        hasZeroPrepayFallback = false;
        zeroPrepayUnit = string.Empty;

        if (string.IsNullOrWhiteSpace(prepayJson))
        {
            return [];
        }

        string trimmed = GeminiWebQuotaProvider.StripAntiHijackPrefix(prepayJson);
        if (trimmed.Length == 0 || trimmed[0] == '<')
        {
            return [];
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(trimmed);
        }
        catch (JsonException)
        {
            return [];
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            SduiMoney? headlineMoney = TryParsePrepayHeadline(root);
            List<PrepayLot> lots = ParsePrepayLots(root, fetchedAt);

            if (lots.Count > 0)
            {
                return ReconcilePrepayLots(lots, headlineMoney);
            }

            if (headlineMoney is SduiMoney headline)
            {
                if (headline.Amount > 0.0)
                {
                    return
                    [
                        new CreditBucket(
                            PrepayBucketName,
                            headline.Amount,
                            0.0,
                            headline.Amount,
                            headline.Symbol,
                            ExpiresAt: null,
                            IsEligible: true),
                    ];
                }

                hasZeroPrepayFallback = true;
                zeroPrepayUnit = headline.Symbol;
            }

            return [];
        }
    }

    private static SduiMoney? TryParsePrepayHeadline(JsonElement root)
    {
        if (AiQuotaText.TryGetProperty(root, "headline", out JsonElement headlineEl)
            && headlineEl.ValueKind == JsonValueKind.String)
        {
            string? rawHeadline = headlineEl.GetString();
            if (!string.IsNullOrWhiteSpace(rawHeadline)
                && TryParseCurrencyString(rawHeadline, out SduiMoney parsedHeadline)
                && double.IsFinite(parsedHeadline.Amount)
                && parsedHeadline.Amount >= 0.0)
            {
                return parsedHeadline;
            }
        }

        if (AiQuotaText.TryGetProperty(root, "amount", out JsonElement amountEl)
            && amountEl.ValueKind == JsonValueKind.Number
            && amountEl.TryGetDouble(out double amount)
            && double.IsFinite(amount)
            && amount >= 0.0)
        {
            string currency = AiQuotaText.ReadString(root, "currency");
            if (currency.Length > 0)
            {
                return new SduiMoney(MapCurrencySymbol(currency), amount);
            }
        }

        return null;
    }

    private static List<PrepayLot> ParsePrepayLots(JsonElement root, DateTimeOffset fetchedAt)
    {
        if (!AiQuotaText.TryGetProperty(root, "lots", out JsonElement lotsEl)
            || lotsEl.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var lots = new List<PrepayLot>();
        foreach (JsonElement lotEl in lotsEl.EnumerateArray())
        {
            if (lotEl.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string rawAmount = AiQuotaText.ReadString(lotEl, "amount");
            if (rawAmount.Length == 0
                || !TryParseCurrencyString(rawAmount, out SduiMoney lotMoney)
                || !double.IsFinite(lotMoney.Amount)
                || lotMoney.Amount < 0.0)
            {
                continue;
            }

            string rawExpires = AiQuotaText.ReadString(lotEl, "expires");
            DateTimeOffset? expiresAt = TryParsePrepayExpiry(rawExpires, fetchedAt.Offset, out DateTimeOffset parsedExpiry)
                ? parsedExpiry
                : null;

            if (expiresAt is DateTimeOffset expiry && expiry <= fetchedAt)
            {
                continue;
            }

            lots.Add(new PrepayLot(lotMoney.Symbol, lotMoney.Amount, expiresAt));
        }

        return lots;
    }

    private static List<CreditBucket> ReconcilePrepayLots(List<PrepayLot> lots, SduiMoney? headlineMoney)
    {
        if (headlineMoney is not SduiMoney headline
            || !lots.Any(lot => string.Equals(lot.Symbol, headline.Symbol, StringComparison.Ordinal)))
        {
            return
            [
                .. lots.Select(lot => new CreditBucket(
                    PrepayBucketName,
                    lot.Amount,
                    0.0,
                    lot.Amount,
                    lot.Symbol,
                    lot.ExpiresAt,
                    IsEligible: true)),
            ];
        }

        List<PrepayLot> matchingLots = [.. lots.Where(lot => string.Equals(lot.Symbol, headline.Symbol, StringComparison.Ordinal))];
        double lotsSum = matchingLots.Sum(lot => lot.Amount);
        var buckets = new List<CreditBucket>(matchingLots.Count + 1);

        if (headline.Amount < lotsSum)
        {
            double toConsume = lotsSum - headline.Amount;
            foreach (PrepayLot lot in matchingLots.OrderBy(lot => lot.ExpiresAt ?? DateTimeOffset.MaxValue))
            {
                double consumed = Math.Min(lot.Amount, toConsume);
                double remaining = Math.Max(0.0, lot.Amount - consumed);
                double used = Math.Max(0.0, lot.Amount - remaining);
                toConsume = Math.Max(0.0, toConsume - consumed);

                buckets.Add(new CreditBucket(
                    PrepayBucketName,
                    remaining,
                    used,
                    lot.Amount,
                    lot.Symbol,
                    lot.ExpiresAt,
                    IsEligible: true));
            }
        }
        else
        {
            foreach (PrepayLot lot in matchingLots)
            {
                buckets.Add(new CreditBucket(
                    PrepayBucketName,
                    lot.Amount,
                    0.0,
                    lot.Amount,
                    lot.Symbol,
                    lot.ExpiresAt,
                    IsEligible: true));
            }

            double diff = headline.Amount - lotsSum;
            if (diff > PrepayResidualTolerance)
            {
                buckets.Add(new CreditBucket(
                    PrepayBucketName,
                    diff,
                    0.0,
                    diff,
                    headline.Symbol,
                    ExpiresAt: null,
                    IsEligible: true));
            }
        }

        return buckets;
    }

    private static bool TryParsePrepayExpiry(string? raw, TimeSpan offset, out DateTimeOffset expiresAt)
    {
        expiresAt = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string trimmed = raw.Trim();
        if (!DateTime.TryParseExact(
                trimmed,
                PrepayExpiryFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces,
                out DateTime date))
        {
            return false;
        }

        expiresAt = new DateTimeOffset(date.Year, date.Month, date.Day, 23, 59, 59, offset);
        return true;
    }

    private static bool TryParseMonthlySpend(string? costSduiJson, out QuotaWindow? window)
    {
        window = null;

        if (string.IsNullOrWhiteSpace(costSduiJson))
        {
            return false;
        }

        string trimmed = GeminiWebQuotaProvider.StripAntiHijackPrefix(costSduiJson);
        if (trimmed.Length == 0 || trimmed[0] == '<')
        {
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(trimmed);
        }
        catch (JsonException)
        {
            return false;
        }

        using (document)
        {
            var tokens = new List<string>();
            CollectStrings(document.RootElement, tokens, depth: 0);

            SduiMoney? cost = null;
            SduiMoney? savings = null;
            SduiMoney? total = null;

            for (int index = 0; index < tokens.Count; index++)
            {
                SduiLabelKind kind = ClassifySduiLabel(tokens[index]);
                if (kind == SduiLabelKind.None)
                {
                    continue;
                }

                if (!TryFindAdjacentAmount(tokens, index + 1, out SduiMoney amount))
                {
                    continue;
                }

                switch (kind)
                {
                    case SduiLabelKind.Cost:
                        cost ??= amount;
                        break;
                    case SduiLabelKind.Savings:
                        savings ??= amount;
                        break;
                    case SduiLabelKind.Total:
                        total ??= amount;
                        break;
                    default:
                        break;
                }
            }

            if (total is not SduiMoney totalMoney)
            {
                return false;
            }

            string detail = FormatSpendDetail(cost, savings);
            window = new QuotaWindow
            {
                Label = MonthlySpendLabel,
                UsedAmount = Math.Max(0.0, totalMoney.Amount),
                Unit = totalMoney.Symbol,
                ResetInText = detail,
            };

            return true;
        }
    }

    private static string FormatSpendDetail(SduiMoney? cost, SduiMoney? savings)
    {
        if (cost is SduiMoney costMoney && savings is SduiMoney savingsMoney)
        {
            return string.Concat(
                "账面 ",
                CapsuleSummary.FormatAmount(Math.Max(0.0, costMoney.Amount), costMoney.Symbol),
                " · 抵扣 ",
                CapsuleSummary.FormatAmount(Math.Abs(savingsMoney.Amount), savingsMoney.Symbol));
        }

        if (cost is SduiMoney onlyCost)
        {
            return string.Concat(
                "账面 ",
                CapsuleSummary.FormatAmount(Math.Max(0.0, onlyCost.Amount), onlyCost.Symbol));
        }

        if (savings is SduiMoney onlySavings)
        {
            return string.Concat(
                "抵扣 ",
                CapsuleSummary.FormatAmount(Math.Abs(onlySavings.Amount), onlySavings.Symbol));
        }

        return string.Empty;
    }

    private static void CollectStrings(JsonElement element, List<string> tokens, int depth)
    {
        if (depth > 32)
        {
            return;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                string? value = element.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    tokens.Add(value.Trim());
                }

                break;

            case JsonValueKind.Array:
                foreach (JsonElement child in element.EnumerateArray())
                {
                    CollectStrings(child, tokens, depth + 1);
                }

                break;

            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    CollectStrings(property.Value, tokens, depth + 1);
                }

                break;
        }
    }

    private static bool TryFindAdjacentAmount(List<string> tokens, int startIndex, out SduiMoney amount)
    {
        amount = default;
        int end = Math.Min(startIndex + 4, tokens.Count);

        for (int index = startIndex; index < end; index++)
        {
            if (ClassifySduiLabel(tokens[index]) != SduiLabelKind.None)
            {
                return false;
            }

            if (TryParseCurrencyString(tokens[index], out amount))
            {
                return true;
            }
        }

        return false;
    }

    private static SduiLabelKind ClassifySduiLabel(string raw)
    {
        string normalized = raw.Trim().TrimEnd(':', '：', ' ');
        if (string.Equals(normalized, "费用", StringComparison.Ordinal)
            || string.Equals(normalized, "Cost", StringComparison.OrdinalIgnoreCase))
        {
            return SduiLabelKind.Cost;
        }

        if (string.Equals(normalized, "节省的费用", StringComparison.Ordinal)
            || string.Equals(normalized, "Savings", StringComparison.OrdinalIgnoreCase))
        {
            return SduiLabelKind.Savings;
        }

        if (string.Equals(normalized, "总费用", StringComparison.Ordinal)
            || string.Equals(normalized, "Total", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "Total cost", StringComparison.OrdinalIgnoreCase))
        {
            return SduiLabelKind.Total;
        }

        return SduiLabelKind.None;
    }

    private static bool TryParseCurrencyString(string raw, out SduiMoney money)
    {
        money = default;
        ReadOnlySpan<char> span = raw.AsSpan().Trim();
        if (span.IsEmpty)
        {
            return false;
        }

        bool negative = false;
        if (span[0] is '-' or '−')
        {
            negative = true;
            span = span[1..].TrimStart();
        }
        else if (span[0] == '+')
        {
            span = span[1..].TrimStart();
        }

        if (span.IsEmpty)
        {
            return false;
        }

        string symbol;
        ReadOnlySpan<char> numberSpan;

        if (span.StartsWith("US$", StringComparison.OrdinalIgnoreCase))
        {
            symbol = "$";
            numberSpan = span[3..];
        }
        else if (span.StartsWith("CN¥", StringComparison.OrdinalIgnoreCase)
            || span.StartsWith("CN￥", StringComparison.OrdinalIgnoreCase))
        {
            symbol = "¥";
            numberSpan = span[3..];
        }
        else if (span[0] is '$' or '¥' or '￥' or '€' or '£')
        {
            symbol = span[0] == '￥' ? "¥" : span[0].ToString();
            numberSpan = span[1..];
        }
        else if (span.Length >= 4
            && char.IsAsciiLetter(span[0])
            && char.IsAsciiLetter(span[1])
            && char.IsAsciiLetter(span[2])
            && !char.IsAsciiLetter(span[3]))
        {
            symbol = MapCurrencySymbol(span[..3].ToString());
            numberSpan = span[3..];
        }
        else
        {
            return false;
        }

        numberSpan = numberSpan.Trim();
        if (!numberSpan.IsEmpty && numberSpan[0] is '-' or '−')
        {
            negative = true;
            numberSpan = numberSpan[1..].TrimStart();
        }

        if (numberSpan.IsEmpty)
        {
            return false;
        }

        if (!double.TryParse(
                numberSpan,
                NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
                CultureInfo.InvariantCulture,
                out double parsed)
            || !double.IsFinite(parsed))
        {
            return false;
        }

        money = new SduiMoney(symbol, negative ? -parsed : parsed);
        return true;
    }

    private static string MapCurrencySymbol(string code) => code.ToUpperInvariant() switch
    {
        "USD" => "$",
        "CNY" => "¥",
        "EUR" => "€",
        "GBP" => "£",
        _ => code,
    };

    private static string FirstNonEmpty(string first, string second, string third)
    {
        if (first.Length > 0)
        {
            return first;
        }

        return second.Length > 0 ? second : third;
    }

    private static long ReadInt64OrZero(JsonElement element) => ReadInt64(element) ?? 0;

    private static long? ReadInt64(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out long number))
        {
            return number;
        }

        if (element.ValueKind == JsonValueKind.String
            && long.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
        {
            return parsed;
        }

        return null;
    }

    private enum SduiLabelKind
    {
        None = 0,
        Cost = 1,
        Savings = 2,
        Total = 3,
    }

    private readonly record struct PrepayLot(string Symbol, double Amount, DateTimeOffset? ExpiresAt);

    private readonly record struct SduiMoney(string Symbol, double Amount);
}
