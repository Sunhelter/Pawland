using Pawland.Core.Capsules;

namespace Pawland.Core.Settings;

/// <summary>
/// 模型用量胶囊的配置（ADR-0007、ADR-0008）。仅保存各来源的开关、备注与刷新节奏；
/// 网页数据由篡改猴脚本经本地回环桥接推送，个人 API Key 均经由
/// <see cref="Pawland.Core.Security.ISecretStore"/> 保存，不写入配置文件。
/// </summary>
/// <remarks>
/// 各来源默认全部未接入：设置页「已接入账号」初始为空，用户添加账号时才启用对应来源，
/// 后台错峰轮询也仅刷新已接入来源（ADR-0007）。
/// </remarks>
public sealed class AiQuotaSettings
{
    /// <summary>刷新间隔下限（分钟）。</summary>
    public const int MinRefreshIntervalMinutes = 1;

    /// <summary>刷新间隔上限（分钟）。</summary>
    public const int MaxRefreshIntervalMinutes = 60;

    /// <summary>默认刷新间隔（分钟）。</summary>
    public const int DefaultRefreshIntervalMinutes = 5;

    /// <summary>错峰轮询间隔下限（分钟）：单次仅刷新一个来源，避免过高频率请求站点。</summary>
    public const int MinStaggeredPollIntervalMinutes = 1;

    /// <summary>错峰轮询间隔上限（分钟）。</summary>
    public const int MaxStaggeredPollIntervalMinutes = 60;

    /// <summary>默认错峰轮询间隔（分钟）：单次仅刷新一个已接入来源，按接入数量依次轮转。</summary>
    public const int DefaultStaggeredPollIntervalMinutes = 2;

    /// <summary>收起态自定义轮播间隔下限（秒）。</summary>
    public const int MinCarouselIntervalSeconds = 5;

    /// <summary>收起态自定义轮播间隔上限（秒）。</summary>
    public const int MaxCarouselIntervalSeconds = 600;

    /// <summary>默认收起态自定义轮播间隔（秒）。</summary>
    public const int DefaultCarouselIntervalSeconds = 15;

    /// <summary>账号备注别名的最大字符数。</summary>
    public const int MaxAccountLabelLength = 24;

    /// <summary>
    /// Google 家族共享备注在 <see cref="AccountLabels"/> 中的键名。
    /// </summary>
    /// <remarks>
    /// 聚合卡片仅提供一处备注输入，因此 Google 子产品统一存储在 <c>Google</c> 键下；
    /// 历史配置中写在 <c>GeminiWeb</c> / <c>AntigravityWeb</c> 上的备注由
    /// <see cref="GetGoogleAccountLabel"/> 兼容读取。
    /// </remarks>
    public const string GoogleAccountLabelKey = "Google";

    /// <summary>篡改猴脚本本地回环桥接服务的默认端口（ADR-0008）。</summary>
    public const int DefaultBridgePort = 19820;

    /// <summary>桥接端口下限：避开需要管理员权限的 1024 以下端口。</summary>
    public const int MinBridgePort = 1024;

    /// <summary>桥接端口上限。</summary>
    public const int MaxBridgePort = 65535;

    /// <summary>是否启用 Gemini Web 额度源。</summary>
    /// <remarks>默认关闭：未接入的账号不参与轮询，添加账号时启用。</remarks>
    public bool GeminiWebEnabled { get; set; }

    /// <summary>是否启用 WorkBuddy 额度源。</summary>
    /// <remarks>默认关闭：未接入的账号不参与轮询，添加账号时启用。</remarks>
    public bool WorkBuddyEnabled { get; set; }

    /// <summary>是否启用 OpenCode Go 额度源。</summary>
    public bool OpenCodeGoEnabled { get; set; }

    /// <summary>是否启用 Antigravity Web 额度源。</summary>
    public bool AntigravityWebEnabled { get; set; }

    /// <summary>是否启用 DeepSeek Web 额度源（免填 API Key，由篡改猴脚本同步）。</summary>
    public bool DeepSeekWebEnabled { get; set; }

    /// <summary>是否启用 Google Stitch 网页额度源（今日积分，由篡改猴脚本同步）。</summary>
    /// <remarks>默认关闭：缺省配置无此字段时，加载后按「未接入」处理。</remarks>
    public bool StitchWebEnabled { get; set; }

