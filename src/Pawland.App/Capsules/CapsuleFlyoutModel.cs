using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Pawland.App.Shell;
using Pawland.Core.Capsules;
using WeatherKind = Pawland.Core.Capsules.WeatherCondition;

namespace Pawland.App.Capsules;

/// <summary>
/// 展开卡片模型
/// </summary>
internal sealed class CapsuleFlyoutModel : INotifyPropertyChanged
{
    private bool _weatherVisible;
    private Geometry _weatherIcon = WeatherIcons.For(WeatherKind.Unknown);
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

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool WeatherVisible
    {
        get => _weatherVisible;
        private set => SetProperty(ref _weatherVisible, value);
    }

    public Geometry WeatherIcon
    {
        get => _weatherIcon;
        private set => SetProperty(ref _weatherIcon, value);
    }

    public string WeatherTemperature
    {
        get => _weatherTemperature;
        private set => SetProperty(ref _weatherTemperature, value);
    }

    public string WeatherCondition
    {
        get => _weatherCondition;
        private set => SetProperty(ref _weatherCondition, value);
    }

    public string WeatherCity
    {
        get => _weatherCity;
        private set => SetProperty(ref _weatherCity, value);
    }

    public string WeatherRange
    {
        get => _weatherRange;
        private set => SetProperty(ref _weatherRange, value);
    }

    public string WeatherDetail
    {
        get => _weatherDetail;
        private set => SetProperty(ref _weatherDetail, value);
    }

    public string WeatherStatus
    {
        get => _weatherStatus;
        private set => SetProperty(ref _weatherStatus, value);
    }

    public bool WeatherStatusVisible
    {
        get => _weatherStatusVisible;
        private set => SetProperty(ref _weatherStatusVisible, value);
    }

    public bool AiQuotaVisible
    {
        get => _aiQuotaVisible;
        private set => SetProperty(ref _aiQuotaVisible, value);
    }

    public IReadOnlyList<QuotaRingModel> Rings
    {
        get => _rings;
        private set => SetProperty(ref _rings, value);
    }

    public IReadOnlyList<QuotaBalanceModel> Balances
    {
        get => _balances;
        private set => SetProperty(ref _balances, value);
    }

    public bool SourcesEmptyVisible
    {
        get => _sourcesEmptyVisible;
        private set => SetProperty(ref _sourcesEmptyVisible, value);
    }

    public bool SourcesLoadingVisible
    {
        get => _sourcesLoadingVisible;
        private set => SetProperty(ref _sourcesLoadingVisible, value);
    }

    public bool EmptyStateVisible
    {
        get => _emptyStateVisible;
        private set => SetProperty(ref _emptyStateVisible, value);
    }

