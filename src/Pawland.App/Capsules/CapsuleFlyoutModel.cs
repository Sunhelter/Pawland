using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Pawland.Core.Capsules;

namespace Pawland.App.Capsules;

/// <summary>
/// 展开卡片的数据模型（ADR-0007）。每次刷新整体重建来源列表：快照本来就是「整轮替换」的语义，
/// 界面一次性重绘比逐项增量更不容易出现半新半旧的状态。
/// </summary>
internal sealed class CapsuleFlyoutModel : INotifyPropertyChanged
{
    private bool _weatherVisible;
    private string _weatherGlyph = CapsuleSummary.UnknownGlyph;
    private string _weatherTemperature = CapsuleSummary.TemperaturePlaceholder;
    private string _weatherCondition = string.Empty;
    private string _weatherCity = string.Empty;
    private string _weatherRange = string.Empty;
    private string _weatherDetail = string.Empty;
    private string _weatherStatus = string.Empty;
    private bool _weatherStatusVisible;
    private bool _aiQuotaVisible;
    private IReadOnlyList<QuotaRingModel> _rings = [];
    private IReadOnlyList<QuotaBalanceModel> _balances = [];
    private bool _sourcesEmptyVisible;
    private bool _sourcesLoadingVisible;
    private bool _emptyStateVisible;
    private string _updatedText = string.Empty;
    private bool _isRefreshing;
    private string _refreshButtonText = "刷新";
    private bool _refreshEnabled = true;

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>是否展示天气卡片。</summary>
    public bool WeatherVisible
    {
        get => _weatherVisible;
        private set => SetProperty(ref _weatherVisible, value);
    }

    /// <summary>天气符号。</summary>
    public string WeatherGlyph
    {
        get => _weatherGlyph;
        private set => SetProperty(ref _weatherGlyph, value);
    }

    /// <summary>当前温度，形如 <c>24°</c>。</summary>
    public string WeatherTemperature
    {
        get => _weatherTemperature;
        private set => SetProperty(ref _weatherTemperature, value);
    }

    /// <summary>天气描述，优先使用数据源原文。</summary>
    public string WeatherCondition
    {
        get => _weatherCondition;
        private set => SetProperty(ref _weatherCondition, value);
    }

    /// <summary>城市名。</summary>
    public string WeatherCity
    {
        get => _weatherCity;
        private set => SetProperty(ref _weatherCity, value);
    }

    /// <summary>今日高低温概览。</summary>
    public string WeatherRange
    {
        get => _weatherRange;
        private set => SetProperty(ref _weatherRange, value);
    }

    /// <summary>降水与风力概览。</summary>
    public string WeatherDetail
    {
        get => _weatherDetail;
        private set => SetProperty(ref _weatherDetail, value);
    }

    /// <summary>过期或失败时的提示，含上次更新时间。</summary>
    public string WeatherStatus
    {
        get => _weatherStatus;
        private set => SetProperty(ref _weatherStatus, value);
    }

    /// <summary>是否展示天气提示。</summary>
    public bool WeatherStatusVisible
    {
        get => _weatherStatusVisible;
        private set => SetProperty(ref _weatherStatusVisible, value);
    }

    /// <summary>是否展示 AI 额度区域。</summary>
    public bool AiQuotaVisible
    {
        get => _aiQuotaVisible;
        private set => SetProperty(ref _aiQuotaVisible, value);
    }

    /// <summary>额度百分比类来源的双环卡片。</summary>
    public IReadOnlyList<QuotaRingModel> Rings
    {
        get => _rings;
        private set => SetProperty(ref _rings, value);
    }

    /// <summary>余额 / 积分类来源的紧凑卡片。</summary>
    public IReadOnlyList<QuotaBalanceModel> Balances
    {
        get => _balances;
        private set => SetProperty(ref _balances, value);
    }

    /// <summary>额度胶囊开启但没有任何已启用来源时展示的引导。</summary>
    public bool SourcesEmptyVisible
    {
        get => _sourcesEmptyVisible;
        private set => SetProperty(ref _sourcesEmptyVisible, value);
    }

