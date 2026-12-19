using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Pawland.App.Capsules;
using Pawland.Core.Capsules;
using Pawland.Core.Forms;

namespace Pawland.App.Shell;

/// <summary>
/// 收起态内容视图
/// </summary>
internal sealed partial class CapsuleContentView : UserControl
{
    // 过期降级只压不透明度，不用红色打扰。
    private const double StaleOpacity = 0.55;

    private const string AccentBrushKey = "AccentFillColorDefaultBrush";

    private const string PrimaryTextBrushKey = "TextFillColorPrimaryBrush";

    private const string SecondaryTextBrushKey = "TextFillColorSecondaryBrush";

    private const string MonoFontKey = "AppMonoFontFamily";

    private static readonly Uri LogoUri =
        new("pack://application:,,,/Pawland;component/Assets/pawland-logo.png", UriKind.Absolute);

    // 深浅两份标识按需生成一次，两块窗口共用。
    private static BitmapImage? _lightLogo;
    private static BitmapSource? _darkLogo;

    private readonly List<SpreadItem> _spreadItems = [];

    private AiQuotaCapsuleDisplayMode _displayMode = AiQuotaCapsuleDisplayMode.SingleCarousel;
    private AiQuotaDisplayStyle _displayStyle = AiQuotaDisplayStyle.DualRing;
    private string _spreadSignature = string.Empty;
    private bool _showsDarkLogo;

    public CapsuleContentView()
    {
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ApplyTheme();
    }

    /// <summary>
    /// 应用槽位开关与展示模式
    /// </summary>
    public void ApplySlots(
        bool weatherEnabled,
        bool quotaEnabled,
        IslandAppearance appearance,
        AiQuotaCapsuleDisplayMode displayMode,
        AiQuotaDisplayStyle displayStyle,
        IReadOnlyList<bool> isBalanceItems)
    {
        // 附着态两侧各留 8 px 反向圆角安全内边距，避免内容侵入翼部。
        double inset = appearance == IslandAppearance.NotchAttached
            ? CapsuleLayout.ContentPadding + CapsuleLayout.NotchHorizontalFlareDip
            : CapsuleLayout.ContentPadding;

        SlotPanel.Margin = new Thickness(inset, 0, inset, 0);

        WeatherSlot.Width = CapsuleLayout.WeatherSlotWidth;
        WeatherSlot.Visibility = weatherEnabled ? Visibility.Visible : Visibility.Collapsed;
        AiDivider.Visibility = weatherEnabled && quotaEnabled ? Visibility.Visible : Visibility.Collapsed;

        _displayStyle = displayStyle;
        AiSlot.Width = CapsuleLayout.AiSlotWidthFor(displayMode, isBalanceItems, displayStyle);
        AiSlot.Visibility = quotaEnabled ? Visibility.Visible : Visibility.Collapsed;

        if (_displayMode != displayMode)
        {
            _displayMode = displayMode;
            _spreadSignature = string.Empty;
            SpreadSlot.Children.Clear();
            _spreadItems.Clear();
        }

        bool carousel = displayMode == AiQuotaCapsuleDisplayMode.SingleCarousel;
        CarouselSlotHost.MaxWidth = Math.Max(0.0, AiSlot.Width - CapsuleLayout.AiStaleDotWidth);
        CarouselSlotHost.Visibility = carousel ? Visibility.Visible : Visibility.Collapsed;
        SpreadSlot.Visibility = carousel ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// 刷新天气与模型用量内容
    /// </summary>
    public void UpdateContent(
        WeatherSnapshot? weather,
        AiQuotaSnapshot? carouselQuota,
        IReadOnlyList<QuotaSlotEntry> entries)
    {
        UpdateWeather(weather);

        if (_displayMode == AiQuotaCapsuleDisplayMode.SingleCarousel)
        {
            UpdateCarouselSlot(carouselQuota);
            return;
        }

        UpdateSpreadSlot(entries);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyTheme();
        QuotaTonePalette.Changed -= OnPaletteChanged;
        QuotaTonePalette.Changed += OnPaletteChanged;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => QuotaTonePalette.Changed -= OnPaletteChanged;

    private void OnPaletteChanged(object? sender, EventArgs e) => ApplyTheme();

    // 深色模式下把黑线稿母版反色成白线稿，随主题切换即时替换。
    private void ApplyTheme()
    {
        bool dark = WindowMaterial.IsDarkMode();
        if (_showsDarkLogo == dark && LogoImage.Source is not null)
        {
            return;
        }

        _showsDarkLogo = dark;
        LogoImage.Source = dark ? DarkLogo() : LightLogo();
    }

    private static BitmapImage? LightLogo()
    {
        if (_lightLogo is null)
        {
            _lightLogo = LoadLogo();
        }

        return _lightLogo;
    }

    private static BitmapSource? DarkLogo()
    {
        if (_darkLogo is null && LightLogo() is BitmapSource source)
        {
            _darkLogo = InvertRgb(source);
        }

        return _darkLogo;
    }

    // 只解码到展示尺寸的两倍，避免为 20 px 图标载入整张母版。
    private static BitmapImage? LoadLogo()
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = LogoUri;
            image.DecodePixelWidth = (int)(CapsuleLayout.LogoSize * 2.0);
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is System.IO.IOException or NotSupportedException or ArgumentException)
        {
            // 资源缺失时保持空白标识，胶囊其余槽位照常显示。
            return null;
        }
    }

