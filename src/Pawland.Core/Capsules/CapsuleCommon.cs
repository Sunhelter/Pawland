using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Pawland.Core.Storage;
using Pawland.Core.Weather;

namespace Pawland.Core.Capsules;

/// <summary>
/// 灵动岛槽位与卡片短文案
/// </summary>
public static class CapsuleSummary
{
    public const string TemperaturePlaceholder = "--°";
    public const string PercentPlaceholder = "--%";
    public const string MetricPlaceholder = "--";
    public const string AiPlaceholder = "--";
    public const string AiUnavailable = "未连接";

    public static string FormatTemperature(double? celsius)
    {
        if (celsius is not double value || !double.IsFinite(value))
        {
            return TemperaturePlaceholder;
        }

        double rounded = Math.Round(value, MidpointRounding.AwayFromZero);
        return string.Create(CultureInfo.InvariantCulture, $"{(int)rounded}°");
    }

    public static string FormatPercent(double? percent)
    {
        if (percent is not double value || !double.IsFinite(value))
        {
            return PercentPlaceholder;
        }

        double clamped = Math.Clamp(value, 0.0, 100.0);
        double rounded = Math.Round(clamped, MidpointRounding.AwayFromZero);
        return string.Create(CultureInfo.InvariantCulture, $"{(int)rounded}%");
    }

    public static string FormatWeatherTemperature(WeatherSnapshot? snapshot)
        => FormatTemperature(snapshot?.TemperatureCelsius);

    /// <summary>
    /// 格式化收起态温度并带摄氏度单位
    /// </summary>
    public static string FormatCapsuleTemperature(WeatherSnapshot? snapshot)
        => string.Concat(FormatTemperature(snapshot?.TemperatureCelsius), "C");

    /// <summary>
    /// 格式化降水概率与降水量短文本
    /// </summary>
    public static string FormatPrecipitation(WeatherSnapshot? snapshot)
    {
        if (snapshot?.PrecipitationProbabilityPercent is double probability && double.IsFinite(probability))
        {
            return FormatPercent(probability);
        }

        if (snapshot?.PrecipitationMillimeters is double amount && double.IsFinite(amount))
        {
            double rounded = Math.Round(amount, 1, MidpointRounding.AwayFromZero);
            return string.Create(CultureInfo.InvariantCulture, $"{rounded:0.#} mm");
        }

        return MetricPlaceholder;
    }

    /// <summary>
    /// 格式化风向与蒲福风级短文本
    /// </summary>
    public static string FormatWind(WeatherSnapshot? snapshot)
    {
        if (snapshot?.WindSpeedKilometersPerHour is not double speed || !double.IsFinite(speed))
        {
            return MetricPlaceholder;
        }

        int level = WindDirection.ToBeaufortScale(speed);
        string direction = WindDirectionLabel(snapshot);
        return direction.Length == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{level} 级")
            : string.Create(CultureInfo.InvariantCulture, $"{direction}风 {level} 级");
    }

    /// <summary>
    /// 格式化相对湿度短文本
    /// </summary>
    public static string FormatHumidity(WeatherSnapshot? snapshot)
        => snapshot?.RelativeHumidityPercent is double humidity && double.IsFinite(humidity)
            ? FormatPercent(humidity)
            : MetricPlaceholder;

    private static string WindDirectionLabel(WeatherSnapshot snapshot)
    {
        // 和风天气的 windDir 自带「风」字，这里统一剥掉后再拼接风级。
        string label = snapshot.WindDirectionText.Trim().TrimEnd('风');
        if (label.Length == 0 && snapshot.WindDirectionDegrees is double degrees)
        {
            label = WindDirection.ToText(degrees);
        }

        return label;
    }

    public static bool IsBalanceProvider(AiQuotaProviderKind kind)
        => kind is AiQuotaProviderKind.WorkBuddy or AiQuotaProviderKind.DeepSeekWeb;

    public static string DisplayNameOf(AiQuotaProviderKind kind)
        => Enum.IsDefined(kind) ? AiQuotaSettingsText.ProviderName(kind) : "模型用量";

    public static string MonogramOf(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => "G",
        AiQuotaProviderKind.WorkBuddy => "WB",
        AiQuotaProviderKind.OpenCodeGo => "OC",
        AiQuotaProviderKind.AntigravityWeb => "AG",
        AiQuotaProviderKind.DeepSeekWeb => "DS",
        AiQuotaProviderKind.StitchWeb => "ST",
        _ => "AI",
    };

    /// <summary>
    /// 压缩来源快照为槽位摘要
    /// </summary>
    public static string FormatAiSlot(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return AiPlaceholder;
        }