    /// <summary>来源已配置但首轮采集尚未返回时的占位提示。</summary>
    public bool SourcesLoadingVisible
    {
        get => _sourcesLoadingVisible;
        private set => SetProperty(ref _sourcesLoadingVisible, value);
    }

    /// <summary>两个胶囊都关闭时展示空态。</summary>
    public bool EmptyStateVisible
    {
        get => _emptyStateVisible;
        private set => SetProperty(ref _emptyStateVisible, value);
    }

    /// <summary>最近一次数据更新时间，形如 <c>更新于 14:05</c>；没有任何数据时为空串。</summary>
    public string UpdatedText
    {
        get => _updatedText;
        private set => SetProperty(ref _updatedText, value);
    }

    /// <summary>是否有刷新在进行。</summary>
    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set => SetProperty(ref _isRefreshing, value);
    }

    /// <summary>刷新按钮文案。</summary>
    public string RefreshButtonText
    {
        get => _refreshButtonText;
        private set => SetProperty(ref _refreshButtonText, value);
    }

    /// <summary>刷新按钮是否可用，刷新期间禁用避免重复触发。</summary>
    public bool RefreshEnabled
    {
        get => _refreshEnabled;
        private set => SetProperty(ref _refreshEnabled, value);
    }

    /// <summary>按最新快照重算全部展示字段。</summary>
    /// <param name="weather">天气快照，可以为 <see langword="null"/>。</param>
    /// <param name="snapshots">已启用来源的额度快照。</param>
    /// <param name="weatherEnabled">天气胶囊是否开启。</param>
    /// <param name="quotaEnabled">AI 额度胶囊是否开启。</param>
    /// <param name="aiSourcesConfigured">配置里是否至少开启了一个额度来源。</param>
    /// <param name="now">当前时刻，用于把重置时刻换算成倒计时。</param>
    public void Update(
        WeatherSnapshot? weather,
        IReadOnlyList<AiQuotaSnapshot> snapshots,
        bool weatherEnabled,
        bool quotaEnabled,
        bool aiSourcesConfigured,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        WeatherVisible = weatherEnabled;
        AiQuotaVisible = quotaEnabled;
        EmptyStateVisible = !weatherEnabled && !quotaEnabled;

        UpdateWeather(weather);

        var rings = new List<QuotaRingModel>(3);
        var balances = new List<QuotaBalanceModel>(2);

        foreach (AiQuotaSnapshot snapshot in snapshots)
        {
            if (snapshot is null)
            {
                continue;
            }

            if (CapsuleSummary.IsBalanceProvider(snapshot.Provider))
            {
                balances.Add(BuildBalance(snapshot));
            }
            else
            {
                rings.Add(BuildRing(snapshot, now));
            }
        }

        Rings = rings;
        Balances = balances;

        // 区分「没配来源」与「配了但首轮还没回来」：前者引导去设置，后者说明正在采集。
        int sourceCount = rings.Count + balances.Count;
        SourcesEmptyVisible = quotaEnabled && !aiSourcesConfigured;
        SourcesLoadingVisible = quotaEnabled && aiSourcesConfigured && sourceCount == 0;
        UpdatedText = BuildUpdatedText(weather, snapshots);
    }

    /// <summary>同步刷新按钮状态。</summary>
    /// <param name="refreshing">是否正在刷新。</param>
    public void SetRefreshing(bool refreshing)
    {
        IsRefreshing = refreshing;
        RefreshEnabled = !refreshing;
        RefreshButtonText = refreshing ? "刷新中…" : "刷新";
    }

    private void UpdateWeather(WeatherSnapshot? weather)
    {
        if (weather is null)
        {
            WeatherGlyph = CapsuleSummary.UnknownGlyph;
            WeatherTemperature = CapsuleSummary.TemperaturePlaceholder;
            WeatherCondition = "正在获取天气…";
            WeatherCity = string.Empty;
            WeatherRange = string.Empty;
            WeatherDetail = string.Empty;
            WeatherStatus = string.Empty;
            WeatherStatusVisible = false;
            return;
        }

        WeatherGlyph = CapsuleSummary.WeatherGlyph(weather.Condition);
        WeatherTemperature = CapsuleSummary.FormatWeatherTemperature(weather);
        WeatherCondition = weather.ConditionText;
        WeatherCity = string.IsNullOrWhiteSpace(weather.CityName) ? "当前位置" : weather.CityName;
        WeatherRange = BuildRange(weather);
        WeatherDetail = BuildDetail(weather);

        string status = BuildWeatherStatus(weather);
        WeatherStatus = status;
        WeatherStatusVisible = status.Length > 0;
    }

    /// <summary>今日高低温：只有一端的来源只展示那一段，不补猜测值。</summary>
    /// <param name="weather">天气快照。</param>
    private static string BuildRange(WeatherSnapshot weather)
    {
        bool hasHigh = weather.TodayHighCelsius.HasValue;
        bool hasLow = weather.TodayLowCelsius.HasValue;

        if (hasHigh && hasLow)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"今日 {CapsuleSummary.FormatTemperature(weather.TodayHighCelsius)} / {CapsuleSummary.FormatTemperature(weather.TodayLowCelsius)}");
        }

        if (hasHigh)
        {
            return $"今日最高 {CapsuleSummary.FormatTemperature(weather.TodayHighCelsius)}";
        }

        return hasLow ? $"今日最低 {CapsuleSummary.FormatTemperature(weather.TodayLowCelsius)}" : string.Empty;
    }

    /// <summary>降水与风力：有概率优先用概率，没有再退回降水量。</summary>
    /// <param name="weather">天气快照。</param>
    private static string BuildDetail(WeatherSnapshot weather)
    {
        var parts = new List<string>(2);

        if (weather.PrecipitationProbabilityPercent is double probability)
        {
            parts.Add($"降水 {CapsuleSummary.FormatPercent(probability)}");
        }
        else if (weather.PrecipitationMillimeters is double millimeters)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"降水 {millimeters:0.#} 毫米"));
        }

        if (weather.WindSpeedKilometersPerHour is double speed)
        {
            string direction = string.IsNullOrWhiteSpace(weather.WindDirectionText)
                ? string.Empty
                : weather.WindDirectionText + "风";

            parts.Add(string.IsNullOrEmpty(direction)
                ? string.Create(CultureInfo.InvariantCulture, $"风速 {speed:0.#} km/h")
                : string.Create(CultureInfo.InvariantCulture, $"{direction} {speed:0.#} km/h"));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>过期与失败提示：两者都带上「上次更新时间」，不让用户误以为是刚拉到的新数据。</summary>
    /// <param name="weather">天气快照。</param>
    private static string BuildWeatherStatus(WeatherSnapshot weather)
    {
        string time = FormatTime(weather.FetchedAt);
        bool hasError = !string.IsNullOrWhiteSpace(weather.ErrorMessage);

        if (hasError)
        {
            return weather.IsStale
                ? $"{weather.ErrorMessage}（显示 {time} 的数据）"
                : weather.ErrorMessage!;
        }

        return weather.IsStale ? $"显示 {time} 的缓存数据" : string.Empty;
    }

    /// <summary>构造双环卡片：优先在剩余最紧的分组内挑 5 小时与每周窗口。</summary>
    /// <param name="snapshot">来源快照。</param>
    /// <param name="now">当前时刻。</param>
    private static QuotaRingModel BuildRing(AiQuotaSnapshot snapshot, DateTimeOffset now)
    {
        string title = string.IsNullOrWhiteSpace(snapshot.DisplayName)
            ? CapsuleSummary.DisplayNameOf(snapshot.Provider)
            : snapshot.DisplayName;

        QuotaWindow? tightest = null;
        foreach (QuotaWindow window in snapshot.Windows)
        {
            if (window?.RemainingPercent is double percent
                && double.IsFinite(percent)
                && (tightest is null || percent < tightest.RemainingPercent!.Value))
            {
                tightest = window;
            }
        }

        // Antigravity 会把不同模型组各给一对窗口：展示最紧的那组，避免拿满额组掩盖告急组。
        IReadOnlyList<QuotaWindow> scope = SelectTightestGroup(snapshot.Windows, tightest);
        RingWindows rings = QuotaWindowClassifier.SelectRingWindows(scope);

        string group = tightest?.Group ?? rings.Rolling?.Group ?? rings.Weekly?.Group ?? string.Empty;

        return new QuotaRingModel
        {
            Provider = snapshot.Provider,
            Title = title,
            Monogram = CapsuleSummary.MonogramOf(snapshot.Provider),
            GroupLabel = group,
            HasGroupLabel = group.Length > 0,
            HasOuter = rings.Rolling?.RemainingPercent is double,
            OuterPercent = rings.Rolling?.RemainingPercent ?? 0.0,
            HasInner = rings.Weekly?.RemainingPercent is double,
            InnerPercent = rings.Weekly?.RemainingPercent ?? 0.0,
            ValueText = CapsuleSummary.FormatAiSlot(snapshot),
            OuterLabel = rings.Rolling?.Label ?? string.Empty,
            InnerLabel = rings.Weekly?.Label ?? string.Empty,
            Countdown = tightest is null ? string.Empty : QuotaResetFormatter.FormatCountdown(tightest, now),
            Status = BuildSourceStatus(snapshot),
        };
    }

    /// <summary>余额类卡片：主指标取第一个数值窗口，其余窗口压成一行元信息。</summary>
    /// <param name="snapshot">来源快照。</param>
    private static QuotaBalanceModel BuildBalance(AiQuotaSnapshot snapshot)
    {
        string title = string.IsNullOrWhiteSpace(snapshot.DisplayName)
            ? CapsuleSummary.DisplayNameOf(snapshot.Provider)
            : snapshot.DisplayName;

        QuotaWindow? primary = null;
        foreach (QuotaWindow window in snapshot.Windows)
        {
            if (window?.RemainingAmount is double amount && double.IsFinite(amount))
            {
                primary = window;
                break;
            }
        }

        var parts = new List<string>(2);
        foreach (QuotaWindow window in snapshot.Windows)
        {
            if (ReferenceEquals(window, primary) || window?.RemainingAmount is not double amount)
            {
                continue;
            }

            if (parts.Count == 2)
            {
                break;
            }

            parts.Add(string.Concat(
                string.IsNullOrWhiteSpace(window.Label) ? "用量" : window.Label,
                " ",
                CapsuleSummary.FormatAmount(amount, window.Unit)));
        }

        return new QuotaBalanceModel
        {
            Provider = snapshot.Provider,
            Title = title,
            Monogram = CapsuleSummary.MonogramOf(snapshot.Provider),
            PrimaryValue = primary is null
                ? CapsuleSummary.AiPlaceholder
                : CapsuleSummary.FormatAmount(primary.RemainingAmount!.Value, primary.Unit),
            PrimaryLabel = primary?.Label ?? "账户余额",
            Detail = string.Join(" · ", parts),
            Status = BuildSourceStatus(snapshot),
        };
    }

    /// <summary>取剩余最紧的分组内的窗口；来源没有分组时返回全部窗口。</summary>
    /// <param name="windows">来源的全部窗口。</param>
    /// <param name="tightest">剩余最紧的窗口。</param>
    private static IReadOnlyList<QuotaWindow> SelectTightestGroup(
        IReadOnlyList<QuotaWindow> windows,
        QuotaWindow? tightest)
    {
        if (tightest?.Group is not string group || group.Length == 0)
        {
            return windows;
        }

        var scope = new List<QuotaWindow>(windows.Count);
        foreach (QuotaWindow window in windows)
        {
            if (window is not null && string.Equals(window.Group, group, StringComparison.Ordinal))
            {
                scope.Add(window);
            }
        }

        return scope.Count == 0 ? windows : scope;
    }

    private static string BuildSourceStatus(AiQuotaSnapshot snapshot)
    {
        if (!snapshot.Succeeded)
        {
            return string.IsNullOrWhiteSpace(snapshot.ErrorMessage) ? "采集失败，请稍后重试。" : snapshot.ErrorMessage!;
        }

        return snapshot.IsStale ? $"显示 {FormatTime(snapshot.FetchedAt)} 的缓存数据" : string.Empty;
    }

    /// <summary>取最新一份数据的更新时间；没有任何数据时返回空串。</summary>
    /// <param name="weather">天气快照。</param>
    /// <param name="snapshots">额度快照。</param>
    private static string BuildUpdatedText(WeatherSnapshot? weather, IReadOnlyList<AiQuotaSnapshot> snapshots)
    {
        DateTimeOffset? latest = weather?.FetchedAt;

        foreach (AiQuotaSnapshot snapshot in snapshots)
        {
            if (snapshot is not null && (latest is null || snapshot.FetchedAt > latest.Value))
            {
                latest = snapshot.FetchedAt;
            }
        }

        return latest is DateTimeOffset at && at != default
            ? $"更新于 {FormatTime(at)}"
            : string.Empty;
    }

    private static string FormatTime(DateTimeOffset at)
        => at == default ? "--:--" : at.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture);

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private void SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        OnPropertyChanged(propertyName);
    }
}