    /// <summary>
    /// 已接入（已添加账号）的来源，元素为 <see cref="AiQuotaProviderKind"/> 的枚举名。
    /// </summary>
    /// <remarks>
    /// <para>网页源无本地凭据可供判断账号状态，因此单独记录已接入清单：关闭卡片开关仅表示
    /// 「暂停更新」，来源仍保留在此，卡片不会因此从列表中移除。</para>
    /// <para>历史配置缺少此字段时，加载期间会自动将已启用来源补入（见 <see cref="Normalize"/>）。</para>
    /// </remarks>
    public List<string> AttachedProviders { get; set; } = [];

    /// <summary>
    /// 各来源的备注别名，键为 <see cref="AiQuotaProviderKind"/> 的枚举名，值为用户填写的简短备注。
    /// 仅用于界面区分同名账号，不属于敏感信息，与开关一同持久化到 <c>settings.json</c>。
    /// </summary>
    public Dictionary<string, string> AccountLabels { get; set; } = [];

    /// <summary>刷新间隔（分钟），落在 [<see cref="MinRefreshIntervalMinutes"/>, <see cref="MaxRefreshIntervalMinutes"/>]。</summary>
    public int RefreshIntervalMinutes { get; set; } = DefaultRefreshIntervalMinutes;

    /// <summary>
    /// 错峰轮询间隔（分钟），落在 [<see cref="MinStaggeredPollIntervalMinutes"/>, <see cref="MaxStaggeredPollIntervalMinutes"/>]。
    /// 每次调度仅刷新队列中的下一个已启用来源。
    /// </summary>
    public int StaggeredPollIntervalMinutes { get; set; } = DefaultStaggeredPollIntervalMinutes;

    /// <summary>收起态模型用量槽位的轮播模式。</summary>
    public AiQuotaCarouselMode CarouselMode { get; set; } = AiQuotaCarouselMode.OnLatestRefresh;

    /// <summary><see cref="AiQuotaCarouselMode.Timed"/> 模式下的轮播间隔（秒）。</summary>
    public int CarouselIntervalSeconds { get; set; } = DefaultCarouselIntervalSeconds;

    /// <summary><see cref="AiQuotaCarouselMode.Fixed"/> 模式下的固定来源；不可用时由轮播状态机回退。</summary>
    public AiQuotaProviderKind FixedCarouselProvider { get; set; } = AiQuotaProviderKind.GeminiWeb;

    /// <summary>
    /// 篡改猴脚本本地回环桥接服务的监听端口（ADR-0008），落在
    /// [<see cref="MinBridgePort"/>, <see cref="MaxBridgePort"/>]。服务仅绑定 <c>127.0.0.1</c>。
    /// </summary>
    /// <remarks>配置文件缺失该字段时使用默认值，保持向后兼容。</remarks>
    public int BridgePort { get; set; } = DefaultBridgePort;

    /// <summary>判断某个来源在当前配置下是否启用。</summary>
    /// <returns>已启用时为 <see langword="true"/>；未定义的来源恒为 <see langword="false"/>。</returns>
    public bool IsProviderEnabled(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => GeminiWebEnabled,
        AiQuotaProviderKind.WorkBuddy => WorkBuddyEnabled,
        AiQuotaProviderKind.OpenCodeGo => OpenCodeGoEnabled,
        AiQuotaProviderKind.AntigravityWeb => AntigravityWebEnabled,
        AiQuotaProviderKind.DeepSeekWeb => DeepSeekWebEnabled,
        AiQuotaProviderKind.StitchWeb => StitchWebEnabled,
        _ => false,
    };

    /// <summary>启用或停用某个来源，供设置页的独立开关使用。</summary>
    /// <returns>确实改动了配置时为 <see langword="true"/>；未定义的来源返回 <see langword="false"/>。</returns>
    public bool SetProviderEnabled(AiQuotaProviderKind kind, bool enabled)
    {
        if (IsProviderEnabled(kind) == enabled)
        {
            return false;
        }

        switch (kind)
        {
            case AiQuotaProviderKind.GeminiWeb:
                GeminiWebEnabled = enabled;
                return true;
            case AiQuotaProviderKind.WorkBuddy:
                WorkBuddyEnabled = enabled;
                return true;
            case AiQuotaProviderKind.OpenCodeGo:
                OpenCodeGoEnabled = enabled;
                return true;
            case AiQuotaProviderKind.AntigravityWeb:
                AntigravityWebEnabled = enabled;
                return true;
            case AiQuotaProviderKind.DeepSeekWeb:
                DeepSeekWebEnabled = enabled;
                return true;
            case AiQuotaProviderKind.StitchWeb:
                StitchWebEnabled = enabled;
                return true;
            default:
                return false;
        }
    }

