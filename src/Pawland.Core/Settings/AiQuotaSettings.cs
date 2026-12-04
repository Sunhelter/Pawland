using Pawland.Core.Capsules;

namespace Pawland.Core.Settings;

/// <summary>
/// AI 额度胶囊的配置（ADR-0007、ADR-0008）。只保存各来源的开关、备注与刷新节奏，
/// 网页数据由篡改猴脚本经本地回环桥接推送，个人 API Key 一律经由
/// <see cref="Pawland.Core.Security.ISecretStore"/>，都不落这里。
/// </summary>
/// <remarks>
/// 各来源默认全部未接入：设置页「已接入账号」初始为空，用户添加账号时才启用对应来源，
/// 后台错峰轮询也只刷新已接入的来源（ADR-0007 变更记录）。
/// </remarks>
public sealed class AiQuotaSettings
{
    /// <summary>刷新间隔下限（分钟）。</summary>
    public const int MinRefreshIntervalMinutes = 1;

    /// <summary>刷新间隔上限（分钟）。</summary>
    public const int MaxRefreshIntervalMinutes = 60;

    /// <summary>默认刷新间隔（分钟）。</summary>
    public const int DefaultRefreshIntervalMinutes = 5;

    /// <summary>错峰轮询间隔下限（分钟）：一次只刷新一个来源，过快会高频打扰站点。</summary>
    public const int MinStaggeredPollIntervalMinutes = 1;

    /// <summary>错峰轮询间隔上限（分钟）。</summary>
    public const int MaxStaggeredPollIntervalMinutes = 60;

    /// <summary>默认错峰轮询间隔（分钟）：每次只刷新一个已接入来源，按接入数量依次轮转。</summary>
    public const int DefaultStaggeredPollIntervalMinutes = 2;

    /// <summary>收起态自定义轮播间隔下限（秒）。</summary>
    public const int MinCarouselIntervalSeconds = 5;

    /// <summary>收起态自定义轮播间隔上限（秒）。</summary>
    public const int MaxCarouselIntervalSeconds = 600;

    /// <summary>默认收起态自定义轮播间隔（秒）。</summary>
    public const int DefaultCarouselIntervalSeconds = 15;

    /// <summary>账号备注别名的最大字符数。</summary>
    public const int MaxAccountLabelLength = 24;

    /// <summary>篡改猴脚本本地回环桥接服务的默认端口（ADR-0008）。</summary>
    public const int DefaultBridgePort = 19820;

    /// <summary>桥接端口下限：避开需要管理员权限的 1024 以下端口。</summary>
    public const int MinBridgePort = 1024;

    /// <summary>桥接端口上限。</summary>
    public const int MaxBridgePort = 65535;

    /// <summary>是否启用 Gemini Web 额度源。</summary>
    /// <remarks>默认关闭：没有接入的账号不参与轮询，添加账号时才打开。</remarks>
    public bool GeminiWebEnabled { get; set; }

    /// <summary>是否启用 WorkBuddy 额度源。</summary>
    /// <remarks>默认关闭：没有接入的账号不参与轮询，添加账号时才打开。</remarks>
    public bool WorkBuddyEnabled { get; set; }

    /// <summary>是否启用 OpenCode Go 额度源。</summary>
    public bool OpenCodeGoEnabled { get; set; }

    /// <summary>是否启用 Antigravity Web 额度源。</summary>
    public bool AntigravityWebEnabled { get; set; }

    /// <summary>是否启用 DeepSeek Web 额度源（免填 API Key，由篡改猴脚本同步）。</summary>
    public bool DeepSeekWebEnabled { get; set; }

    /// <summary>
    /// 已接入（添加过账号）的来源，元素为 <see cref="AiQuotaProviderKind"/> 的枚举名。
    /// </summary>
    /// <remarks>
    /// <para>网页源没有本地凭据可以判断「账号是否还在」，因此单独记一份已接入清单：关掉卡片开关只是
    /// 「暂停更新」，来源仍留在这里，卡片不会因为它被关掉就从列表里消失。</para>
    /// <para>旧版 <c>settings.json</c> 没有这个字段，加载时把已启用的来源补进来（<see cref="Normalize"/>）。</para>
    /// </remarks>
    public List<string> AttachedProviders { get; set; } = [];

    /// <summary>
    /// 各来源的备注别名，键为 <see cref="AiQuotaProviderKind"/> 的枚举名，值为用户填的简短备注。
    /// 只用于界面区分同名账号，不属于敏感信息，因此与开关一起落 <c>settings.json</c>。
    /// </summary>
    public Dictionary<string, string> AccountLabels { get; set; } = [];

