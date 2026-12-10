using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Pawland.Core.Storage;
using Pawland.Core.Weather;

namespace Pawland.Core.Capsules;

/// <summary>
/// 收起态灵动岛与展开卡片的短文案（ADR-0007）。槽位宽度只有几十像素，这里统一产出最短形态：
/// 温度取整到度、百分比取整到 1%、余额保留必要小数。
/// </summary>
/// <remarks>
/// <para>没有可用数据时统一返回占位符而不是隐藏：胶囊宽度档位是预设的，隐藏槽位会让内容整体位移。</para>
/// <para>未知或采集失败一律不写成 <c>0%</c>：失败展示「未连接」，没有数值展示占位符，
/// 避免把「不知道」误读成「额度用光」。</para>
/// </remarks>
public static class CapsuleSummary
{
    /// <summary>温度缺失时的占位符。</summary>
    public const string TemperaturePlaceholder = "--°";

    /// <summary>百分比缺失时的占位符。</summary>
    public const string PercentPlaceholder = "--%";

    /// <summary>模型用量槽位无数据时的占位符。</summary>
    public const string AiPlaceholder = "--";

    /// <summary>模型用量来源未连接或同步失败时的短提示。</summary>
    public const string AiUnavailable = "未连接";

    /// <summary>将温度格式化为整数加度数符号，形如 <c>24°</c>；无可用数值时返回占位符。</summary>
    public static string FormatTemperature(double? celsius)
    {
        if (celsius is not double value || !double.IsFinite(value))
        {
            return TemperaturePlaceholder;
        }

        double rounded = Math.Round(value, MidpointRounding.AwayFromZero);
        return string.Create(CultureInfo.InvariantCulture, $"{(int)rounded}°");
    }

    /// <summary>将百分比格式化为整数百分比文本，兼用于已用与剩余比例；无可用数值时返回占位符。</summary>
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

    /// <summary>获取天气快照对应的胶囊温度文本，形如 <c>24°</c>；无快照或无温度时返回占位符。</summary>
    public static string FormatWeatherTemperature(WeatherSnapshot? snapshot)
        => FormatTemperature(snapshot?.TemperatureCelsius);

    /// <summary>判断来源是否以余额或积分作为主指标。</summary>
    public static bool IsBalanceProvider(AiQuotaProviderKind kind)
        => kind is AiQuotaProviderKind.WorkBuddy or AiQuotaProviderKind.DeepSeekWeb;

    /// <summary>获取来源的简短展示名，用于卡片标题与提示；未定义来源返回「模型用量」。</summary>
    public static string DisplayNameOf(AiQuotaProviderKind kind)
        => Enum.IsDefined(kind) ? AiQuotaSettingsText.ProviderName(kind) : "模型用量";

    /// <summary>获取圆环中心使用的平台短标识（两个字母以内），形如 <c>G</c>、<c>WB</c>。</summary>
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
    /// 将单个来源的快照压缩为收起态槽位摘要文本：百分比类返回已用比例（与双环弧长、三档语义色同一口径），
    /// 余额类返回金额或积分；无数据时返回占位符，未连接或失败时返回「未连接」。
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
    /// 生成收起态槽位的悬停提示：包含来源名称、数值或失败原因及更新时间，统一不带句末句号；无快照时为空串。
    /// </summary>
    public static string FormatAiTooltip(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return string.Empty;
        }

        string name = string.IsNullOrWhiteSpace(snapshot.DisplayName)
            ? DisplayNameOf(snapshot.Provider)
            : snapshot.DisplayName;

        if (!snapshot.Succeeded && snapshot.Windows.Count == 0)
        {
            string reason = string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
                ? "未连接，请在设置中确认该来源已启用"
                : snapshot.ErrorMessage!.Trim().TrimEnd('。');

            return string.Concat(name, "：", reason);
        }

        string value = FormatAiSlot(snapshot);
        string updated = snapshot.FetchedAt == default
            ? string.Empty
            : string.Create(
                CultureInfo.InvariantCulture,
                $"（{snapshot.FetchedAt.ToLocalTime():HH:mm} 更新）");