        QuotaWindow? amount = FirstAmountWindow(snapshot);
        if (IsBalanceProvider(snapshot.Provider) && amount is QuotaWindow wallet)
        {
            return FormatAmount(wallet.RemainingAmount!.Value, wallet.Unit);
        }

        if (QuotaUsage.UsedPercent(snapshot.TightestRemainingPercent()) is double used)
        {
            return FormatPercent(used);
        }

        if (amount is QuotaWindow fallback)
        {
            return FormatAmount(fallback.RemainingAmount!.Value, fallback.Unit);
        }

        // 窗口为空且同步失败时不显示 0%，避免误判为额度耗尽。
        return snapshot.Succeeded ? AiPlaceholder : AiUnavailable;
    }

    /// <summary>
    /// 压缩来源快照为短周期与周两档摘要
    /// </summary>
    public static IReadOnlyList<CapsuleQuotaTier> FormatQuotaTiers(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return [];
        }

        IReadOnlyList<QuotaWindow> scope = QuotaWindowClassifier.SelectTightestGroup(snapshot.Windows);
        RingWindows windows = QuotaWindowClassifier.SelectRingWindows(scope);
        var tiers = new List<CapsuleQuotaTier>(2);

        AppendTier(tiers, windows.Rolling);
        AppendTier(tiers, windows.Weekly);

        return tiers;
    }

    /// <summary>
    /// 取双环的已用比例，缺失的一环返回 null
    /// </summary>
    public static (double? Outer, double? Inner) RingUsedPercents(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return (null, null);
        }

        IReadOnlyList<QuotaWindow> scope = QuotaWindowClassifier.SelectTightestGroup(snapshot.Windows);
        RingWindows windows = QuotaWindowClassifier.SelectRingWindows(scope);

        return (
            UsedPercentOrNull(windows.Rolling),
            UsedPercentOrNull(windows.Weekly));
    }

    /// <summary>
    /// 生成迷你双环悬停提示文案
    /// </summary>
    public static string FormatQuotaRingTooltip(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return string.Empty;
        }

        string name = SnapshotDisplayName(snapshot);
        if (!snapshot.Succeeded && snapshot.Windows.Count == 0)
        {
            return FormatFailureTooltip(name, snapshot);
        }

        IReadOnlyList<CapsuleQuotaTier> tiers = FormatQuotaTiers(snapshot);
        if (tiers.Count == 0)
        {
            return string.Concat(name, FormatStatusSuffix(snapshot));
        }

        var parts = new StringBuilder(name);
        parts.Append(" · ");

        for (int index = 0; index < tiers.Count; index++)
        {
            if (index > 0)
            {
                parts.Append(" / ");
            }

            parts.Append(tiers[index].Label).Append(' ').Append(tiers[index].Value);
        }

        parts.Append(FormatStatusSuffix(snapshot));
        return parts.ToString();
    }

    /// <summary>
    /// 生成槽位悬停提示文案
    /// </summary>
    public static string FormatAiTooltip(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return string.Empty;
        }

        string name = SnapshotDisplayName(snapshot);
        if (!snapshot.Succeeded && snapshot.Windows.Count == 0)
        {
            return FormatFailureTooltip(name, snapshot);
        }

        string value = FormatAiSlot(snapshot);
        return string.Concat(name, "：", value, FormatStatusSuffix(snapshot));
    }

    /// <summary>
    /// 格式化数额与单位
    /// </summary>
    public static string FormatAmount(double amount, string unit)
    {
        if (!double.IsFinite(amount))
        {
            return AiPlaceholder;
        }

        double rounded = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        string number = rounded == Math.Truncate(rounded)
            ? rounded.ToString("N0", CultureInfo.InvariantCulture)
            : rounded.ToString("0.##", CultureInfo.InvariantCulture);

        return unit switch
        {
            "CNY" or "RMB" => string.Concat("¥", number),
            "USD" => string.Concat("$", number),
            "积分" => string.Concat(number, "分"),
            "" => number,
            _ => string.Concat(number, " ", unit),
        };
    }

    private static string SnapshotDisplayName(AiQuotaSnapshot snapshot)
        => string.IsNullOrWhiteSpace(snapshot.DisplayName)
            ? DisplayNameOf(snapshot.Provider)
            : snapshot.DisplayName;

    private static string FormatFailureTooltip(string name, AiQuotaSnapshot snapshot)
    {
        string reason = string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
            ? "未连接，请在设置中确认该来源已启用"
            : snapshot.ErrorMessage!.Trim().TrimEnd('。');

        return string.Concat(name, "：", reason);
    }

    private static string FormatStatusSuffix(AiQuotaSnapshot snapshot)
    {
        string updated = snapshot.FetchedAt == default
            ? string.Empty
            : string.Create(
                CultureInfo.InvariantCulture,
                $"（{snapshot.FetchedAt.ToLocalTime():HH:mm} 更新）");

        return snapshot.IsStale
            ? string.Concat(updated, " · 数据已过期")
            : updated;
    }

    private static void AppendTier(List<CapsuleQuotaTier> tiers, QuotaWindow? window)
    {
        if (UsedPercentOrNull(window) is not double used)
        {
            return;
        }

        tiers.Add(new CapsuleQuotaTier(CompactLabel(window!), FormatPercent(used), QuotaUsage.FromUsed(used)));
    }

    private static double? UsedPercentOrNull(QuotaWindow? window)
        => window?.RemainingPercent is double percent && double.IsFinite(percent)
            ? Math.Clamp(QuotaUsage.UsedPercent(percent) ?? 0.0, 0.0, 100.0)
            : null;

    // 收起态只给一个短标签，按窗口周期角色取固定用字。
    private static string CompactLabel(QuotaWindow window) => QuotaWindowClassifier.Classify(window) switch
    {
        QuotaWindowRole.Weekly => "周",
        QuotaWindowRole.Monthly => "月",
        _ => "5h",
    };

    private static QuotaWindow? FirstAmountWindow(AiQuotaSnapshot snapshot)
    {
        foreach (QuotaWindow window in snapshot.Windows)
        {
            if (window?.RemainingAmount is double amount && double.IsFinite(amount))
            {
                return window;
            }
        }

        return null;
    }
}