    // 保留 Alpha 只反色 RGB，黑线稿即变白线稿。
    private static BitmapSource InvertRgb(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, destinationPalette: null, alphaThreshold: 0.0);

        int stride = converted.PixelWidth * 4;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);

        for (int index = 0; index < pixels.Length; index += 4)
        {
            pixels[index] = (byte)(255 - pixels[index]);
            pixels[index + 1] = (byte)(255 - pixels[index + 1]);
            pixels[index + 2] = (byte)(255 - pixels[index + 2]);
        }

        BitmapSource inverted = BitmapSource.Create(
            converted.PixelWidth,
            converted.PixelHeight,
            converted.DpiX,
            converted.DpiY,
            PixelFormats.Bgra32,
            palette: null,
            pixels,
            stride);

        inverted.Freeze();
        return inverted;
    }

    private void UpdateWeather(WeatherSnapshot? weather)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        WeatherGlyphPath.Data = WeatherIcons.For(weather?.Condition ?? WeatherCondition.Unknown);
        WeatherTemperatureText.Text = CapsuleSummary.FormatCapsuleTemperature(weather);
        WeatherSlot.ToolTip = BuildWeatherTooltip(weather, now);

        bool stale = weather is null || weather.IsExpiredAt(now) || !string.IsNullOrWhiteSpace(weather.ErrorMessage);
        WeatherSlot.Opacity = stale ? StaleOpacity : 1.0;
        WeatherStaleDot.Visibility = stale ? Visibility.Visible : Visibility.Hidden;
    }

    private void UpdateCarouselSlot(AiQuotaSnapshot? snapshot)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        AiSlot.ToolTip = snapshot is null ? null : CapsuleSummary.FormatAiTooltip(snapshot, now);

        if (snapshot is null)
        {
            SetCarouselPlaceholder(CapsuleSummary.AiPlaceholder);
            return;
        }

        // 余额类来源只有一个数字，用强调色区分于额度百分比。
        if (CapsuleSummary.IsBalanceProvider(snapshot.Provider))
        {
            CarouselRingHost.Visibility = Visibility.Collapsed;
            AiIconPath.Data = Geometry.Parse(ProviderIcons.Of(snapshot.Provider));
            AiIconPath.Visibility = Visibility.Visible;
            QuotaTierGroup.Visibility = Visibility.Collapsed;
            BalanceText.Text = CapsuleSummary.FormatAiSlot(snapshot);
            BalanceText.Visibility = Visibility.Visible;
            AiIconPath.SetResourceReference(Shape.FillProperty, AccentBrushKey);
            BalanceText.SetResourceReference(TextBlock.ForegroundProperty, AccentBrushKey);
        }
        else if (_displayStyle == AiQuotaDisplayStyle.DualRing)
        {
            AiIconPath.Visibility = Visibility.Collapsed;
            QuotaTierGroup.Visibility = Visibility.Collapsed;
            BalanceText.Visibility = Visibility.Collapsed;
            CarouselRingHost.Visibility = Visibility.Visible;
            ApplyRingVisual(CarouselRingGauge, CarouselRingIcon, AiSlot, snapshot.Provider, snapshot, now);
        }
        else
        {
            CarouselRingHost.Visibility = Visibility.Collapsed;
            AiIconPath.Data = Geometry.Parse(ProviderIcons.Of(snapshot.Provider));
            AiIconPath.Visibility = Visibility.Visible;

            IReadOnlyList<CapsuleQuotaTier> tiers = CapsuleSummary.FormatQuotaTiers(snapshot);
            if (tiers.Count == 0)
            {
                // 有快照但没有可用百分比时只留占位，图标保持可见以标识来源。
                QuotaTierGroup.Visibility = Visibility.Collapsed;
                BalanceText.Text = snapshot.Succeeded ? CapsuleSummary.AiPlaceholder : CapsuleSummary.AiUnavailable;
                BalanceText.Visibility = Visibility.Visible;
                BalanceText.SetResourceReference(TextBlock.ForegroundProperty, SecondaryTextBrushKey);
                AiIconPath.SetResourceReference(Shape.FillProperty, PrimaryTextBrushKey);
            }
            else
            {
                ApplyTiers(tiers);
                BalanceText.Visibility = Visibility.Collapsed;
                QuotaTierGroup.Visibility = Visibility.Visible;

                // 平台图标跟随最紧一档的语义色。
                AiIconPath.SetResourceReference(
                    Shape.FillProperty,
                    QuotaTonePalette.TextBrushKey(TightestTone(tiers)));
            }
        }

        bool expired = snapshot.IsExpiredAt(now);
        AiSlot.Opacity = expired ? StaleOpacity : 1.0;
        AiStaleDot.Visibility = expired ? Visibility.Visible : Visibility.Hidden;
    }

    private void SetCarouselPlaceholder(string text)
    {
        CarouselRingHost.Visibility = Visibility.Collapsed;
        AiIconPath.Visibility = Visibility.Collapsed;
        QuotaTierGroup.Visibility = Visibility.Collapsed;
        BalanceText.Text = text;
        BalanceText.Visibility = Visibility.Visible;
        BalanceText.SetResourceReference(TextBlock.ForegroundProperty, SecondaryTextBrushKey);
        AiSlot.Opacity = 1.0;
        AiStaleDot.Visibility = Visibility.Hidden;
    }

    private void ApplyTiers(IReadOnlyList<CapsuleQuotaTier> tiers)
    {
        CapsuleQuotaTier first = tiers[0];
        TierShortLabel.Text = first.Label;
        TierShortValue.Text = first.Value;
        TierShortValue.SetResourceReference(TextBlock.ForegroundProperty, QuotaTonePalette.TextBrushKey(first.Tone));

        // 只有一个窗口时只显示该档。
        bool hasSecond = tiers.Count > 1;
        Visibility secondVisibility = hasSecond ? Visibility.Visible : Visibility.Collapsed;
        TierSeparator.Visibility = secondVisibility;
        TierWeeklyLabel.Visibility = secondVisibility;
        TierWeeklyValue.Visibility = secondVisibility;

        if (!hasSecond)
        {
            return;
        }

        TierWeeklyLabel.Text = tiers[1].Label;
        TierWeeklyValue.Text = tiers[1].Value;
        TierWeeklyValue.SetResourceReference(TextBlock.ForegroundProperty, QuotaTonePalette.TextBrushKey(tiers[1].Tone));
    }

    private void UpdateSpreadSlot(IReadOnlyList<QuotaSlotEntry> entries)
    {
        string signature = BuildSpreadSignature(entries);
        if (!string.Equals(signature, _spreadSignature, StringComparison.Ordinal))
        {
            _spreadSignature = signature;
            BuildSpreadItems(entries);
        }

        DateTimeOffset now = DateTimeOffset.Now;
        bool anyStale = false;

        foreach (SpreadItem item in _spreadItems)
        {
            AiQuotaSnapshot? snapshot = FindSnapshot(entries, item.Key);
            ApplySpreadItem(item, snapshot, now);
            anyStale |= snapshot is not null && (!snapshot.Succeeded || snapshot.IsExpiredAt(now));
        }

        // 全部铺开按来源逐个降级，不整体压暗。
        AiSlot.Opacity = 1.0;
        AiStaleDot.Visibility = anyStale ? Visibility.Visible : Visibility.Hidden;
        AiSlot.ToolTip = entries.Count == 0 ? "尚未启用模型用量来源" : null;
    }

    private void BuildSpreadItems(IReadOnlyList<QuotaSlotEntry> entries)
    {
        SpreadSlot.Children.Clear();
        _spreadItems.Clear();

        if (entries.Count == 0)
        {
            SpreadSlot.Children.Add(CreatePlaceholderText());
            return;
        }

        for (int index = 0; index < entries.Count; index++)
        {
            QuotaSlotEntry entry = entries[index];
            bool isBalance = CapsuleSummary.IsBalanceProvider(entry.Key.Provider);
            SpreadItem item = isBalance
                ? CreateBalanceItem(entry.Key, entry.Badge)
                : CreateRingItem(entry.Key, entry.Badge);

            double rightMargin = 0.0;
            if (index + 1 < entries.Count)
            {
                bool nextIsBalance = CapsuleSummary.IsBalanceProvider(entries[index + 1].Key.Provider);

                // 相邻双环 6 px、相邻余额 8 px、双环与余额相邻 10 px，与 CapsuleLayout 精确对齐。
                rightMargin = nextIsBalance == isBalance
                    ? (isBalance ? CapsuleLayout.AiSpreadBalanceGap : CapsuleLayout.AiSpreadRingGap)
                    : CapsuleLayout.AiSpreadGroupGap;
            }

            item.Root.Margin = new Thickness(0, 0, rightMargin, 0);
            _spreadItems.Add(item);
            SpreadSlot.Children.Add(item.Root);
        }
    }

    private TextBlock CreatePlaceholderText()
    {
        var text = new TextBlock
        {
            Text = CapsuleSummary.AiPlaceholder,
            VerticalAlignment = VerticalAlignment.Center,
        };

        ApplyMonoFont(text, 12.0);
        text.SetResourceReference(TextBlock.ForegroundProperty, SecondaryTextBrushKey);
        return text;
    }

    private static SpreadItem CreateRingItem(QuotaEntryKey key, string badge)
    {
        var root = new Grid
        {
            Width = CapsuleLayout.AiSpreadRingWidth,
            Height = CapsuleLayout.AiSpreadRingWidth,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
        };

        // 24 px 双环：外环短周期、内环每周，环心放 10 px 平台图标。
        var gauge = new DualRingGauge { RingThickness = 2.2 };
        var icon = new Path
        {
            Data = Geometry.Parse(ProviderIcons.Of(key.Provider)),
            Width = 10,
            Height = 10,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        root.Children.Add(gauge);
        root.Children.Add(icon);

        if (badge.Length > 0)
        {
            root.Children.Add(CreateCompactBadge(badge));
        }

        return new SpreadItem { Key = key, Root = root, Gauge = gauge, Icon = icon };
    }

    private SpreadItem CreateBalanceItem(QuotaEntryKey key, string badge)
    {
        var root = new Grid
        {
            Width = CapsuleLayout.AiSpreadBalanceWidth,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
        };

        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var icon = new Path
        {
            Data = Geometry.Parse(ProviderIcons.Of(key.Provider)),
            Width = 12,
            Height = 12,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var value = new TextBlock
        {
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };

        ApplyMonoFont(value, 12.0);
        value.FontWeight = FontWeights.SemiBold;
        icon.SetResourceReference(Shape.FillProperty, AccentBrushKey);
        value.SetResourceReference(TextBlock.ForegroundProperty, AccentBrushKey);

        if (badge.Length > 0)
        {
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            icon.VerticalAlignment = VerticalAlignment.Top;

            var iconHost = new Grid
            {
                Width = 18,
                Height = 18,
                VerticalAlignment = VerticalAlignment.Center,
            };
            iconHost.Children.Add(icon);
            iconHost.Children.Add(CreateCompactBadge(badge));
            content.Children.Add(iconHost);
        }
        else
        {
            content.Children.Add(icon);
        }

        content.Children.Add(value);
        root.Children.Add(new Viewbox
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = content,
        });

        return new SpreadItem { Key = key, Root = root, Icon = icon, Value = value };
    }

    private static Border CreateCompactBadge(string badge)
    {
        var text = new TextBlock
        {
            Text = badge,
            FontSize = 9,
            FontWeight = FontWeights.SemiBold,
            LineHeight = 9,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, PrimaryTextBrushKey);

        var border = new Border
        {
            MinWidth = 11,
            Height = 11,
            Padding = new Thickness(2, 0, 2, 0),
            BorderThickness = new Thickness(0.6),
            CornerRadius = new CornerRadius(3),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Child = text,
        };
        border.SetResourceReference(Border.BackgroundProperty, "CapsuleSurfaceTintBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "CapsuleInnerStrokeBrush");
        return border;
    }

    private static void ApplySpreadItem(SpreadItem item, AiQuotaSnapshot? snapshot, DateTimeOffset now)
    {
        bool stale = snapshot is not null && (!snapshot.Succeeded || snapshot.IsExpiredAt(now));
        item.Root.Opacity = stale ? StaleOpacity : 1.0;

        if (item.Value is TextBlock value)
        {
            value.Text = snapshot is null
                ? CapsuleSummary.AiPlaceholder
                : CapsuleSummary.FormatAiSlot(snapshot);

            item.Root.ToolTip = snapshot is null
                ? CapsuleSummary.DisplayNameOf(item.Key.Provider)
                : CapsuleSummary.FormatAiTooltip(snapshot, now);

            return;
        }

        ApplyRingVisual(item.Gauge, item.Icon, item.Root, item.Key.Provider, snapshot, now);
    }

    private static void ApplyRingVisual(
        DualRingGauge? gauge,
        Path? icon,
        FrameworkElement tooltipTarget,
        AiQuotaProviderKind kind,
        AiQuotaSnapshot? snapshot,
        DateTimeOffset now)
    {
        (double? outer, double? inner) = CapsuleSummary.RingUsedPercents(snapshot);

        if (gauge is not null)
        {
            gauge.HasOuter = outer.HasValue;
            gauge.HasInner = inner.HasValue;
            gauge.OuterPercent = outer ?? 0.0;
            gauge.InnerPercent = inner ?? 0.0;
        }

        if (icon is not null)
        {
            icon.Data = Geometry.Parse(ProviderIcons.Of(kind));
            icon.SetResourceReference(Shape.FillProperty, TightestRingBrushKey(outer, inner));
        }

        tooltipTarget.ToolTip = snapshot is null
            ? CapsuleSummary.DisplayNameOf(kind)
            : CapsuleSummary.FormatQuotaRingTooltip(snapshot, now);
    }

    private void ApplyMonoFont(TextBlock text, double fontSize)
    {
        text.FontSize = fontSize;
        Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);

        if (TryFindResource(MonoFontKey) is FontFamily mono)
        {
            text.FontFamily = mono;
        }
    }

    private static AiQuotaSnapshot? FindSnapshot(IReadOnlyList<QuotaSlotEntry> entries, QuotaEntryKey key)
    {
        foreach (QuotaSlotEntry entry in entries)
        {
            if (entry.Key == key)
            {
                return entry.Snapshot;
            }
        }

        return null;
    }

    // 条目顺序或微标变化才重建子元素，数值刷新只改内容。
    private static string BuildSpreadSignature(IReadOnlyList<QuotaSlotEntry> entries)
    {
        var builder = new StringBuilder(entries.Count * 16);

        foreach (QuotaSlotEntry entry in entries)
        {
            builder.Append(entry.Key.ToStorageKey())
                .Append('|')
                .Append(entry.Badge)
                .Append(',');
        }

        return builder.ToString();
    }

    private static string TightestRingBrushKey(double? outer, double? inner)
    {
        if (!outer.HasValue && !inner.HasValue)
        {
            return PrimaryTextBrushKey;
        }

        QuotaUsageTone tone = QuotaUsageTone.Success;

        if (outer is double outerUsed)
        {
            tone = QuotaUsage.FromUsed(outerUsed);
        }

        if (inner is double innerUsed)
        {
            QuotaUsageTone innerTone = QuotaUsage.FromUsed(innerUsed);
            if (innerTone > tone)
            {
                tone = innerTone;
            }
        }

        return QuotaTonePalette.TextBrushKey(tone);
    }

    private static QuotaUsageTone TightestTone(IReadOnlyList<CapsuleQuotaTier> tiers)
    {
        QuotaUsageTone tone = QuotaUsageTone.Success;

        foreach (CapsuleQuotaTier tier in tiers)
        {
            if (tier.Tone > tone)
            {
                tone = tier.Tone;
            }
        }

        return tone;
    }

    // 城市取末级地名，过期补缓存时间。
    private static string BuildWeatherTooltip(WeatherSnapshot? weather, DateTimeOffset now)
    {
        if (weather is null)
        {
            return "正在获取天气…";
        }

        string city = string.IsNullOrWhiteSpace(weather.CityName) ? "当前位置" : weather.CityName;
        string condition = string.IsNullOrWhiteSpace(weather.ConditionText) ? string.Empty : weather.ConditionText;
        string temperature = CapsuleSummary.FormatCapsuleTemperature(weather);

        string head = condition.Length == 0
            ? string.Concat(city, " ", temperature)
            : string.Concat(city, " · ", condition, " ", temperature);

        if (weather.IsExpiredAt(now) || !string.IsNullOrWhiteSpace(weather.ErrorMessage))
        {
            string time = weather.FetchedAt == default
                ? string.Empty
                : AiQuotaSettingsText.FormatTimestamp(weather.FetchedAt, now);

            return string.IsNullOrEmpty(time)
                ? string.Concat(head, "（数据已过期）")
                : string.Concat(head, "（缓存于 ", time, "）");
        }

        return head;
    }

    // 全部铺开的单个用量元素，重建时保留引用供数值刷新。
    private sealed class SpreadItem
    {
        public required QuotaEntryKey Key { get; init; }

        public required FrameworkElement Root { get; init; }

        public DualRingGauge? Gauge { get; init; }

        public Path? Icon { get; init; }

        public TextBlock? Value { get; init; }
    }
}

/// <summary>
/// 收起态用量槽位条目
/// </summary>
internal readonly record struct QuotaSlotEntry(QuotaEntryKey Key, AiQuotaSnapshot? Snapshot, string Badge);