        return snapshot.IsStale
            ? string.Concat(name, "：", value, updated, " · 数据已过期")
            : string.Concat(name, "：", value, updated);
    }

    /// <summary>
    /// 把金额格式化成紧凑文本：积分与整数按千分位、货币按必要小数，形如 <c>¥24.5</c>、<c>1,280分</c>；
    /// 金额非有限数时返回占位符。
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

    /// <summary>取第一个带有限数值额度的窗口，余额类来源用它做主指标；没有时返回 <see langword="null"/>。</summary>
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

/// <summary>信息胶囊后台刷新的指数退避计算。</summary>
internal static class BackoffCalculator
{
    private const int MaxExponent = 6;

    /// <summary>计算下一次允许自动刷新的时刻：失败次数越多退避越久，上限为 <paramref name="maxBackoff"/>。</summary>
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
/// 通用原子 JSON 缓存（ADR-0007）：采用与 <see cref="Settings.JsonSettingsStore"/> 相同的
/// 「临时文件 + 原子替换」机制，供天气与模型用量快照复用。
/// </summary>
/// <typeparam name="T">缓存内容类型，必须为引用类型，以便用 <see langword="null"/> 表示无可用缓存。</typeparam>
/// <remarks>
/// <para>读取不抛出异常：文件缺失、内容损坏或被独占占用均返回 <see langword="null"/>，
/// 内容损坏时同时将原文件重命名隔离为 <c>.corrupt</c> 以便排查。</para>
/// <para>写入可能抛出 <see cref="IOException"/> 等磁盘异常，由调用方决定是否降级；
/// 缓存仅用于加速与离线回退，写入失败不应中断主流程。</para>
/// </remarks>
public sealed class JsonFileCache<T>
    where T : class
{
    /// <summary>损坏文件被隔离时追加的后缀。</summary>
    public const string CorruptFileSuffix = ".corrupt";

    private readonly Lock _gate = new();
    private readonly string _filePath;
    private readonly JsonTypeInfo<T> _typeInfo;

    /// <param name="filePath">缓存文件的完整路径，目录在写入时自动创建。</param>
    /// <param name="typeInfo">源生成序列化元数据，例如 <c>CapsulesJsonContext.Default.WeatherSnapshot</c>。</param>
    public JsonFileCache(string filePath, JsonTypeInfo<T> typeInfo)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(typeInfo);

        _filePath = filePath;
        _typeInfo = typeInfo;
    }

    /// <summary>缓存文件完整路径。</summary>
    public string FilePath => _filePath;

    /// <summary>损坏文件隔离后的路径。</summary>
    public string CorruptFilePath => _filePath + CorruptFileSuffix;

    /// <summary>从磁盘读取缓存内容；文件缺失、内容损坏或暂时无法读取时返回 <see langword="null"/>。</summary>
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

    /// <summary>写入缓存，先写临时文件再原子替换目标文件。</summary>
    /// <exception cref="IOException">目录不可写或磁盘写入出错时抛出，由调用方决定是否降级。</exception>
    /// <exception cref="UnauthorizedAccessException">目标目录无写入权限时抛出。</exception>
    public void Save(T value)
    {
        ArgumentNullException.ThrowIfNull(value);

        lock (_gate)
        {
            AtomicFile.WriteJson(_filePath, value, _typeInfo);
        }
    }

    /// <summary>删除缓存文件；成功删除时为 <see langword="true"/>，文件不存在或删除失败时为 <see langword="false"/>。</summary>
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

    /// <summary>将解析失败的文件改名隔离以便排查；隔离失败时不影响返回值。</summary>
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
/// 胶囊快照、位置转换缓存与和风天气月度配额计数的源生成序列化上下文（ADR-0007）。
/// 使用源生成而非反射以降低启动期开销，并确保裁剪或 AOT 发布时读写稳定可靠。
/// </summary>
/// <remarks>
/// 缓存文件与配置文件一致地启用注释跳过与尾随逗号容忍，以兼容人工排查场景；
/// 枚举以字符串形式序列化，便于直接阅读缓存内容。
/// </remarks>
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