/// <summary>双环卡片的展示数据（额度百分比类来源）。</summary>
internal sealed class QuotaRingModel
{
    /// <summary>来源标识，供无障碍与提示使用。</summary>
    public AiQuotaProviderKind Provider { get; init; }

    /// <summary>来源名称。</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>环心的平台短标识。</summary>
    public string Monogram { get; init; } = string.Empty;

    /// <summary>模型分组标题（Antigravity 这类多组来源才有）。</summary>
    public string GroupLabel { get; init; } = string.Empty;

    /// <summary>是否有分组标题。</summary>
    public bool HasGroupLabel { get; init; }

    /// <summary>是否有外环（5 小时 / 滚动窗口）。</summary>
    public bool HasOuter { get; init; }

    /// <summary>外环剩余百分比（0 到 100）。</summary>
    public double OuterPercent { get; init; }

    /// <summary>是否有内环（每周窗口）。</summary>
    public bool HasInner { get; init; }

    /// <summary>内环剩余百分比（0 到 100）。</summary>
    public double InnerPercent { get; init; }

    /// <summary>最紧窗口的剩余值文本，形如 <c>28%</c>。</summary>
    public string ValueText { get; init; } = CapsuleSummary.PercentPlaceholder;

    /// <summary>外环窗口原文标签。</summary>
    public string OuterLabel { get; init; } = string.Empty;

