using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Pawland.App.Capsules;
using Pawland.Core.Capsules;

namespace Pawland.App.Shell;

/// <summary>
/// 收起态内容视图
/// </summary>
internal sealed partial class CapsuleContentView : UserControl
{
    public CapsuleContentView() => InitializeComponent();

    // 宽度档位由宿主窗口统一设置，这里只处理显隐。
    public void ApplySlots(bool weatherEnabled, bool quotaEnabled)
    {
        WeatherSlot.Visibility = weatherEnabled ? Visibility.Visible : Visibility.Collapsed;
        AiSlot.Visibility = quotaEnabled ? Visibility.Visible : Visibility.Collapsed;

        // 两者都出现时才有分割线。
        AiDivider.Visibility = weatherEnabled && quotaEnabled ? Visibility.Visible : Visibility.Collapsed;
    }

    public void UpdateContent(WeatherSnapshot? weather, AiQuotaSnapshot? aiQuota)
    {
        WeatherGlyphPath.Data = WeatherIcons.For(weather?.Condition ?? WeatherCondition.Unknown);
        WeatherTemperatureText.Text = CapsuleSummary.FormatWeatherTemperature(weather);
        WeatherSlot.ToolTip = BuildWeatherTooltip(weather);

        // 没有可用来源时收起图标。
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

    // 余额类与缺失数据用主文本色。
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

    public void SetGhost(bool isGhost)
    {
        GhostFrame.Visibility = isGhost ? Visibility.Visible : Visibility.Collapsed;
        SlotPanel.Opacity = isGhost ? 0.72 : 1.0;
    }

    // 城市取末级地名，过期补缓存时间。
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
