using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Pawland.App.Capsules;
using Pawland.Core.Capsules;

namespace Pawland.App.Shell;

/// <summary>
/// 收起态内容层的显示逻辑：槽位显隐与短文本更新（ADR-0007）。
/// </summary>
/// <remarks>
/// 两种收起态外观共用这一份内容，因此本控件不修改窗口尺寸；宽度档位由宿主窗口统一设置。
/// </remarks>
internal sealed partial class CapsuleContentView : UserControl
{
    /// <summary>初始化收起态内容视图。</summary>
    public CapsuleContentView() => InitializeComponent();

    /// <summary>按槽位开关显隐天气与模型用量槽位。</summary>
    /// <param name="weatherEnabled">是否显示天气槽位。</param>
    /// <param name="quotaEnabled">是否显示模型用量槽位。</param>
    public void ApplySlots(bool weatherEnabled, bool quotaEnabled)
    {
        WeatherSlot.Visibility = weatherEnabled ? Visibility.Visible : Visibility.Collapsed;
        AiSlot.Visibility = quotaEnabled ? Visibility.Visible : Visibility.Collapsed;

        // 分割线属于「天气 → 额度」的分界，只在两者都出现时才有意义。
        AiDivider.Visibility = weatherEnabled && quotaEnabled ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>按最新快照更新天气图标、温度以及模型用量槽位内容。</summary>
    /// <param name="weather">天气快照，可以为 <see langword="null"/>。</param>
    /// <param name="aiQuota">当前轮播到的额度快照，可以为 <see langword="null"/>。</param>
    public void UpdateContent(WeatherSnapshot? weather, AiQuotaSnapshot? aiQuota)
    {
        WeatherGlyphPath.Data = WeatherIcons.For(weather?.Condition ?? WeatherCondition.Unknown);
        WeatherTemperatureText.Text = CapsuleSummary.FormatWeatherTemperature(weather);
        WeatherSlot.ToolTip = BuildWeatherTooltip(weather);

        // 平台官方图标让「87%」有归属；没有可用来源时收起图标，只留占位数值。
        if (aiQuota is null)
        {
            AiIconPath.Visibility = Visibility.Collapsed;
            AiQuotaText.Margin = new Thickness(0);
        }
        else
        {
            AiIconPath.Data = Geometry.Parse(ProviderIcons.Of(aiQuota.Provider));
            AiIconPath.Visibility = Visibility.Visible;
            AiQuotaText.Margin = new Thickness(5, 0, 0, 0);
        }

        AiQuotaText.Text = CapsuleSummary.FormatAiSlot(aiQuota);
        AiQuotaText.ToolTip = CapsuleSummary.FormatAiTooltip(aiQuota);
        AiSlot.ToolTip = AiQuotaText.ToolTip;
        ApplyQuotaTone(aiQuota);
    }

    /// <summary>按已用比例给额度数值上三档语义色；余额类与缺失数据保持主文本色。</summary>
    /// <param name="snapshot">当前轮播到的额度快照，可以为 <see langword="null"/>。</param>
    private void ApplyQuotaTone(AiQuotaSnapshot? snapshot)
    {
        if (snapshot?.TightestRemainingPercent() is not double remaining)
        {
            AiQuotaText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            return;
        }

        AiQuotaText.SetResourceReference(
            TextBlock.ForegroundProperty,
            QuotaTonePalette.TextBrushKey(QuotaUsage.FromRemaining(remaining)));
    }

    /// <summary>切换磁吸预览态的强调色边框与半透明提示。</summary>
    /// <param name="isGhost">为 <see langword="true"/> 时进入预览态。</param>
    public void SetGhost(bool isGhost)
    {
        GhostFrame.Visibility = isGhost ? Visibility.Visible : Visibility.Collapsed;
        SlotPanel.Opacity = isGhost ? 0.72 : 1.0;
    }

    /// <summary>生成天气槽位的悬停提示：城市、描述与数据时间。城市只取末级简短地名（ADR-0007）。</summary>
    private static string BuildWeatherTooltip(WeatherSnapshot? weather)
    {
        if (weather is null)
        {
            return "正在获取天气…";
        }

        string city = string.IsNullOrWhiteSpace(weather.CityName) ? "当前位置" : weather.CityName;
        string condition = string.IsNullOrWhiteSpace(weather.ConditionText) ? string.Empty : weather.ConditionText;
        string temperature = CapsuleSummary.FormatWeatherTemperature(weather);

        string head = condition.Length == 0
            ? string.Concat(city, " ", temperature)
            : string.Concat(city, " · ", condition, " ", temperature);

        if (weather.IsStale || !string.IsNullOrWhiteSpace(weather.ErrorMessage))
        {
            string time = weather.FetchedAt == default
                ? string.Empty
                : weather.FetchedAt.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture);

            return string.IsNullOrEmpty(time)
                ? string.Concat(head, "（数据已过期）")
                : string.Concat(head, "（缓存于 ", time, "）");
        }

        return head;
    }
}