    /// <summary>判断某个来源是否已接入（添加过账号）；关掉开关不影响这个结论。</summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <returns>添加过账号时为 <see langword="true"/>。</returns>
    public bool IsProviderAttached(AiQuotaProviderKind kind)
        => Enum.IsDefined(kind) && AttachedProviders.Contains(kind.ToString(), StringComparer.Ordinal);

    /// <summary>将来源加入已接入清单，供「添加账号」保存时调用。</summary>
    /// <param name="kind">模型用量来源。</param>
    /// <returns>确实新增记录时为 <see langword="true"/>；重复添加或未定义的来源返回 <see langword="false"/>。</returns>
    public bool AttachProvider(AiQuotaProviderKind kind)
    {
        if (!Enum.IsDefined(kind) || IsProviderAttached(kind))
        {
            return false;
        }

        AttachedProviders.Add(kind.ToString());
        return true;
    }

    /// <summary>从已接入清单中移除来源，供「移除账号 / 清除 API Key」调用。</summary>
    /// <param name="kind">模型用量来源。</param>
    /// <returns>确实删除记录时为 <see langword="true"/>。</returns>
    public bool DetachProvider(AiQuotaProviderKind kind)
        => Enum.IsDefined(kind) && AttachedProviders.Remove(kind.ToString());

    /// <summary>读取某个来源的备注别名；未填写时返回空串。</summary>
    /// <param name="kind">模型用量来源。</param>
    /// <returns>用户在「添加账号」中填写的备注，未填写时为空串。</returns>
    public string GetAccountLabel(AiQuotaProviderKind kind) => ReadLabel(kind.ToString());

    /// <summary>写入或清除某个来源的备注别名。</summary>
    /// <param name="kind">模型用量来源。</param>
    /// <param name="label">备注别名；空白表示清除。</param>
    public void SetAccountLabel(AiQuotaProviderKind kind, string? label)
    {
        string key = kind.ToString();
        string trimmed = label?.Trim() ?? string.Empty;

        if (trimmed.Length == 0)
        {
            AccountLabels.Remove(key);
            return;
        }

        AccountLabels[key] = trimmed.Length > MaxAccountLabelLength
            ? trimmed[..MaxAccountLabelLength]
            : trimmed;
    }

    /// <summary>Google 家族中是否有任一子产品已接入（已添加账号）。</summary>
    /// <returns>至少一个子产品在已接入清单中时为 <see langword="true"/>。</returns>
    /// <remarks>聚合卡片的保留取决于该方法：关闭子产品开关仅暂停更新，卡片不会因此隐藏。</remarks>
    public bool HasAnyAttachedGoogleProvider() => AiQuotaSettingsText.GoogleProviders.Any(IsProviderAttached);

    /// <summary>Google 家族中是否有任一子产品处于启用状态。</summary>
    /// <returns>至少一个子产品参与更新时为 <see langword="true"/>。</returns>
    public bool HasAnyEnabledGoogleProvider() => AiQuotaSettingsText.GoogleProviders.Any(IsProviderEnabled);

    /// <summary>读取 Google 家族共享备注。</summary>
    /// <returns>聚合卡片上应显示的备注；均未填写时为空串。</returns>
    /// <remarks>
    /// 优先读取共享键，再按展示顺序回退至子产品各自的备注，兼容历史配置写在单张卡片上的记录。
    /// </remarks>
    public string GetGoogleAccountLabel()
    {
        string shared = ReadLabel(GoogleAccountLabelKey);
        if (shared.Length > 0)
        {
            return shared;
        }

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            string label = GetAccountLabel(kind);
            if (label.Length > 0)
            {
                return label;
            }
        }