    /// <summary>内环窗口原文标签。</summary>
    public string InnerLabel { get; init; } = string.Empty;

    /// <summary>按精度格式化的重置倒计时。</summary>
    public string Countdown { get; init; } = string.Empty;

    /// <summary>是否有倒计时可展示。</summary>
    public bool HasCountdown => Countdown.Length > 0;

    /// <summary>失败或过期提示。</summary>
    public string Status { get; init; } = string.Empty;

    /// <summary>是否展示提示。</summary>
    public bool HasStatus => Status.Length > 0;
}

/// <summary>余额 / 积分类卡片的展示数据。</summary>
internal sealed class QuotaBalanceModel
{
    /// <summary>来源标识。</summary>
    public AiQuotaProviderKind Provider { get; init; }

    /// <summary>来源名称。</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>平台短标识。</summary>
    public string Monogram { get; init; } = string.Empty;

    /// <summary>主指标数值文本，形如 <c>¥24.5</c> 或 <c>1,280分</c>。</summary>
    public string PrimaryValue { get; init; } = CapsuleSummary.AiPlaceholder;

    /// <summary>主指标的窗口标签，例如「账户余额」。</summary>
    public string PrimaryLabel { get; init; } = string.Empty;

    /// <summary>其余窗口的一行摘要，例如时段用量。</summary>
    public string Detail { get; init; } = string.Empty;

    /// <summary>是否有摘要行。</summary>
    public bool HasDetail => Detail.Length > 0;

    /// <summary>失败或过期提示。</summary>
    public string Status { get; init; } = string.Empty;

    /// <summary>是否展示提示。</summary>
    public bool HasStatus => Status.Length > 0;
}
