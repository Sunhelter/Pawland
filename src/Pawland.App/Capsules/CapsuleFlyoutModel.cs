using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Pawland.Core.Capsules;

namespace Pawland.App.Capsules;

/// <summary>
/// 展开卡片的数据模型（ADR-0007）。每次刷新整体重建额度来源列表，
/// 界面只做一次性重绘，不做逐项增量更新——快照本来就是「整轮替换」的语义。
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
    private IReadOnlyList<QuotaSourceModel> _sources = [];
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

    /// <summary>是否展示 AI 额度卡片。</summary>
    public bool AiQuotaVisible
    {
        get => _aiQuotaVisible;
        private set => SetProperty(ref _aiQuotaVisible, value);
    }

    /// <summary>按来源排列的额度卡片。</summary>
    public IReadOnlyList<QuotaSourceModel> Sources
    {
        get => _sources;
        private set => SetProperty(ref _sources, value);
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

        List<QuotaSourceModel> sources = BuildSources(snapshots, now);
        Sources = sources;

        // 区分「没配来源」与「配了但首轮还没回来」：前者引导去设置，后者说明正在采集。
        SourcesEmptyVisible = quotaEnabled && !aiSourcesConfigured;
        SourcesLoadingVisible = quotaEnabled && aiSourcesConfigured && sources.Count == 0;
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

    private static List<QuotaSourceModel> BuildSources(IReadOnlyList<AiQuotaSnapshot> snapshots, DateTimeOffset now)
    {
        var sources = new List<QuotaSourceModel>(snapshots.Count);

        foreach (AiQuotaSnapshot snapshot in snapshots)
        {
            if (snapshot is null)
            {
                continue;
            }

            sources.Add(new QuotaSourceModel
            {
                Title = string.IsNullOrWhiteSpace(snapshot.DisplayName)
                    ? DisplayNameOf(snapshot.Provider)
                    : snapshot.DisplayName,
                Subtitle = string.IsNullOrWhiteSpace(snapshot.PlanName) ? snapshot.AccountLabel : snapshot.PlanName,
                Status = BuildSourceStatus(snapshot),
                Groups = BuildGroups(snapshot, now),
            });
        }

        return sources;
    }

    private static string BuildSourceStatus(AiQuotaSnapshot snapshot)
    {
        if (!snapshot.Succeeded)
        {
            return string.IsNullOrWhiteSpace(snapshot.ErrorMessage) ? "采集失败，请稍后重试。" : snapshot.ErrorMessage!;
        }

        return snapshot.IsStale ? $"显示 {FormatTime(snapshot.FetchedAt)} 的缓存数据" : string.Empty;
    }

    private static List<QuotaGroupModel> BuildGroups(AiQuotaSnapshot snapshot, DateTimeOffset now)
    {
        var groups = new List<QuotaGroupModel>();
        var order = new List<string>();
        var buckets = new Dictionary<string, List<QuotaWindowModel>>(StringComparer.Ordinal);

        foreach (QuotaWindow window in snapshot.Windows)
        {
            if (window is null)
            {
                continue;
            }

            string header = window.Group ?? string.Empty;
            if (!buckets.TryGetValue(header, out List<QuotaWindowModel>? windows))
            {
                windows = [];
                buckets[header] = windows;
                order.Add(header);
            }

            windows.Add(BuildWindow(window, now));
        }

        foreach (string header in order)
        {
            groups.Add(new QuotaGroupModel { Header = header, Windows = buckets[header] });
        }

        return groups;
    }

    /// <summary>
    /// 单个窗口：带数值额度（WorkBuddy 积分）的按数值展示，其余按百分比 + 进度条展示。
    /// </summary>
    /// <param name="window">额度窗口。</param>
    /// <param name="now">当前时刻。</param>
    private static QuotaWindowModel BuildWindow(QuotaWindow window, DateTimeOffset now)
    {
        string countdown = QuotaResetFormatter.FormatCountdown(window, now);

        // 给出数值额度的来源（WorkBuddy 的积分包）按「数值 + 单位」展示，哪怕它同时带了百分比：
        // 积分口径下用户关心的是剩多少分，进度条反而会暗示一个并不存在的配额上限。
        if (window.RemainingAmount is double amount)
        {
            return new QuotaWindowModel
            {
                Label = window.Label,
                IsPercentage = false,
                ValueText = FormatAmount(amount, window.Unit),
                Countdown = countdown,
            };
        }

        return new QuotaWindowModel
        {
            Label = window.Label,
            IsPercentage = window.RemainingPercent.HasValue,
            ValueText = CapsuleSummary.FormatPercent(window.RemainingPercent),
            PercentValue = Math.Clamp(window.RemainingPercent ?? 0.0, 0.0, 100.0),
            Countdown = countdown,
        };
    }

    private static string FormatAmount(double amount, string unit)
    {
        string value = Math.Round(amount, MidpointRounding.AwayFromZero).ToString("N0", CultureInfo.CurrentCulture);
        return unit.Length == 0 ? value : string.Concat(value, " ", unit);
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

    private static string DisplayNameOf(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => "Gemini",
        AiQuotaProviderKind.WorkBuddy => "WorkBuddy",
        AiQuotaProviderKind.OpenCodeGo => "OpenCode Go",
        AiQuotaProviderKind.AntigravityWeb => "Antigravity",
        _ => "AI 额度",
    };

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

/// <summary>展开卡片里的单个额度来源。</summary>
internal sealed class QuotaSourceModel
{
    /// <summary>来源名称。</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>套餐名或账号标识。</summary>
    public string Subtitle { get; init; } = string.Empty;

    /// <summary>是否有副标题。</summary>
    public bool HasSubtitle => Subtitle.Length > 0;

    /// <summary>失败或过期提示。</summary>
    public string Status { get; init; } = string.Empty;

    /// <summary>是否展示提示。</summary>
    public bool HasStatus => Status.Length > 0;

    /// <summary>按分组排列的额度窗口。</summary>
    public IReadOnlyList<QuotaGroupModel> Groups { get; init; } = [];
}

/// <summary>额度窗口分组（如 Antigravity 的「Gemini Models」）。</summary>
internal sealed class QuotaGroupModel
{
    /// <summary>分组标题；来源不分组时为空串。</summary>
    public string Header { get; init; } = string.Empty;

    /// <summary>是否有分组标题。</summary>
    public bool HasHeader => Header.Length > 0;

    /// <summary>该分组下的额度窗口。</summary>
    public IReadOnlyList<QuotaWindowModel> Windows { get; init; } = [];
}

/// <summary>单个额度窗口的展示数据。</summary>
internal sealed class QuotaWindowModel
{
    /// <summary>窗口原文标签。</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>是否以百分比表达；为 <see langword="false"/> 时展示数值额度。</summary>
    public bool IsPercentage { get; init; }

    /// <summary>剩余量文本（百分比或「数值 + 单位」）。</summary>
    public string ValueText { get; init; } = string.Empty;

    /// <summary>剩余百分比（0 到 100），供进度条使用。</summary>
    public double PercentValue { get; init; }

    /// <summary>按精度格式化后的重置倒计时。</summary>
    public string Countdown { get; init; } = string.Empty;

    /// <summary>是否有倒计时可展示。</summary>
    public bool HasCountdown => Countdown.Length > 0;
}