        return string.Empty;
    }

    /// <summary>写入或清除 Google 家族共享备注。</summary>
    /// <param name="label">备注别名；空白表示清除。</param>
    /// <remarks>同时清除子产品上的旧备注，避免两端备注不一致。</remarks>
    public void SetGoogleAccountLabel(string? label)
    {
        string trimmed = label?.Trim() ?? string.Empty;

        if (trimmed.Length == 0)
        {
            AccountLabels.Remove(GoogleAccountLabelKey);
        }
        else
        {
            AccountLabels[GoogleAccountLabelKey] = trimmed.Length > MaxAccountLabelLength
                ? trimmed[..MaxAccountLabelLength]
                : trimmed;
        }

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            AccountLabels.Remove(kind.ToString());
        }
    }

    /// <summary>批量启停 Google 家族中已接入的子产品，供聚合卡片总开关使用。</summary>
    /// <param name="enabled">目标开关状态。</param>
    /// <returns>确实改动配置时为 <see langword="true"/>。</returns>
    /// <remarks>仅修改已接入子产品：未添加过的来源不会因总开关而被意外启用。</remarks>
    public bool SetGoogleProvidersEnabled(bool enabled)
    {
        bool changed = false;

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            if (IsProviderAttached(kind))
            {
                changed |= SetProviderEnabled(kind, enabled);
            }
        }

        return changed;
    }

    /// <summary>统一移除全部 Google 子产品：停用、移出已接入清单并清除备注。</summary>
    /// <returns>确实改动配置时为 <see langword="true"/>。</returns>
    public bool DetachAllGoogleProviders()
    {
        bool changed = false;

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            changed |= SetProviderEnabled(kind, false);
            changed |= DetachProvider(kind);
            changed |= AccountLabels.Remove(kind.ToString());
        }

        changed |= AccountLabels.Remove(GoogleAccountLabelKey);
        return changed;
    }

    /// <summary>读取备注键对应的清洗值；无记录时为空串。</summary>
    /// <param name="key">备注键，通常为枚举名或 <see cref="GoogleAccountLabelKey"/>。</param>
    private string ReadLabel(string key)
        => AccountLabels.TryGetValue(key, out string? label) ? label?.Trim() ?? string.Empty : string.Empty;

    /// <summary>
    /// 修正反序列化后的非法取值：未定义的枚举退回各自默认值，所有间隔裁剪到合法区间。
    /// </summary>
    /// <remarks>历史配置中可能包含已移除的字段，反序列化时作为未知字段自动忽略，加载不受影响。</remarks>
    internal void Normalize()
    {
        if (!Enum.IsDefined(CarouselMode))
        {
            CarouselMode = AiQuotaCarouselMode.OnLatestRefresh;
        }

        if (!Enum.IsDefined(FixedCarouselProvider))
        {
            FixedCarouselProvider = AiQuotaProviderKind.GeminiWeb;
        }

        // 已接入清单来自手工修改或历史配置迁移：仅保留已定义来源，并补入已启用来源。
        AttachedProviders = [.. Enum.GetValues<AiQuotaProviderKind>()
            .Where(kind => IsProviderEnabled(kind)
                || (AttachedProviders?.Contains(kind.ToString(), StringComparer.Ordinal) ?? false))
            .Select(kind => kind.ToString())];

        // 备注别名来自手工配置，可能为空、含有空白或超长：逐条清理，空白项移除。
        if (AccountLabels is null)
        {
            AccountLabels = [];
        }
        else
        {
            foreach (string key in AccountLabels.Keys.ToArray())
            {
                string value = AccountLabels[key]?.Trim() ?? string.Empty;

                if (value.Length == 0)
                {
                    AccountLabels.Remove(key);
                    continue;
                }

                AccountLabels[key] = value.Length > MaxAccountLabelLength
                    ? value[..MaxAccountLabelLength]
                    : value;
            }
        }

        RefreshIntervalMinutes = Math.Clamp(
            RefreshIntervalMinutes,
            MinRefreshIntervalMinutes,
            MaxRefreshIntervalMinutes);
        StaggeredPollIntervalMinutes = Math.Clamp(
            StaggeredPollIntervalMinutes,
            MinStaggeredPollIntervalMinutes,
            MaxStaggeredPollIntervalMinutes);
        CarouselIntervalSeconds = Math.Clamp(
            CarouselIntervalSeconds,
            MinCarouselIntervalSeconds,
            MaxCarouselIntervalSeconds);

        // 手工配置可能写入越界或受限端口：均回退至默认端口。
        if (BridgePort is < MinBridgePort or > MaxBridgePort)
        {
            BridgePort = DefaultBridgePort;
        }
    }
}