    /// <summary>刷新间隔（分钟），落在 [<see cref="MinRefreshIntervalMinutes"/>, <see cref="MaxRefreshIntervalMinutes"/>]。</summary>
    public int RefreshIntervalMinutes { get; set; } = DefaultRefreshIntervalMinutes;

    /// <summary>
    /// 错峰轮询间隔（分钟），落在 [<see cref="MinStaggeredPollIntervalMinutes"/>, <see cref="MaxStaggeredPollIntervalMinutes"/>]。
    /// 每次调度只刷新队列中的下一个已启用来源。
    /// </summary>
    public int StaggeredPollIntervalMinutes { get; set; } = DefaultStaggeredPollIntervalMinutes;

    /// <summary>收起态 AI 槽位的轮播模式。</summary>
    public AiQuotaCarouselMode CarouselMode { get; set; } = AiQuotaCarouselMode.OnLatestRefresh;

    /// <summary><see cref="AiQuotaCarouselMode.Timed"/> 模式下的轮播间隔（秒）。</summary>
    public int CarouselIntervalSeconds { get; set; } = DefaultCarouselIntervalSeconds;

    /// <summary><see cref="AiQuotaCarouselMode.Fixed"/> 模式下的固定来源；不可用时由轮播状态机回退。</summary>
    public AiQuotaProviderKind FixedCarouselProvider { get; set; } = AiQuotaProviderKind.GeminiWeb;

    /// <summary>
    /// 篡改猴脚本本地回环桥接服务的监听端口（ADR-0008），落在
    /// [<see cref="MinBridgePort"/>, <see cref="MaxBridgePort"/>]。服务恒绑定 <c>127.0.0.1</c>。
    /// </summary>
    /// <remarks>旧版 <c>settings.json</c> 没有这个字段，取默认值即可保持向后兼容。</remarks>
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
            default:
                return false;
        }
    }

    /// <summary>判断某个来源是否已接入（添加过账号）；关掉开关不影响这个结论。</summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <returns>添加过账号时为 <see langword="true"/>。</returns>
    public bool IsProviderAttached(AiQuotaProviderKind kind)
        => Enum.IsDefined(kind) && AttachedProviders.Contains(kind.ToString(), StringComparer.Ordinal);

    /// <summary>把来源记入已接入清单，供「添加账号」保存时调用。</summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <returns>确实新增了记录时为 <see langword="true"/>；重复添加或未定义的来源返回 <see langword="false"/>。</returns>
    public bool AttachProvider(AiQuotaProviderKind kind)
    {
        if (!Enum.IsDefined(kind) || IsProviderAttached(kind))
        {
            return false;
        }

        AttachedProviders.Add(kind.ToString());
        return true;
    }

    /// <summary>从已接入清单里移除来源，供「移除账号 / 清空 Key」调用。</summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <returns>确实删掉了记录时为 <see langword="true"/>。</returns>
    public bool DetachProvider(AiQuotaProviderKind kind)
        => Enum.IsDefined(kind) && AttachedProviders.Remove(kind.ToString());

    /// <summary>读取某个来源的备注别名；没有填过时返回空串。</summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <returns>用户在「添加账号」里填的备注，未填写时为空串。</returns>
    public string GetAccountLabel(AiQuotaProviderKind kind) => AccountLabels.TryGetValue(kind.ToString(), out string? label)
        ? label
        : string.Empty;

    /// <summary>写入或清除某个来源的备注别名。</summary>
    /// <param name="kind">AI 额度来源。</param>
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

    /// <summary>
    /// 修正反序列化后的非法取值：未定义的枚举退回各自默认值，所有间隔裁剪到合法区间。
    /// </summary>
    /// <remarks>旧版配置里的 <c>browser</c> / <c>userDataDirectory</c> 字段已随 CDP 清理移除，
    /// 反序列化时会作为未知字段被忽略，加载不受影响。</remarks>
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

        // 已接入清单来自手改或旧版配置：只保留定义过的来源，并把「已启用」的补进来（旧配置迁移）。
        AttachedProviders = [.. Enum.GetValues<AiQuotaProviderKind>()
            .Where(kind => IsProviderEnabled(kind)
                || (AttachedProviders?.Contains(kind.ToString(), StringComparer.Ordinal) ?? false))
            .Select(kind => kind.ToString())];

        // 备注别名来自手改配置，可能为空、带空白或超长：逐条清洗，空值直接丢弃。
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

        // 手改配置可能把端口写成 0、80 或 70000 这类绑不上或需要管理员权限的值：一律回退默认端口。
        if (BridgePort is < MinBridgePort or > MaxBridgePort)
        {
            BridgePort = DefaultBridgePort;
        }
    }
}
