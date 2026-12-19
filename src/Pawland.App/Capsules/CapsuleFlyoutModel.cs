using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Pawland.App.SettingsUi;
using Pawland.App.Shell;
using Pawland.Core.AiQuota.Providers;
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
    private IReadOnlyList<BentoCardModel> _bentoItems = [];
    private bool _sourcesEmptyVisible;
    private bool _sourcesLoadingVisible;
    private string _updatedText = string.Empty;
    private bool _updatedTextVisible;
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

    public IReadOnlyList<BentoCardModel> BentoItems
    {
        get => _bentoItems;
        private set => SetProperty(ref _bentoItems, value);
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

    public string UpdatedText
    {
        get => _updatedText;
        private set => SetProperty(ref _updatedText, value);
    }

    public bool UpdatedTextVisible
    {
        get => _updatedTextVisible;
        private set => SetProperty(ref _updatedTextVisible, value);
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
        DateTimeOffset now,
        AiQuotaDisplayStyle displayStyle = AiQuotaDisplayStyle.DualRing,
        Func<QuotaEntryKey, string>? resolveAlias = null)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        HasWeatherPage = weatherEnabled;
        HasQuotaPage = quotaEnabled;
        ShowPager = FlyoutPager.ShowsPager(weatherEnabled, quotaEnabled);
        EmptyStateVisible = !weatherEnabled && !quotaEnabled;

        UpdateWeather(weather, now);

        BentoItems = quotaEnabled ? BuildBento(snapshots, now, displayStyle, resolveAlias) : [];

        // 没配来源引导去设置，配了未回来说明正在采集。
        SourcesEmptyVisible = quotaEnabled && !aiSourcesConfigured;
        SourcesLoadingVisible = quotaEnabled && aiSourcesConfigured && BentoItems.Count == 0;
        string updatedText = BuildUpdatedText(weatherEnabled ? weather : null, quotaEnabled ? snapshots : [], now);
        UpdatedText = updatedText;
        UpdatedTextVisible = updatedText.Length > 0;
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

    // 直接保留服务层已按自定义顺序排列且按条目隔离的快照列表，跨度与卡片内容同源生成。
    private static List<BentoCardModel> BuildBento(
        IReadOnlyList<AiQuotaSnapshot> snapshots,
        DateTimeOffset now,
        AiQuotaDisplayStyle displayStyle,
        Func<QuotaEntryKey, string>? resolveAlias)
    {
        var ordered = new List<AiQuotaSnapshot>(snapshots.Count);
        var balanceFlags = new List<bool>(snapshots.Count);
        var seen = new HashSet<QuotaEntryKey>();

        foreach (AiQuotaSnapshot snapshot in snapshots)
        {
            if (snapshot is null || !seen.Add(snapshot.EntryKey))
            {
                continue;
            }

            ordered.Add(snapshot);
            balanceFlags.Add(CapsuleSummary.IsBalanceProvider(snapshot.Provider));
        }

        if (ordered.Count == 0)
        {
            return [];
        }

        int[] spans = BentoLayout.ComputeSpans(balanceFlags);
        var cards = new List<BentoCardModel>(ordered.Count);

        for (int index = 0; index < ordered.Count; index++)
        {
            AiQuotaSnapshot snapshot = ordered[index];
            cards.Add(balanceFlags[index]
                ? BuildBalanceCard(snapshot, spans[index], now, resolveAlias)
                : BuildQuotaCard(snapshot, spans[index], now, displayStyle, resolveAlias));
        }

        return cards;
    }

    // 外环短周期、内环每周，各叠一条按周期折算的时间刻度；数值模式直接显示「已用% / 周期进度%」。
    private static BentoCardModel BuildQuotaCard(
        AiQuotaSnapshot snapshot,
        int span,
        DateTimeOffset now,
        AiQuotaDisplayStyle displayStyle,
        Func<QuotaEntryKey, string>? resolveAlias)
    {
        // 展示最紧的一组，避免满额组掩盖告急组。
        IReadOnlyList<QuotaWindow> scope = QuotaWindowClassifier.SelectTightestGroup(snapshot.VisibleWindows());
        RingWindows windows = QuotaWindowClassifier.SelectRingWindows(scope);

        QuotaWindow? rolling = windows.Rolling;
        QuotaWindow? weekly = windows.Weekly;
        bool hasOuter = rolling?.RemainingPercent is double;
        bool hasInner = weekly?.RemainingPercent is double;

        double? outerPace = hasOuter && rolling is not null ? QuotaCyclePace.ElapsedPercent(rolling, now) : null;
        double? innerPace = hasInner && weekly is not null ? QuotaCyclePace.ElapsedPercent(weekly, now) : null;

        double outerUsed = QuotaUsage.FillPercent(rolling?.RemainingPercent);
        double innerUsed = QuotaUsage.FillPercent(weekly?.RemainingPercent);

        QuotaUsageTone outerTone = QuotaUsage.FromUsed(outerUsed);
        QuotaUsageTone innerTone = QuotaUsage.FromUsed(innerUsed);
        QuotaUsageTone headerTone = QuotaUsage.FromUsed(Math.Max(hasOuter ? outerUsed : 0.0, hasInner ? innerUsed : 0.0));

        bool numeric = displayStyle == AiQuotaDisplayStyle.Numeric;
        bool expired = snapshot.IsExpiredAt(now);

        return new BentoCardModel
        {
            Span = span,
            IsQuota = !numeric,
            IsNumericQuota = numeric,
            Icon = Geometry.Parse(ProviderIcons.Of(snapshot.Provider)),
            Title = TitleOf(snapshot),
            Alias = AliasOf(snapshot, resolveAlias),
            HeaderTone = headerTone,
            HasOuter = hasOuter,
            OuterPercent = outerUsed,
            OuterPacePercent = outerPace,
            OuterLabel = rolling is null ? string.Empty : CapsuleSummary.CompactLabel(rolling),
            OuterValueText = CapsuleSummary.FormatPercent(hasOuter ? outerUsed : null),
            OuterPaceText = FormatPaceSuffix(outerPace),
            OuterTone = outerTone,
            HasInner = hasInner,
            InnerPercent = innerUsed,
            InnerPacePercent = innerPace,
            InnerLabel = weekly is null ? string.Empty : CapsuleSummary.CompactLabel(weekly),
            InnerValueText = CapsuleSummary.FormatPercent(hasInner ? innerUsed : null),
            InnerPaceText = FormatPaceSuffix(innerPace),
            InnerTone = innerTone,
            PercentText = FormatRingPercent(rolling, weekly),
            Status = BuildSourceStatus(snapshot, now),
            CardOpacity = expired ? StaleOpacity : 1.0,
            ToolTip = CapsuleSummary.FormatQuotaRingTooltip(snapshot, now),
        };
    }

    private static string FormatPaceSuffix(double? pacePercent)
        => pacePercent is double pace && double.IsFinite(pace)
            ? string.Concat("/", CapsuleSummary.FormatPercent(pace))
            : string.Empty;

    // 主指标通过统一摘要提取，避免分项首位为 0 时掩盖总可用积分。
    private static BentoCardModel BuildBalanceCard(
        AiQuotaSnapshot snapshot,
        int span,
        DateTimeOffset now,
        Func<QuotaEntryKey, string>? resolveAlias)
    {
        BalanceSummary? summary = CapsuleSummary.ResolveBalanceSummary(snapshot);
        bool expired = snapshot.IsExpiredAt(now);
        (string detailText, bool detailIsCaution) = ResolveBalanceDetail(snapshot, summary, now);

        return new BentoCardModel
        {
            Span = span,
            IsBalance = true,
            Icon = Geometry.Parse(ProviderIcons.Of(snapshot.Provider)),
            Title = TitleOf(snapshot),
            Alias = AliasOf(snapshot, resolveAlias),
            ValueText = summary is BalanceSummary value
                ? CapsuleSummary.FormatAmount(value.Amount, value.Unit)
                : CapsuleSummary.AiPlaceholder,
            ValueLabel = summary is BalanceSummary info ? info.Label : "账户余额",
            DetailText = detailText,
            DetailIsCaution = detailIsCaution,
            Status = BuildSourceStatus(snapshot, now),
            CardOpacity = expired ? StaleOpacity : 1.0,
            ToolTip = CapsuleSummary.FormatAiTooltip(snapshot, now),
        };
    }

    private static (string Text, bool IsCaution) ResolveBalanceDetail(
        AiQuotaSnapshot snapshot,
        BalanceSummary? summary,
        DateTimeOffset now)
    {
        if (summary is BalanceSummary detailInfo && detailInfo.ExpiringSoonAmount is double expiring)
        {
            return (
                string.Concat("7 天内过期：", CapsuleSummary.FormatAmount(expiring, detailInfo.Unit)),
                expiring > 0.0);
        }

        IReadOnlyList<QuotaWindow> windows = snapshot.VisibleWindows();
        if (snapshot.Provider == AiQuotaProviderKind.GoogleFlowWeb)
        {
            foreach (QuotaWindow window in windows)
            {
                if (window?.RemainingAmount is double remaining && double.IsFinite(remaining))
                {
                    return (QuotaDetailRows.FormatResetOrExpiryCompact(window, now), false);
                }
            }

            return (string.Empty, false);
        }

        if (snapshot.Provider == AiQuotaProviderKind.AiStudioBillingWeb)
        {
            bool showingSpend = summary is BalanceSummary info
                && string.Equals(info.Label, AiStudioBillingWebQuotaProvider.MonthlySpendLabel, StringComparison.Ordinal);

            if (!showingSpend)
            {
                foreach (QuotaWindow window in windows)
                {
                    if (window is not null
                        && string.Equals(window.Label, AiStudioBillingWebQuotaProvider.MonthlySpendLabel, StringComparison.Ordinal)
                        && window.UsedAmount is double spend
                        && double.IsFinite(spend))
                    {
                        return (
                            string.Concat(
                                AiStudioBillingWebQuotaProvider.MonthlySpendLabel,
                                " ",
                                CapsuleSummary.FormatAmount(spend, window.Unit)),
                            false);
                    }
                }
            }

            foreach (QuotaWindow window in windows)
            {
                if (window?.RemainingAmount is double remaining && double.IsFinite(remaining))
                {
                    string expiry = QuotaDetailRows.FormatWindowCountdown(window, now);
                    bool caution = window.ResetsAt is DateTimeOffset expiresAt
                        && expiresAt > now
                        && expiresAt - now <= TimeSpan.FromDays(7);
                    return (expiry, caution);
                }
            }
        }

        return (string.Empty, false);
    }

    // 两档并列展示，缺失的一档不占位。
    private static string FormatRingPercent(QuotaWindow? rolling, QuotaWindow? weekly)
    {
        double? outer = rolling?.RemainingPercent is double outerRemaining ? QuotaUsage.UsedPercent(outerRemaining) : null;
        double? inner = weekly?.RemainingPercent is double innerRemaining ? QuotaUsage.UsedPercent(innerRemaining) : null;

        if (outer is null)
        {
            return inner is null ? CapsuleSummary.PercentPlaceholder : CapsuleSummary.FormatPercent(inner);
        }

        if (inner is null)
        {
            return CapsuleSummary.FormatPercent(outer);
        }

        return string.Concat(CapsuleSummary.FormatPercent(outer), " · ", CapsuleSummary.FormatPercent(inner));
    }

    // 整体失败优先说明失败；未过期展示相对更新时间，过期则展示具体缓存时刻。
    private static string BuildSourceStatus(AiQuotaSnapshot snapshot, DateTimeOffset now)
    {
        if (snapshot.Succeeded)
        {
            bool expired = snapshot.IsExpiredAt(now);
            if (!expired && string.IsNullOrWhiteSpace(snapshot.ErrorMessage))
            {
                return snapshot.FetchedAt == default
                    ? string.Empty
                    : AiQuotaSettingsText.FormatFreshUpdateText(snapshot.FetchedAt, now);
            }

            return StatusText(snapshot.FetchedAt, expired, snapshot.ErrorMessage, now, markExpired: true);
        }

        if (!string.IsNullOrWhiteSpace(snapshot.ErrorMessage))
        {
            return snapshot.ErrorMessage!;
        }

        return snapshot.FetchedAt != default
            ? $"同步失败（缓存于 {FormatTime(snapshot.FetchedAt, now)}），请稍后重试。"
            : "同步失败，请稍后重试。";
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

    // 无显示名时回落到标准名称。
    private static string TitleOf(AiQuotaSnapshot snapshot)
        => string.IsNullOrWhiteSpace(snapshot.DisplayName)
            ? CapsuleSummary.DisplayNameOf(snapshot.Provider)
            : snapshot.DisplayName;

    // 账号备注为空时不占卡片空间；多账号未填备注时回退至配置层生成的区分标识。
    private static string AliasOf(AiQuotaSnapshot snapshot, Func<QuotaEntryKey, string>? resolveAlias)
    {
        if (resolveAlias is not null)
        {
            string resolved = resolveAlias(snapshot.EntryKey);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                return resolved.Trim();
            }
        }

        return string.IsNullOrWhiteSpace(snapshot.AccountLabel) ? string.Empty : snapshot.AccountLabel.Trim();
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

/// <summary>
/// Bento 积木卡片数据
/// </summary>
internal sealed class BentoCardModel
{
    public int Span { get; init; } = BentoLayout.DefaultSpan;

    public bool IsQuota { get; init; }

    public bool IsNumericQuota { get; init; }

    public bool IsBalance { get; init; }

    public Geometry? Icon { get; init; }

    public string Title { get; init; } = string.Empty;

    public string Alias { get; init; } = string.Empty;

    public bool HasAlias => Alias.Length > 0;

    public QuotaUsageTone HeaderTone { get; init; } = QuotaUsageTone.Success;

    public bool HasOuter { get; init; }

    public double OuterPercent { get; init; }

    public double? OuterPacePercent { get; init; }

    public string OuterLabel { get; init; } = string.Empty;

    public string OuterValueText { get; init; } = CapsuleSummary.PercentPlaceholder;

    public string OuterPaceText { get; init; } = string.Empty;

    public bool HasOuterPace => OuterPaceText.Length > 0;

    public QuotaUsageTone OuterTone { get; init; } = QuotaUsageTone.Success;

    public bool HasInner { get; init; }

    public double InnerPercent { get; init; }

    public double? InnerPacePercent { get; init; }

    public string InnerLabel { get; init; } = string.Empty;

    public string InnerValueText { get; init; } = CapsuleSummary.PercentPlaceholder;

    public string InnerPaceText { get; init; } = string.Empty;

    public bool HasInnerPace => InnerPaceText.Length > 0;

    public QuotaUsageTone InnerTone { get; init; } = QuotaUsageTone.Success;

    public bool HasNoQuotaWindows => !HasOuter && !HasInner;

    public string PercentText { get; init; } = CapsuleSummary.PercentPlaceholder;

    public string ValueText { get; init; } = CapsuleSummary.AiPlaceholder;

    public string ValueLabel { get; init; } = string.Empty;

    public string DetailText { get; init; } = string.Empty;

    public bool HasDetailText => DetailText.Length > 0;

    public bool DetailIsCaution { get; init; }

    public string Status { get; init; } = string.Empty;

    public bool HasStatus => Status.Length > 0;

    public double CardOpacity { get; init; } = 1.0;

    public string ToolTip { get; init; } = string.Empty;
}