/// <summary>
/// 收起态额度单档摘要
/// </summary>
public readonly record struct CapsuleQuotaTier(string Label, string Value, QuotaUsageTone Tone);

/// <summary>
/// 后台刷新指数退避计算
/// </summary>
internal static class BackoffCalculator
{
    private const int MaxExponent = 6;

    internal static DateTimeOffset ComputeNextAttempt(
        DateTimeOffset lastAttemptAt,
        TimeSpan baseInterval,
        int consecutiveFailures,
        TimeSpan maxBackoff)
    {
        DateTimeOffset next = lastAttemptAt + baseInterval;

        if (consecutiveFailures > 0)
        {
            double factor = Math.Pow(2.0, Math.Min(consecutiveFailures, MaxExponent));
            TimeSpan backoff = TimeSpan.FromTicks((long)Math.Min(baseInterval.Ticks * factor, maxBackoff.Ticks));
            DateTimeOffset retry = lastAttemptAt + backoff;
            if (retry > next)
            {
                next = retry;
            }
        }

        return next;
    }
}

/// <summary>
/// 通用原子 JSON 缓存
/// </summary>
public sealed class JsonFileCache<T>
    where T : class
{
    public const string CorruptFileSuffix = ".corrupt";

    private readonly Lock _gate = new();
    private readonly string _filePath;
    private readonly JsonTypeInfo<T> _typeInfo;

    public JsonFileCache(string filePath, JsonTypeInfo<T> typeInfo)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(typeInfo);

        _filePath = filePath;
        _typeInfo = typeInfo;
    }

    public string FilePath => _filePath;

    public string CorruptFilePath => _filePath + CorruptFileSuffix;

    /// <summary>
    /// 读取缓存内容
    /// </summary>
    public T? Load()
    {
        lock (_gate)
        {
            if (!File.Exists(_filePath))
            {
                return null;
            }

            try
            {
                // 允许删除共享，避免写入方替换文件时互相阻塞。
                using var stream = new FileStream(
                    _filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read | FileShare.Delete);

                T? value = JsonSerializer.Deserialize(stream, _typeInfo);
                if (value is not null)
                {
                    return value;
                }
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                // 内容损坏时隔离原文件后按无缓存处理。
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 文件被占用或权限不足时暂不隔离，保持原文件。
                return null;
            }

            Quarantine();
            return null;
        }
    }

    /// <summary>
    /// 原子写入缓存文件
    /// </summary>
    public void Save(T value)
    {
        ArgumentNullException.ThrowIfNull(value);

        lock (_gate)
        {
            AtomicFile.WriteJson(_filePath, value, _typeInfo);
        }
    }

    public bool Delete()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_filePath))
                {
                    return false;
                }

                File.Delete(_filePath);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    private void Quarantine()
    {
        try
        {
            File.Move(_filePath, CorruptFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 文件被其他进程占用时保持原样。
        }
    }
}

/// <summary>
/// 胶囊与缓存序列化上下文
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    UseStringEnumConverter = true,
    WriteIndented = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(WeatherSnapshot))]
[JsonSerializable(typeof(AiQuotaSnapshot))]
[JsonSerializable(typeof(AiQuotaCacheState))]
[JsonSerializable(typeof(WeatherLocationMapState))]
public sealed partial class CapsulesJsonContext : JsonSerializerContext
{
}