    public string UpdatedText
    {
        get => _updatedText;
        private set => SetProperty(ref _updatedText, value);
    }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set => SetProperty(ref _isRefreshing, value);
    }

    public string RefreshButtonText
    {
        get => _refreshButtonText;
        private set => SetProperty(ref _refreshButtonText, value);
    }

    public bool RefreshEnabled
    {
        get => _refreshEnabled;
        private set => SetProperty(ref _refreshEnabled, value);
    }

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

        // 没配来源引导去设置，配了未回来说明正在采集。
        SourcesEmptyVisible = quotaEnabled && !aiSourcesConfigured;
        SourcesLoadingVisible = quotaEnabled && aiSourcesConfigured && rings.Count + balances.Count == 0;
        UpdatedText = BuildUpdatedText(weather, snapshots);
    }

    /// <summary>
    /// 同步刷新按钮状态
    /// </summary>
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
            WeatherIcon = WeatherIcons.For(WeatherKind.Unknown);
            WeatherTemperature = CapsuleSummary.TemperaturePlaceholder;
            WeatherCondition = "正在获取天气…";
            WeatherCity = string.Empty;
            WeatherRange = string.Empty;
            WeatherDetail = string.Empty;
            WeatherStatus = string.Empty;
            WeatherStatusVisible = false;
            return;
        }

        WeatherIcon = WeatherIcons.For(weather.Condition);
        WeatherTemperature = CapsuleSummary.FormatWeatherTemperature(weather);
        WeatherCondition = weather.ConditionText;
        WeatherCity = string.IsNullOrWhiteSpace(weather.CityName) ? "当前位置" : weather.CityName;
        WeatherRange = BuildRange(weather);
        WeatherDetail = BuildDetail(weather);

        string status = StatusText(weather.FetchedAt, weather.IsStale, weather.ErrorMessage);
        WeatherStatus = status;
        WeatherStatusVisible = status.Length > 0;
    }

    // 只有一端就只展示那一段。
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

    // 有概率用概率，否则用降水量。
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

    // 优先在最紧分组内挑滚动与每周窗口。
    private static QuotaRingModel BuildRing(AiQuotaSnapshot snapshot, DateTimeOffset now)
    {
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

        // 展示最紧的一组，避免满额组掩盖告急组。
        IReadOnlyList<QuotaWindow> scope = SelectTightestGroup(snapshot.Windows, tightest);
        RingWindows rings = QuotaWindowClassifier.SelectRingWindows(scope);

        return new QuotaRingModel
        {
            Provider = snapshot.Provider,
            Title = TitleOf(snapshot),
            Monogram = CapsuleSummary.MonogramOf(snapshot.Provider),
            // 外环滚动窗口，内环每周窗口。
            HasOuter = rings.Rolling?.RemainingPercent is double,
            OuterPercent = QuotaUsage.FillPercent(rings.Rolling?.RemainingPercent),
            HasInner = rings.Weekly?.RemainingPercent is double,
            InnerPercent = QuotaUsage.FillPercent(rings.Weekly?.RemainingPercent),
            ValueText = CapsuleSummary.FormatAiSlot(snapshot),
            Countdown = tightest is null ? string.Empty : QuotaResetFormatter.FormatCountdown(tightest, now),
            Status = BuildSourceStatus(snapshot),
        };
    }

    // 主指标取第一个数值窗口。
    private static QuotaBalanceModel BuildBalance(AiQuotaSnapshot snapshot)
    {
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
            Title = TitleOf(snapshot),
            Monogram = CapsuleSummary.MonogramOf(snapshot.Provider),
            PrimaryValue = primary is null
                ? CapsuleSummary.AiPlaceholder
                : CapsuleSummary.FormatAmount(primary.RemainingAmount!.Value, primary.Unit),
            PrimaryLabel = primary?.Label ?? "账户余额",
            Detail = string.Join(" · ", parts),
            Status = BuildSourceStatus(snapshot),
        };
    }

    // 没有分组时返回全部窗口。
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

    // 整体失败优先说明失败。
    private static string BuildSourceStatus(AiQuotaSnapshot snapshot)
        => snapshot.Succeeded
            ? StatusText(snapshot.FetchedAt, snapshot.IsStale, snapshot.ErrorMessage)
            : string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
                ? $"同步失败（缓存于 {FormatTime(snapshot.FetchedAt)}），请稍后重试。"
                : snapshot.ErrorMessage;

    // 提示带上次更新时间，避免误认新数据。
    private static string StatusText(DateTimeOffset fetchedAt, bool isStale, string? errorMessage)
    {
        string time = FormatTime(fetchedAt);

        if (!string.IsNullOrWhiteSpace(errorMessage))
        {
            return isStale ? $"{errorMessage.TrimEnd('。')}（缓存于 {time}）。" : errorMessage;
        }

        return isStale ? $"缓存于 {time}" : string.Empty;
    }

    // 返回空串表示没有数据。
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

    // 无显示名时回落到标准名称。
    private static string TitleOf(AiQuotaSnapshot snapshot)
        => string.IsNullOrWhiteSpace(snapshot.DisplayName)
            ? CapsuleSummary.DisplayNameOf(snapshot.Provider)
            : snapshot.DisplayName;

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

/// <summary>
/// 双环卡片数据
/// </summary>
internal sealed class QuotaRingModel
{
    public AiQuotaProviderKind Provider { get; init; }

    public string Title { get; init; } = string.Empty;

    public string Monogram { get; init; } = string.Empty;

    public bool HasOuter { get; init; }

    public double OuterPercent { get; init; }

    public bool HasInner { get; init; }

    public double InnerPercent { get; init; }

    public string ValueText { get; init; } = CapsuleSummary.PercentPlaceholder;

    public string Countdown { get; init; } = string.Empty;

    public bool HasCountdown => Countdown.Length > 0;

    public string Status { get; init; } = string.Empty;

    public bool HasStatus => Status.Length > 0;
}

/// <summary>
/// 余额卡片数据
/// </summary>
internal sealed class QuotaBalanceModel
{
    public AiQuotaProviderKind Provider { get; init; }

    public string Title { get; init; } = string.Empty;

    public string Monogram { get; init; } = string.Empty;

    public string PrimaryValue { get; init; } = CapsuleSummary.AiPlaceholder;

    public string PrimaryLabel { get; init; } = string.Empty;

    public string Detail { get; init; } = string.Empty;

    public bool HasDetail => Detail.Length > 0;

    public string Status { get; init; } = string.Empty;

    public bool HasStatus => Status.Length > 0;
}
