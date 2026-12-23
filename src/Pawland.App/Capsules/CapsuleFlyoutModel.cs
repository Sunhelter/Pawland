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
    // 过期数据只压不透明度，保留布局与可读性。
    private const double StaleOpacity = 0.72;

    private bool _hasWeatherPage;
    private bool _hasQuotaPage;
    private bool _showPager;
    private bool _emptyStateVisible;
    private Geometry _weatherIcon = WeatherIcons.For(WeatherKind.Unknown);
    private string _weatherTemperature = CapsuleSummary.TemperaturePlaceholder;
    private string _weatherCondition = string.Empty;
    private string _weatherCity = string.Empty;
    private string _weatherRange = string.Empty;
    private bool _weatherRangeVisible;
    private string _weatherStatus = string.Empty;
    private bool _weatherStatusVisible;
    private double _weatherOpacity = 1.0;
    private string _precipitationValue = CapsuleSummary.MetricPlaceholder;
    private string _windValue = CapsuleSummary.MetricPlaceholder;
    private string _humidityValue = CapsuleSummary.MetricPlaceholder;
    private bool _sourcesEmptyVisible;
    private string _updatedText = string.Empty;
    private string _refreshToolTip = "刷新";
    private bool _isRefreshing;
    private string _refreshButtonText = "刷新";
    private bool _refreshEnabled = true;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool HasWeatherPage
    {
        get => _hasWeatherPage;
        private set => SetProperty(ref _hasWeatherPage, value);
    }

    public bool HasQuotaPage
    {
        get => _hasQuotaPage;
        private set => SetProperty(ref _hasQuotaPage, value);
    }

    public bool ShowPager
    {
        get => _showPager;
        private set => SetProperty(ref _showPager, value);
    }

    public bool EmptyStateVisible
    {
        get => _emptyStateVisible;
        private set => SetProperty(ref _emptyStateVisible, value);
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

    public bool WeatherRangeVisible
    {
        get => _weatherRangeVisible;
        private set => SetProperty(ref _weatherRangeVisible, value);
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

    public double WeatherOpacity
    {
        get => _weatherOpacity;
        private set => SetProperty(ref _weatherOpacity, value);
    }

    public string PrecipitationValue
    {
        get => _precipitationValue;
        private set => SetProperty(ref _precipitationValue, value);
    }

    public string WindValue
    {
        get => _windValue;
        private set => SetProperty(ref _windValue, value);
    }

    public string HumidityValue
    {
        get => _humidityValue;
        private set => SetProperty(ref _humidityValue, value);
    }

    public bool SourcesEmptyVisible
    {
        get => _sourcesEmptyVisible;
        private set => SetProperty(ref _sourcesEmptyVisible, value);
    }

    public string RefreshToolTip
    {
        get => _refreshToolTip;
        private set => SetProperty(ref _refreshToolTip, value);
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

        HasWeatherPage = weatherEnabled;
        HasQuotaPage = quotaEnabled;
        ShowPager = FlyoutPager.ShowsPager(weatherEnabled, quotaEnabled);
        EmptyStateVisible = !weatherEnabled && !quotaEnabled;

        UpdateWeather(weather, now);

        SourcesEmptyVisible = quotaEnabled && !aiSourcesConfigured;
        _updatedText = BuildUpdatedText(weatherEnabled ? weather : null, quotaEnabled ? snapshots : [], now);
        UpdateRefreshToolTip();
    }

    /// <summary>
    /// 同步刷新按钮状态
    /// </summary>
    public void SetRefreshing(bool refreshing)
    {
        IsRefreshing = refreshing;
        RefreshEnabled = !refreshing;
        RefreshButtonText = refreshing ? "刷新中…" : "刷新";
        UpdateRefreshToolTip();
    }

    private void UpdateRefreshToolTip()
    {
        RefreshToolTip = _isRefreshing
            ? "刷新中…"
            : _updatedText.Length > 0 ? $"刷新（{_updatedText}）" : "刷新";
    }

    private void UpdateWeather(WeatherSnapshot? weather, DateTimeOffset now)
    {
        if (weather is null)
        {
            WeatherIcon = WeatherIcons.For(WeatherKind.Unknown);
            WeatherTemperature = CapsuleSummary.TemperaturePlaceholder;
            WeatherCondition = "正在获取天气…";
            WeatherCity = string.Empty;
            WeatherRange = string.Empty;
            WeatherRangeVisible = false;
            WeatherStatus = string.Empty;
            WeatherStatusVisible = false;
            WeatherOpacity = 1.0;
            PrecipitationValue = CapsuleSummary.MetricPlaceholder;
            WindValue = CapsuleSummary.MetricPlaceholder;
            HumidityValue = CapsuleSummary.MetricPlaceholder;
            return;
        }

        bool expired = weather.IsExpiredAt(now);
        bool degraded = expired || !string.IsNullOrWhiteSpace(weather.ErrorMessage);

        WeatherIcon = WeatherIcons.For(weather.Condition);
        WeatherTemperature = CapsuleSummary.FormatWeatherTemperature(weather);
        WeatherCondition = weather.ConditionText;
        WeatherCity = string.IsNullOrWhiteSpace(weather.CityName) ? "当前位置" : weather.CityName;
        string range = BuildRange(weather);
        WeatherRange = range;
        WeatherRangeVisible = range.Length > 0;
        PrecipitationValue = CapsuleSummary.FormatPrecipitation(weather);
        WindValue = CapsuleSummary.FormatWind(weather);
        HumidityValue = CapsuleSummary.FormatHumidity(weather);
        WeatherOpacity = degraded ? StaleOpacity : 1.0;

        string status = StatusText(weather.FetchedAt, expired, weather.ErrorMessage, now, markExpired: false);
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
                $"最高 {CapsuleSummary.FormatTemperature(weather.TodayHighCelsius)} · 最低 {CapsuleSummary.FormatTemperature(weather.TodayLowCelsius)}");
        }

        if (hasHigh)
        {
            return $"最高 {CapsuleSummary.FormatTemperature(weather.TodayHighCelsius)}";
        }

        return hasLow ? $"最低 {CapsuleSummary.FormatTemperature(weather.TodayLowCelsius)}" : string.Empty;
    }

    // 提示带上次更新时间，避免误认新数据。
    private static string StatusText(
        DateTimeOffset fetchedAt,
        bool isStale,
        string? errorMessage,
        DateTimeOffset now,
        bool markExpired)
    {
        bool hasTime = fetchedAt != default;
        string time = hasTime ? FormatTime(fetchedAt, now) : string.Empty;

        if (!string.IsNullOrWhiteSpace(errorMessage))
        {
            return isStale && hasTime
                ? $"{errorMessage.TrimEnd('。')}（缓存于 {time}）。"
                : errorMessage;
        }

        if (!isStale)
        {
            return string.Empty;
        }

        if (!hasTime)
        {
            return "数据已过期";
        }

        return markExpired ? $"缓存于 {time} · 数据已过期" : $"缓存于 {time}";
    }

    // 返回空串表示没有数据。
    private static string BuildUpdatedText(
        WeatherSnapshot? weather,
        IReadOnlyList<AiQuotaSnapshot> snapshots,
        DateTimeOffset now)
    {
        DateTimeOffset? latest = null;
        int total = 0;
        int staleCount = 0;

        if (weather is not null)
        {
            total++;
            if (weather.IsExpiredAt(now) || !string.IsNullOrWhiteSpace(weather.ErrorMessage))
            {
                staleCount++;
            }

            if (weather.FetchedAt != default)
            {
                latest = weather.FetchedAt;
            }
        }

        foreach (AiQuotaSnapshot snapshot in snapshots)
        {
            if (snapshot is null)
            {
                continue;
            }

            total++;
            if (!snapshot.Succeeded || snapshot.IsExpiredAt(now))
            {
                staleCount++;
            }

            if (snapshot.FetchedAt != default && (latest is null || snapshot.FetchedAt > latest.Value))
            {
                latest = snapshot.FetchedAt;
            }
        }

        if (latest is not DateTimeOffset at || at == default)
        {
            return string.Empty;
        }

        return total > 0 && staleCount == total
            ? $"缓存于 {FormatTime(at, now)} · 数据已过期"
            : AiQuotaSettingsText.FormatFreshUpdateText(at, now);
    }

    private static string FormatTime(DateTimeOffset at, DateTimeOffset now)
        => at == default ? "--:--" : AiQuotaSettingsText.FormatTimestamp(at, now);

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
