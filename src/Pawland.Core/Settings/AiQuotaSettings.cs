using System.Globalization;
using System.Security.Cryptography;
using Pawland.Core.AiQuota;
using Pawland.Core.Capsules;

namespace Pawland.Core.Settings;

/// <summary>
/// 模型用量账号家族
/// </summary>
public enum QuotaAccountFamily
{
    Google = 0,
    OpenCodeGo = 1,
    WorkBuddy = 2,
    DeepSeekWeb = 3,
}

/// <summary>
/// 账号下单个子服务绑定
/// </summary>
public sealed class QuotaProviderBinding
{
    public AiQuotaProviderKind Provider { get; set; }

    public bool Enabled { get; set; }
}

/// <summary>
/// 单个模型用量账号配置
/// </summary>
public sealed class QuotaAccountConfig
{
    public const int MaxGoogleEmailLength = 128;

    public const int MaxAvatarUrlLength = 512;

    public const int MinGoogleAuthUser = 0;

    public const int MaxGoogleAuthUser = 99;

    public string Id { get; set; } = QuotaEntryKey.DefaultAccountId;

    public QuotaAccountFamily Family { get; set; }

    public string Label { get; set; } = string.Empty;

    public string? GoogleEmail { get; set; }

    public int? GoogleAuthUser { get; set; }

    public string? AvatarUrl { get; set; }

    public List<QuotaProviderBinding> Providers { get; set; } = [];

    /// <summary>
    /// 按 Google 头像域名白名单校验并规范化头像地址
    /// </summary>
    public static string? NormalizeAvatarUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string trimmed = raw.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxAvatarUrlLength)
        {
            return null;
        }

        foreach (char character in trimmed)
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character))
            {
                return null;
            }
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !uri.IsDefaultPort
            || uri.HostNameType != UriHostNameType.Dns
            || !IsAllowedAvatarHost(uri.Host))
        {
            return null;
        }

        string normalized = uri.AbsoluteUri;
        return normalized.Length <= MaxAvatarUrlLength ? normalized : null;
    }

    private static bool IsAllowedAvatarHost(string host)
    {
        if (string.IsNullOrEmpty(host))
        {
            return false;
        }

        return IsDomainOrSubdomain(host, "googleusercontent.com")
            || IsDomainOrSubdomain(host, "ggpht.com");
    }

    private static bool IsDomainOrSubdomain(string host, string rootDomain)
    {
        if (string.Equals(host, rootDomain, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return host.Length > rootDomain.Length + 1
            && host.EndsWith(rootDomain, StringComparison.OrdinalIgnoreCase)
            && host[host.Length - rootDomain.Length - 1] == '.';
    }
}

/// <summary>
/// 模型用量胶囊配置
/// </summary>
public sealed class AiQuotaSettings
{
    public const int MinRefreshIntervalMinutes = 1;
    public const int MaxRefreshIntervalMinutes = 60;
    public const int DefaultRefreshIntervalMinutes = 5;

    public const int MinStaggeredPollIntervalMinutes = 1;
    public const int MaxStaggeredPollIntervalMinutes = 60;
    public const int DefaultStaggeredPollIntervalMinutes = 2;

    public const int MinCarouselIntervalSeconds = 5;
    public const int MaxCarouselIntervalSeconds = 600;
    public const int DefaultCarouselIntervalSeconds = 15;

    public const int MaxAccountLabelLength = 24;
    public const int MaxBridgeAccounts = 20;
    public const string GoogleAccountLabelKey = "Google";

    public static int DefaultBridgePort => AppBuildProfile.Current.DefaultBridgePort;

    // 避开需管理员权限的 1024 以下端口。
    public const int MinBridgePort = 1024;

    public const int MaxBridgePort = 65535;

    private static readonly IReadOnlyList<AiQuotaProviderKind> OpenCodeGoProviders = [AiQuotaProviderKind.OpenCodeGo];
    private static readonly IReadOnlyList<AiQuotaProviderKind> WorkBuddyProviders = [AiQuotaProviderKind.WorkBuddy];
    private static readonly IReadOnlyList<AiQuotaProviderKind> DeepSeekWebProviders = [AiQuotaProviderKind.DeepSeekWeb];

    private bool _geminiWebEnabled;
    private bool _workBuddyEnabled;
    private bool _openCodeGoEnabled;
    private bool _antigravityWebEnabled;
    private bool _deepSeekWebEnabled;
    private bool _stitchWebEnabled;
    private AiQuotaProviderKind _fixedCarouselProvider = AiQuotaProviderKind.GeminiWeb;
    private readonly Lock _mutationGate = new();
    private volatile List<QuotaAccountConfig> _accounts = [];
    private volatile List<string> _displayOrder = [];
    private volatile List<string> _hiddenOnIslandEntries = [];
    private bool _hasExplicitAccounts;

    public bool Enabled { get; set; } = true;

    public bool GeminiWebEnabled
    {
        get => _geminiWebEnabled;
        set
        {
            _geminiWebEnabled = value;
            SyncDefaultAccountEnabled(AiQuotaProviderKind.GeminiWeb, value);
        }
    }

    public bool WorkBuddyEnabled
    {
        get => _workBuddyEnabled;
        set
        {
            _workBuddyEnabled = value;
            SyncDefaultAccountEnabled(AiQuotaProviderKind.WorkBuddy, value);
        }
    }

    public bool OpenCodeGoEnabled
    {
        get => _openCodeGoEnabled;
        set
        {
            _openCodeGoEnabled = value;
            SyncDefaultAccountEnabled(AiQuotaProviderKind.OpenCodeGo, value);
        }
    }

    public bool AntigravityWebEnabled
    {
        get => _antigravityWebEnabled;
        set
        {
            _antigravityWebEnabled = value;
            SyncDefaultAccountEnabled(AiQuotaProviderKind.AntigravityWeb, value);
        }
    }

    public bool DeepSeekWebEnabled
    {
        get => _deepSeekWebEnabled;
        set
        {
            _deepSeekWebEnabled = value;
            SyncDefaultAccountEnabled(AiQuotaProviderKind.DeepSeekWeb, value);
        }
    }

    public bool StitchWebEnabled
    {
        get => _stitchWebEnabled;
        set
        {
            _stitchWebEnabled = value;
            SyncDefaultAccountEnabled(AiQuotaProviderKind.StitchWeb, value);
        }
    }

    public List<string> AttachedProviders { get; set; } = [];
    public Dictionary<string, string> AccountLabels { get; set; } = [];

    public List<QuotaAccountConfig> Accounts
    {
        get => _accounts;
        set
        {
            if (value is null)
            {
                _accounts = [];
                _hasExplicitAccounts = false;
                return;
            }

            _accounts = value;
            _hasExplicitAccounts = true;
        }
    }

    public List<string> DisplayOrder
    {
        get => _displayOrder;
        set => _displayOrder = value ?? [];
    }

    public List<string> HiddenOnIslandEntries
    {
        get => _hiddenOnIslandEntries;
        set => _hiddenOnIslandEntries = value ?? [];
    }

    public int RefreshIntervalMinutes { get; set; } = DefaultRefreshIntervalMinutes;
    public int StaggeredPollIntervalMinutes { get; set; } = DefaultStaggeredPollIntervalMinutes;
    public AiQuotaCapsuleDisplayMode CapsuleDisplayMode { get; set; } = AiQuotaCapsuleDisplayMode.SingleCarousel;
    public AiQuotaCarouselMode CarouselMode { get; set; } = AiQuotaCarouselMode.OnLatestRefresh;
    public int CarouselIntervalSeconds { get; set; } = DefaultCarouselIntervalSeconds;

    public AiQuotaProviderKind FixedCarouselProvider
    {
        get => _fixedCarouselProvider;
        set
        {
            if (_fixedCarouselProvider == value)
            {
                return;
            }

            _fixedCarouselProvider = value;

            // 仅当未指向自定义多账号条目时同步更新 FixedCarouselEntry，避免覆盖多账号固定项。
            if (Enum.IsDefined(value)
                && (string.IsNullOrWhiteSpace(FixedCarouselEntry)
                    || (QuotaEntryKey.TryParseStorageKey(FixedCarouselEntry, out QuotaEntryKey current)
                        && string.Equals(current.AccountId, QuotaEntryKey.DefaultAccountId, StringComparison.Ordinal))))
            {
                FixedCarouselEntry = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, value).ToStorageKey();
            }
        }
    }

    public string? FixedCarouselEntry { get; set; }
    public int BridgePort { get; set; } = DefaultBridgePort;

    /// <summary>
    /// 映射子服务到所属账号家族
    /// </summary>
    public static QuotaAccountFamily FamilyOf(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb
            or AiQuotaProviderKind.AntigravityWeb
            or AiQuotaProviderKind.StitchWeb
            or AiQuotaProviderKind.GoogleFlowWeb
            or AiQuotaProviderKind.AiStudioBillingWeb => QuotaAccountFamily.Google,
        AiQuotaProviderKind.OpenCodeGo => QuotaAccountFamily.OpenCodeGo,
        AiQuotaProviderKind.WorkBuddy => QuotaAccountFamily.WorkBuddy,
        AiQuotaProviderKind.DeepSeekWeb => QuotaAccountFamily.DeepSeekWeb,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未知的模型用量来源。"),
    };

    /// <summary>
    /// 判断账号家族是否属于浏览器桥接来源
    /// </summary>
    public static bool IsBridgeFamily(QuotaAccountFamily family) => family switch
    {
        QuotaAccountFamily.Google or QuotaAccountFamily.WorkBuddy or QuotaAccountFamily.DeepSeekWeb => true,
        _ => false,
    };

    /// <summary>
    /// 获取账号家族支持的子服务列表
    /// </summary>
    public static IReadOnlyList<AiQuotaProviderKind> ProvidersOf(QuotaAccountFamily family) => family switch
    {
        QuotaAccountFamily.Google => AiQuotaSettingsText.GoogleProviders,
        QuotaAccountFamily.OpenCodeGo => OpenCodeGoProviders,
        QuotaAccountFamily.WorkBuddy => WorkBuddyProviders,
        QuotaAccountFamily.DeepSeekWeb => DeepSeekWebProviders,
        _ => [],
    };

    /// <summary>
    /// 生成不与现有账号冲突的短唯一账号标识
    /// </summary>
    public string CreateAccountId()
    {
        Span<byte> random = stackalloc byte[4];

        while (true)
        {
            RandomNumberGenerator.Fill(random);
            string candidate = string.Concat("acc_", Convert.ToHexStringLower(random));
            if (FindAccount(candidate) is null)
            {
                return candidate;
            }
        }
    }

    public QuotaAccountConfig? FindAccount(string? accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return null;
        }

        string normalized = QuotaEntryKey.NormalizeAccountId(accountId);
        List<QuotaAccountConfig> accounts = _accounts;
        return accounts.Find(account =>
            account is not null
            && string.Equals(QuotaEntryKey.NormalizeAccountId(account.Id), normalized, StringComparison.Ordinal));
    }

    public QuotaAccountConfig? FindAccount(QuotaAccountFamily family, string? accountId)
    {
        if (!Enum.IsDefined(family) || string.IsNullOrWhiteSpace(accountId))
        {
            return null;
        }

        string normalized = QuotaEntryKey.NormalizeAccountId(accountId);
        List<QuotaAccountConfig> accounts = _accounts;
        return accounts.Find(account =>
            account is not null
            && account.Family == family
            && string.Equals(QuotaEntryKey.NormalizeAccountId(account.Id), normalized, StringComparison.Ordinal));
    }

    public IReadOnlyList<QuotaAccountConfig> GetAccounts(QuotaAccountFamily? family = null)
    {
        List<QuotaAccountConfig> accounts = _accounts;
        return family is QuotaAccountFamily target
            ? [.. accounts.Where(account => account is not null && account.Family == target)]
            : [.. accounts.Where(account => account is not null)];
    }

    /// <summary>
    /// 新增或更新账号配置
    /// </summary>
    public void AddOrUpdateAccount(QuotaAccountConfig account)
    {
        ArgumentNullException.ThrowIfNull(account);

        QuotaAccountConfig? normalized = NormalizeAccount(account);
        if (normalized is null)
        {
            if (Enum.IsDefined(account.Family))
            {
                RemoveAccount(account.Family, QuotaEntryKey.NormalizeAccountId(account.Id));
            }

            return;
        }

        lock (_mutationGate)
        {
            _hasExplicitAccounts = true;
            List<QuotaAccountConfig> next = [.. _accounts];
            int index = next.FindIndex(existing =>
                existing is not null
                && existing.Family == normalized.Family
                && string.Equals(QuotaEntryKey.NormalizeAccountId(existing.Id), normalized.Id, StringComparison.Ordinal));

            if (index >= 0)
            {
                // 更新 Google 账号时未传入头像字段则保留既有有效头像。
                if (normalized.Family == QuotaAccountFamily.Google
                    && account.AvatarUrl is null
                    && next[index] is { AvatarUrl: string existingAvatar })
                {
                    normalized.AvatarUrl = QuotaAccountConfig.NormalizeAvatarUrl(existingAvatar);
                }

                next[index] = normalized;
            }
            else
            {
                next.Add(normalized);
            }

            _accounts = next;
            PruneDisplayOrder();

            if (string.Equals(normalized.Id, QuotaEntryKey.DefaultAccountId, StringComparison.Ordinal))
            {
                SyncLegacyFieldsFromDefaultAccounts();
            }
        }
    }

    /// <summary>
    /// 按账号标识移除账号并清理排序项
    /// </summary>
    public bool RemoveAccount(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return false;
        }

        string normalized = QuotaEntryKey.NormalizeAccountId(accountId);
        lock (_mutationGate)
        {
            List<QuotaAccountConfig> current = _accounts;
            var next = new List<QuotaAccountConfig>(current.Count);
            var removedFamilies = new HashSet<QuotaAccountFamily>();
            bool removed = false;

            foreach (QuotaAccountConfig? account in current)
            {
                if (account is not null
                    && string.Equals(QuotaEntryKey.NormalizeAccountId(account.Id), normalized, StringComparison.Ordinal))
                {
                    removedFamilies.Add(account.Family);
                    removed = true;
                    continue;
                }

                if (account is not null)
                {
                    next.Add(account);
                }
            }

            if (!removed)
            {
                return false;
            }

            _accounts = next;
            PruneDisplayOrder();

            if (string.Equals(normalized, QuotaEntryKey.DefaultAccountId, StringComparison.Ordinal))
            {
                ClearLegacyFamilies(removedFamilies);
                SyncLegacyFieldsFromDefaultAccounts();
            }

            return true;
        }
    }

    /// <summary>
    /// 按家族与账号标识移除指定账号
    /// </summary>
    public bool RemoveAccount(QuotaAccountFamily family, string accountId)
    {
        if (!Enum.IsDefined(family) || string.IsNullOrWhiteSpace(accountId))
        {
            return false;
        }

        string normalized = QuotaEntryKey.NormalizeAccountId(accountId);
        lock (_mutationGate)
        {
            List<QuotaAccountConfig> next = [.. _accounts];
            int index = next.FindIndex(account =>
                account is not null
                && account.Family == family
                && string.Equals(QuotaEntryKey.NormalizeAccountId(account.Id), normalized, StringComparison.Ordinal));

            if (index < 0)
            {
                return false;
            }

            next.RemoveAt(index);
            _accounts = next;
            PruneDisplayOrder();

            if (string.Equals(normalized, QuotaEntryKey.DefaultAccountId, StringComparison.Ordinal))
            {
                ClearLegacyFamilies([family]);
                SyncLegacyFieldsFromDefaultAccounts();
            }

            return true;
        }
    }

    /// <summary>
    /// 原子替换全部浏览器桥接账号并保留直连账号与既有展示顺序
    /// </summary>
    public IReadOnlyList<QuotaEntryKey> ReplaceBridgeAccounts(IReadOnlyList<QuotaAccountConfig> bridgeAccounts)
    {
        ArgumentNullException.ThrowIfNull(bridgeAccounts);

        lock (_mutationGate)
        {
            if (!_hasExplicitAccounts && HasAnyLegacyAccountData())
            {
                _accounts = MigrateLegacyAccounts();
            }

            IReadOnlyList<QuotaEntryKey> previousOrder = ResolveOrderedEntries(enabledOnly: false);
            var previousBridgeEntries = new List<QuotaEntryKey>();
            var previousBridgeSet = new HashSet<QuotaEntryKey>();
            var nonBridgeAccounts = new List<QuotaAccountConfig>();
            List<QuotaAccountConfig> currentAccounts = _accounts;

            foreach (QuotaAccountConfig? existing in currentAccounts)
            {
                if (existing is null || !Enum.IsDefined(existing.Family))
                {
                    continue;
                }

                if (!IsBridgeFamily(existing.Family))
                {
                    nonBridgeAccounts.Add(existing);
                    continue;
                }

                string accountId = QuotaEntryKey.NormalizeAccountId(existing.Id);
                List<QuotaProviderBinding>? existingProviders = existing.Providers;
                if (existingProviders is null)
                {
                    continue;
                }

                foreach (AiQuotaProviderKind kind in ProvidersOf(existing.Family))
                {
                    if (existingProviders.Exists(item => item is not null && item.Provider == kind))
                    {
                        QuotaEntryKey key = QuotaEntryKey.Create(accountId, kind);
                        if (previousBridgeSet.Add(key))
                        {
                            previousBridgeEntries.Add(key);
                        }
                    }
                }
            }

            var cleanedBridge = new List<QuotaAccountConfig>(Math.Min(bridgeAccounts.Count, MaxBridgeAccounts));
            var seenBridgeKeys = new HashSet<(QuotaAccountFamily Family, string Id)>();
            var newBridgeSet = new HashSet<QuotaEntryKey>();

            foreach (QuotaAccountConfig? raw in bridgeAccounts)
            {
                if (cleanedBridge.Count >= MaxBridgeAccounts)
                {
                    break;
                }

                if (raw is null || !IsBridgeFamily(raw.Family))
                {
                    continue;
                }

                QuotaAccountConfig? normalized = NormalizeAccount(raw);
                if (normalized is null || !seenBridgeKeys.Add((normalized.Family, normalized.Id)))
                {
                    continue;
                }

                cleanedBridge.Add(normalized);
                foreach (QuotaProviderBinding binding in normalized.Providers)
                {
                    newBridgeSet.Add(QuotaEntryKey.Create(normalized.Id, binding.Provider));
                }
            }

            var nextAccounts = new List<QuotaAccountConfig>(nonBridgeAccounts.Count + cleanedBridge.Count);
            nextAccounts.AddRange(nonBridgeAccounts);
            nextAccounts.AddRange(cleanedBridge);

            _accounts = nextAccounts;
            _hasExplicitAccounts = true;

            var nextOrder = new List<QuotaEntryKey>(previousOrder.Count + newBridgeSet.Count);
            var placed = new HashSet<QuotaEntryKey>();
            foreach (QuotaEntryKey entry in previousOrder)
            {
                if (IsEntryAttached(entry) && placed.Add(entry))
                {
                    nextOrder.Add(entry);
                }
            }

            foreach (QuotaEntryKey entry in ResolveOrderedEntries(enabledOnly: false))
            {
                if (placed.Add(entry))
                {
                    nextOrder.Add(entry);
                }
            }

            SetDisplayOrderCore(nextOrder);
            PruneHiddenOnIslandEntriesCore();
            ClearLegacyFamilies([QuotaAccountFamily.Google, QuotaAccountFamily.WorkBuddy, QuotaAccountFamily.DeepSeekWeb]);
            SyncLegacyFieldsFromDefaultAccounts();
            NormalizeFixedCarousel();

            var removed = new List<QuotaEntryKey>();
            foreach (QuotaEntryKey entry in previousBridgeEntries)
            {
                if (!newBridgeSet.Contains(entry))
                {
                    removed.Add(entry);
                }
            }

            return removed;
        }
    }

    public QuotaAccountConfig? FindAccountForEntry(QuotaEntryKey key)
    {
        if (!Enum.IsDefined(key.Provider))
        {
            return null;
        }

        return FindAccount(FamilyOf(key.Provider), QuotaEntryKey.NormalizeAccountId(key.AccountId));
    }

    public bool IsEntryAttached(QuotaEntryKey key)
        => FindBinding(key) is not null;

    public bool IsEntryEnabled(QuotaEntryKey key)
        => FindBinding(key)?.Enabled ?? false;

    /// <summary>
    /// 启停指定账号下的单个子服务条目
    /// </summary>
    public bool SetEntryEnabled(QuotaEntryKey key, bool enabled)
    {
        if (FindBinding(key) is not QuotaProviderBinding binding || binding.Enabled == enabled)
        {
            return false;
        }

        binding.Enabled = enabled;

        if (string.Equals(
            QuotaEntryKey.NormalizeAccountId(key.AccountId),
            QuotaEntryKey.DefaultAccountId,
            StringComparison.Ordinal))
        {
            SetLegacyEnabledField(key.Provider, enabled);
        }

        return true;
    }

    public string GetAccountLabel(QuotaEntryKey key)
    {
        if (!Enum.IsDefined(key.Provider))
        {
            return string.Empty;
        }

        if (FindAccountForEntry(key) is QuotaAccountConfig account)
        {
            string label = NormalizeLabel(account.Label);
            if (label.Length > 0)
            {
                return label;
            }
        }

        if (string.Equals(
            QuotaEntryKey.NormalizeAccountId(key.AccountId),
            QuotaEntryKey.DefaultAccountId,
            StringComparison.Ordinal))
        {
            return AiQuotaSettingsText.IsGoogleProvider(key.Provider)
                ? GetGoogleAccountLabel()
                : GetAccountLabel(key.Provider);
        }

        return string.Empty;
    }

    public string GetAccountLabel(string accountId)
        => FindAccount(accountId) is QuotaAccountConfig account
            ? NormalizeLabel(account.Label)
            : string.Empty;

    /// <summary>
    /// 解析用于界面区分展示的条目备注名
    /// </summary>
    public string GetEffectiveEntryLabel(QuotaEntryKey key)
    {
        if (!Enum.IsDefined(key.Provider))
        {
            return string.Empty;
        }

        string explicitLabel = GetAccountLabel(key);
        if (explicitLabel.Length > 0)
        {
            return explicitLabel;
        }

        QuotaAccountFamily family = FamilyOf(key.Provider);
        string normalizedId = QuotaEntryKey.NormalizeAccountId(key.AccountId);
        List<QuotaAccountConfig> currentAccounts = _accounts;
        List<QuotaAccountConfig> peers = [.. currentAccounts.Where(account => account is not null && account.Family == family)];

        if (peers.Count <= 1)
        {
            return string.Empty;
        }

        int index = peers.FindIndex(account =>
            string.Equals(QuotaEntryKey.NormalizeAccountId(account.Id), normalizedId, StringComparison.Ordinal));
        if (index < 0)
        {
            return string.Empty;
        }

        QuotaAccountConfig current = peers[index];
        if (family == QuotaAccountFamily.Google)
        {
            string masked = AiQuotaText.MaskEmail(current.GoogleEmail);
            if (masked.Length > 0)
            {
                return masked;
            }
        }

        return string.Create(CultureInfo.InvariantCulture, $"账号 {index + 1}");
    }

    /// <summary>
    /// 解析悬浮提示用的完整账号标识
    /// </summary>
    public string GetTooltipAccountLabel(QuotaEntryKey key)
    {
        if (!Enum.IsDefined(key.Provider))
        {
            return string.Empty;
        }

        QuotaAccountConfig? account = FindAccountForEntry(key);
        string label = GetAccountLabel(key);
        string email = account?.GoogleEmail?.Trim() ?? string.Empty;

        if (label.Length > 0 && email.Length > 0)
        {
            return string.Equals(label, email, StringComparison.OrdinalIgnoreCase)
                ? email
                : string.Concat(label, "（", email, "）");
        }

        if (email.Length > 0)
        {
            return email;
        }

        if (label.Length > 0)
        {
            return label;
        }

        QuotaAccountFamily family = FamilyOf(key.Provider);
        List<QuotaAccountConfig> currentAccounts = _accounts;
        List<QuotaAccountConfig> peers = [.. currentAccounts.Where(item => item is not null && item.Family == family)];
        if (peers.Count <= 1)
        {
            return string.Empty;
        }

        string normalizedId = QuotaEntryKey.NormalizeAccountId(key.AccountId);
        int index = peers.FindIndex(item =>
            string.Equals(QuotaEntryKey.NormalizeAccountId(item.Id), normalizedId, StringComparison.Ordinal));
        if (index < 0)
        {
            return string.Empty;
        }

        return family == QuotaAccountFamily.Google && peers[index].GoogleAuthUser is int authUser and >= 0
            ? string.Create(CultureInfo.InvariantCulture, $"登录顺序 {authUser + 1}")
            : string.Create(CultureInfo.InvariantCulture, $"账号 {index + 1}");
    }

    /// <summary>
    /// 检查条目是否在灵动岛隐藏
    /// </summary>
    public bool IsEntryHiddenOnIsland(QuotaEntryKey key)
        => Enum.IsDefined(key.Provider) && ContainsHiddenEntry(_hiddenOnIslandEntries, key);

    /// <summary>
    /// 检查条目是否已启用且在灵动岛显示
    /// </summary>
    public bool IsEntryVisibleOnIsland(QuotaEntryKey key)
        => IsEntryEnabled(key) && !IsEntryHiddenOnIsland(key);

    /// <summary>
    /// 设置条目在灵动岛的隐藏状态
    /// </summary>
    public bool SetEntryHiddenOnIsland(QuotaEntryKey key, bool hidden)
    {
        if (!Enum.IsDefined(key.Provider))
        {
            return false;
        }

        QuotaEntryKey normalized = QuotaEntryKey.Create(key.AccountId, key.Provider);
        lock (_mutationGate)
        {
            List<string> current = _hiddenOnIslandEntries;

            if (hidden)
            {
                if (!IsEntryAttached(normalized) || ContainsHiddenEntry(current, normalized))
                {
                    return false;
                }

                var next = new List<string>(current.Count + 1);
                next.AddRange(current);
                next.Add(normalized.ToStorageKey());
                _hiddenOnIslandEntries = next;
                return true;
            }

            if (current.Count == 0)
            {
                return false;
            }

            var remaining = new List<string>(current.Count);
            bool removed = false;
            foreach (string item in current)
            {
                if (QuotaEntryKey.TryParseStorageKey(item, out QuotaEntryKey parsed) && parsed == normalized)
                {
                    removed = true;
                    continue;
                }

                remaining.Add(item);
            }

            if (!removed)
            {
                return false;
            }

            _hiddenOnIslandEntries = remaining;
            return true;
        }
    }

    /// <summary>
    /// 解析已启用且未在灵动岛隐藏的有序条目列表
    /// </summary>
    public IReadOnlyList<QuotaEntryKey> ResolveIslandVisibleEntries()
    {
        IReadOnlyList<QuotaEntryKey> enabled = ResolveOrderedEntries(enabledOnly: true);
        List<string> hidden = _hiddenOnIslandEntries;
        if (hidden.Count == 0 || enabled.Count == 0)
        {
            return enabled;
        }

        var visible = new List<QuotaEntryKey>(enabled.Count);
        foreach (QuotaEntryKey key in enabled)
        {
            if (!ContainsHiddenEntry(hidden, key))
            {
                visible.Add(key);
            }
        }

        return visible;
    }

    private static bool ContainsHiddenEntry(List<string> hidden, QuotaEntryKey key)
    {
        if (hidden.Count == 0)
        {
            return false;
        }

        QuotaEntryKey normalized = QuotaEntryKey.Create(key.AccountId, key.Provider);
        return hidden.Exists(item =>
            QuotaEntryKey.TryParseStorageKey(item, out QuotaEntryKey parsed) && parsed == normalized);
    }

    /// <summary>
    /// 按自定义展示顺序解析全部或已启用的条目列表
    /// </summary>
    public IReadOnlyList<QuotaEntryKey> ResolveOrderedEntries(bool enabledOnly = false)
    {
        var allEntries = new List<QuotaEntryKey>();
        var entrySet = new HashSet<QuotaEntryKey>();

        List<QuotaAccountConfig> currentAccounts = _accounts;
        foreach (QuotaAccountConfig? account in currentAccounts)
        {
            List<QuotaProviderBinding>? providers = account?.Providers;
            if (account is null || !Enum.IsDefined(account.Family) || providers is null)
            {
                continue;
            }

            string accountId = QuotaEntryKey.NormalizeAccountId(account.Id);
            foreach (AiQuotaProviderKind kind in ProvidersOf(account.Family))
            {
                QuotaProviderBinding? binding = providers.Find(item => item is not null && item.Provider == kind);
                if (binding is null)
                {
                    continue;
                }

                QuotaEntryKey key = QuotaEntryKey.Create(accountId, kind);
                if (entrySet.Add(key))
                {
                    allEntries.Add(key);
                }
            }
        }

        var ordered = new List<QuotaEntryKey>(allEntries.Count);
        var placed = new HashSet<QuotaEntryKey>();
        List<string> displayOrder = _displayOrder;

        foreach (string raw in displayOrder)
        {
            if (!QuotaEntryKey.TryParseStorageKey(raw, out QuotaEntryKey parsed)
                || !entrySet.Contains(parsed)
                || !placed.Add(parsed))
            {
                continue;
            }

            if (!enabledOnly || IsEntryEnabled(parsed))
            {
                ordered.Add(parsed);
            }
        }

        foreach (QuotaEntryKey key in allEntries)
        {
            if (!placed.Add(key))
            {
                continue;
            }

            if (!enabledOnly || IsEntryEnabled(key))
            {
                ordered.Add(key);
            }
        }

        return ordered;
    }

    /// <summary>
    /// 写入自定义条目展示顺序
    /// </summary>
    public void SetDisplayOrder(IEnumerable<QuotaEntryKey> order)
    {
        ArgumentNullException.ThrowIfNull(order);

        lock (_mutationGate)
        {
            SetDisplayOrderCore(order);
        }
    }

    private void SetDisplayOrderCore(IEnumerable<QuotaEntryKey> order)
    {
        var next = new List<string>();
        var seen = new HashSet<QuotaEntryKey>();

        foreach (QuotaEntryKey item in order)
        {
            if (!Enum.IsDefined(item.Provider))
            {
                continue;
            }

            QuotaEntryKey normalized = QuotaEntryKey.Create(item.AccountId, item.Provider);
            if (!IsEntryAttached(normalized) || !seen.Add(normalized))
            {
                continue;
            }

            next.Add(normalized.ToStorageKey());
        }

        _displayOrder = next;
    }

    /// <summary>
    /// 按位移调整单个条目在展示顺序中的位置
    /// </summary>
    public bool MoveDisplayOrder(QuotaEntryKey key, int delta)
    {
        if (!Enum.IsDefined(key.Provider) || delta == 0)
        {
            return false;
        }

        QuotaEntryKey normalized = QuotaEntryKey.Create(key.AccountId, key.Provider);
        List<QuotaEntryKey> ordered = [.. ResolveOrderedEntries(enabledOnly: false)];
        int index = ordered.IndexOf(normalized);
        if (index < 0)
        {
            return false;
        }

        int target = Math.Clamp(index + delta, 0, ordered.Count - 1);
        if (target == index)
        {
            return false;
        }

        ordered.RemoveAt(index);
        ordered.Insert(target, normalized);
        SetDisplayOrder(ordered);
        return true;
    }

    /// <summary>
    /// 解析固定轮播目标条目
    /// </summary>
    public QuotaEntryKey? ResolveFixedCarouselEntry()
    {
        if (QuotaEntryKey.TryParseStorageKey(FixedCarouselEntry, out QuotaEntryKey parsed))
        {
            return parsed;
        }

        return Enum.IsDefined(_fixedCarouselProvider)
            ? QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, _fixedCarouselProvider)
            : null;
    }

    /// <summary>
    /// 设置固定轮播目标条目
    /// </summary>
    public void SetFixedCarouselEntry(QuotaEntryKey key)
    {
        if (!Enum.IsDefined(key.Provider))
        {
            return;
        }

        QuotaEntryKey normalized = QuotaEntryKey.Create(key.AccountId, key.Provider);
        FixedCarouselEntry = normalized.ToStorageKey();
        _fixedCarouselProvider = normalized.Provider;
    }

    public bool IsProviderEnabled(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => _geminiWebEnabled,
        AiQuotaProviderKind.WorkBuddy => _workBuddyEnabled,
        AiQuotaProviderKind.OpenCodeGo => _openCodeGoEnabled,
        AiQuotaProviderKind.AntigravityWeb => _antigravityWebEnabled,
        AiQuotaProviderKind.DeepSeekWeb => _deepSeekWebEnabled,
        AiQuotaProviderKind.StitchWeb => _stitchWebEnabled,
        AiQuotaProviderKind.GoogleFlowWeb or AiQuotaProviderKind.AiStudioBillingWeb =>
            IsEntryEnabled(QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, kind)),
        _ => false,
    };

    public bool SetProviderEnabled(AiQuotaProviderKind kind, bool enabled)
    {
        if (IsProviderEnabled(kind) == enabled)
        {
            return false;
        }

        switch (kind)
        {
            case AiQuotaProviderKind.GeminiWeb: GeminiWebEnabled = enabled; break;
            case AiQuotaProviderKind.WorkBuddy: WorkBuddyEnabled = enabled; break;
            case AiQuotaProviderKind.OpenCodeGo: OpenCodeGoEnabled = enabled; break;
            case AiQuotaProviderKind.AntigravityWeb: AntigravityWebEnabled = enabled; break;
            case AiQuotaProviderKind.DeepSeekWeb: DeepSeekWebEnabled = enabled; break;
            case AiQuotaProviderKind.StitchWeb: StitchWebEnabled = enabled; break;
            case AiQuotaProviderKind.GoogleFlowWeb:
            case AiQuotaProviderKind.AiStudioBillingWeb:
                SyncDefaultAccountEnabled(kind, enabled);
                break;
            default: return false;
        }

        return true;
    }

    public bool IsProviderAttached(AiQuotaProviderKind kind)
        => Enum.IsDefined(kind)
            && (_hasExplicitAccounts
                ? IsEntryAttached(QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, kind))
                : AttachedProviders.Contains(kind.ToString(), StringComparer.Ordinal));

    public bool AttachProvider(AiQuotaProviderKind kind)
    {
        if (!Enum.IsDefined(kind) || IsProviderAttached(kind))
        {
            return false;
        }

        AttachedProviders.Add(kind.ToString());
        EnsureDefaultAccountBinding(kind, enabled: IsProviderEnabled(kind));
        return true;
    }

    public bool DetachProvider(AiQuotaProviderKind kind)
    {
        if (!Enum.IsDefined(kind))
        {
            return false;
        }

        bool removed = AttachedProviders.Remove(kind.ToString());
        removed |= RemoveDefaultAccountBinding(kind);

        if (removed)
        {
            SetLegacyEnabledField(kind, false);
            PruneDisplayOrder();
        }

        return removed;
    }

    public string GetAccountLabel(AiQuotaProviderKind kind)
    {
        if (!Enum.IsDefined(kind))
        {
            return string.Empty;
        }

        if (!AiQuotaSettingsText.IsGoogleProvider(kind)
            && FindAccount(FamilyOf(kind), QuotaEntryKey.DefaultAccountId) is QuotaAccountConfig account)
        {
            string accountLabel = NormalizeLabel(account.Label);
            if (accountLabel.Length > 0)
            {
                return accountLabel;
            }
        }

        return ReadLabel(kind.ToString());
    }

    public void SetAccountLabel(AiQuotaProviderKind kind, string? label)
    {
        if (!Enum.IsDefined(kind))
        {
            return;
        }

        WriteLabel(kind.ToString(), label);

        if (FindAccount(FamilyOf(kind), QuotaEntryKey.DefaultAccountId) is QuotaAccountConfig account)
        {
            account.Label = NormalizeLabel(label);
        }
    }

    public bool HasAnyAttachedGoogleProvider() => AiQuotaSettingsText.GoogleProviders.Any(IsProviderAttached);

    public bool HasAnyEnabledGoogleProvider() => AiQuotaSettingsText.GoogleProviders.Any(IsProviderEnabled);

    /// <summary>
    /// 读取 Google 家族共享备注
    /// </summary>
    public string GetGoogleAccountLabel()
    {
        if (FindAccount(QuotaAccountFamily.Google, QuotaEntryKey.DefaultAccountId) is QuotaAccountConfig account)
        {
            string accountLabel = NormalizeLabel(account.Label);
            if (accountLabel.Length > 0)
            {
                return accountLabel;
            }
        }

        string shared = ReadLabel(GoogleAccountLabelKey);
        if (shared.Length > 0)
        {
            return shared;
        }

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            string label = ReadLabel(kind.ToString());
            if (label.Length > 0)
            {
                return label;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// 写入 Google 家族共享备注
    /// </summary>
    public void SetGoogleAccountLabel(string? label)
    {
        WriteLabel(GoogleAccountLabelKey, label);

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            AccountLabels.Remove(kind.ToString());
        }

        if (FindAccount(QuotaAccountFamily.Google, QuotaEntryKey.DefaultAccountId) is QuotaAccountConfig account)
        {
            account.Label = NormalizeLabel(label);
        }
    }

    /// <summary>
    /// 批量启停已接入 Google 子产品
    /// </summary>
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

    public bool DetachAllGoogleProviders()
    {
        bool changed = false;

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            changed |= SetProviderEnabled(kind, false);
            changed |= DetachProvider(kind);
            changed |= AccountLabels.Remove(kind.ToString());
        }

        changed |= RemoveAccount(QuotaAccountFamily.Google, QuotaEntryKey.DefaultAccountId);
        changed |= AccountLabels.Remove(GoogleAccountLabelKey);
        return changed;
    }

    internal void Normalize()
    {
        if (!Enum.IsDefined(CapsuleDisplayMode))
        {
            CapsuleDisplayMode = AiQuotaCapsuleDisplayMode.SingleCarousel;
        }

        if (!Enum.IsDefined(CarouselMode))
        {
            CarouselMode = AiQuotaCarouselMode.OnLatestRefresh;
        }

        AttachedProviders ??= [];

        if (AccountLabels is null)
        {
            AccountLabels = [];
        }
        else
        {
            foreach (string key in AccountLabels.Keys.ToArray())
            {
                WriteLabel(key, AccountLabels[key]);
            }
        }

        // 仅在尚未显式配置多账号列表且旧单账号字段存在数据时执行迁移，避免清空账号后被旧字段重新激活。
        if (!_hasExplicitAccounts && HasAnyLegacyAccountData())
        {
            _accounts = MigrateLegacyAccounts();
        }

        _accounts = NormalizeAccountList(_accounts);
        _hasExplicitAccounts |= _accounts.Count > 0;

        NormalizeFixedCarousel();
        PruneDisplayOrder();
        SyncLegacyFieldsFromDefaultAccounts();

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

        if (BridgePort is < MinBridgePort or > MaxBridgePort)
        {
            BridgePort = DefaultBridgePort;
        }
    }

    private QuotaProviderBinding? FindBinding(QuotaEntryKey key)
    {
        List<QuotaProviderBinding>? providers = FindAccountForEntry(key)?.Providers;
        if (providers is null)
        {
            return null;
        }

        return providers.Find(binding => binding is not null && binding.Provider == key.Provider);
    }

    private void SyncDefaultAccountEnabled(AiQuotaProviderKind kind, bool enabled)
    {
        lock (_mutationGate)
        {
            QuotaAccountFamily family = FamilyOf(kind);
            QuotaAccountConfig? account = FindAccount(family, QuotaEntryKey.DefaultAccountId);

            if (account is null)
            {
                if (!enabled)
                {
                    return;
                }

                account = new QuotaAccountConfig
                {
                    Id = QuotaEntryKey.DefaultAccountId,
                    Family = family,
                    Label = family == QuotaAccountFamily.Google ? ReadGoogleLegacyLabel() : ReadLabel(kind.ToString()),
                    Providers = [new QuotaProviderBinding { Provider = kind, Enabled = true }],
                };
                _accounts = [.. _accounts, account];
                return;
            }

            List<QuotaProviderBinding> currentProviders = account.Providers ?? [];
            int index = currentProviders.FindIndex(item => item is not null && item.Provider == kind);
            if (index >= 0)
            {
                List<QuotaProviderBinding> nextProviders = [.. currentProviders];
                nextProviders[index] = new QuotaProviderBinding { Provider = kind, Enabled = enabled };
                account.Providers = nextProviders;
                return;
            }

            if (enabled)
            {
                account.Providers = [.. currentProviders, new QuotaProviderBinding { Provider = kind, Enabled = true }];
            }
        }
    }

    private void EnsureDefaultAccountBinding(AiQuotaProviderKind kind, bool enabled)
    {
        lock (_mutationGate)
        {
            QuotaAccountFamily family = FamilyOf(kind);
            QuotaAccountConfig? account = FindAccount(family, QuotaEntryKey.DefaultAccountId);

            if (account is null)
            {
                account = new QuotaAccountConfig
                {
                    Id = QuotaEntryKey.DefaultAccountId,
                    Family = family,
                    Label = family == QuotaAccountFamily.Google ? ReadGoogleLegacyLabel() : ReadLabel(kind.ToString()),
                    Providers = [new QuotaProviderBinding { Provider = kind, Enabled = enabled }],
                };
                _accounts = [.. _accounts, account];
                return;
            }

            List<QuotaProviderBinding> currentProviders = account.Providers ?? [];
            if (!currentProviders.Exists(item => item is not null && item.Provider == kind))
            {
                account.Providers = [.. currentProviders, new QuotaProviderBinding { Provider = kind, Enabled = enabled }];
            }
        }
    }

    private bool RemoveDefaultAccountBinding(AiQuotaProviderKind kind)
    {
        lock (_mutationGate)
        {
            QuotaAccountFamily family = FamilyOf(kind);
            QuotaAccountConfig? account = FindAccount(family, QuotaEntryKey.DefaultAccountId);
            List<QuotaProviderBinding>? currentProviders = account?.Providers;
            if (account is null || currentProviders is null)
            {
                return false;
            }

            var nextProviders = new List<QuotaProviderBinding>(currentProviders.Count);
            bool removed = false;
            foreach (QuotaProviderBinding? binding in currentProviders)
            {
                if (binding is null || binding.Provider == kind)
                {
                    removed = true;
                    continue;
                }

                nextProviders.Add(binding);
            }

            if (!removed)
            {
                return false;
            }

            if (nextProviders.Count == 0)
            {
                List<QuotaAccountConfig> next = [.. _accounts];
                next.Remove(account);
                _accounts = next;
            }
            else
            {
                account.Providers = nextProviders;
            }

            return true;
        }
    }

    private bool HasAnyLegacyAccountData()
    {
        foreach (AiQuotaProviderKind kind in Enum.GetValues<AiQuotaProviderKind>())
        {
            if (IsProviderEnabled(kind))
            {
                return true;
            }

            if (AttachedProviders.Contains(kind.ToString(), StringComparer.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private List<QuotaAccountConfig> MigrateLegacyAccounts()
    {
        var migrated = new List<QuotaAccountConfig>();
        var googleBindings = new List<QuotaProviderBinding>();

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            bool enabled = IsProviderEnabled(kind);
            bool attached = enabled || AttachedProviders.Contains(kind.ToString(), StringComparer.Ordinal);
            if (attached)
            {
                googleBindings.Add(new QuotaProviderBinding { Provider = kind, Enabled = enabled });
            }
        }

        if (googleBindings.Count > 0)
        {
            migrated.Add(new QuotaAccountConfig
            {
                Id = QuotaEntryKey.DefaultAccountId,
                Family = QuotaAccountFamily.Google,
                Label = ReadGoogleLegacyLabel(),
                Providers = googleBindings,
            });
        }

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.ProviderDisplayOrder)
        {
            if (AiQuotaSettingsText.IsGoogleProvider(kind))
            {
                continue;
            }

            bool enabled = IsProviderEnabled(kind);
            bool attached = enabled || AttachedProviders.Contains(kind.ToString(), StringComparer.Ordinal);
            if (!attached)
            {
                continue;
            }

            migrated.Add(new QuotaAccountConfig
            {
                Id = QuotaEntryKey.DefaultAccountId,
                Family = FamilyOf(kind),
                Label = ReadLabel(kind.ToString()),
                Providers = [new QuotaProviderBinding { Provider = kind, Enabled = enabled }],
            });
        }

        return migrated;
    }

    private static List<QuotaAccountConfig> NormalizeAccountList(List<QuotaAccountConfig>? rawAccounts)
    {
        if (rawAccounts is null || rawAccounts.Count == 0)
        {
            return [];
        }

        var result = new List<QuotaAccountConfig>(rawAccounts.Count);
        var seenKeys = new HashSet<(QuotaAccountFamily Family, string Id)>();

        foreach (QuotaAccountConfig? raw in rawAccounts)
        {
            if (raw is null)
            {
                continue;
            }

            QuotaAccountConfig? normalized = NormalizeAccount(raw);
            if (normalized is null)
            {
                continue;
            }

            if (!seenKeys.Add((normalized.Family, normalized.Id)))
            {
                continue;
            }

            result.Add(normalized);
        }

        return result;
    }

    private static QuotaAccountConfig? NormalizeAccount(QuotaAccountConfig account)
    {
        if (!Enum.IsDefined(account.Family))
        {
            return null;
        }

        IReadOnlyList<AiQuotaProviderKind> allowed = ProvidersOf(account.Family);
        var bindings = new List<QuotaProviderBinding>(allowed.Count);

        if (account.Providers is not null)
        {
            foreach (AiQuotaProviderKind kind in allowed)
            {
                QuotaProviderBinding? matched = account.Providers.Find(item => item is not null && item.Provider == kind);
                if (matched is not null)
                {
                    bindings.Add(new QuotaProviderBinding { Provider = kind, Enabled = matched.Enabled });
                }
            }
        }

        if (bindings.Count == 0)
        {
            return null;
        }

        bool isGoogle = account.Family == QuotaAccountFamily.Google;

        return new QuotaAccountConfig
        {
            Id = QuotaEntryKey.NormalizeAccountId(account.Id),
            Family = account.Family,
            Label = NormalizeLabel(account.Label),
            GoogleEmail = isGoogle ? NormalizeGoogleEmail(account.GoogleEmail) : null,
            GoogleAuthUser = isGoogle ? NormalizeGoogleAuthUser(account.GoogleAuthUser) : null,
            AvatarUrl = isGoogle ? QuotaAccountConfig.NormalizeAvatarUrl(account.AvatarUrl) : null,
            Providers = bindings,
        };
    }

    private void NormalizeFixedCarousel()
    {
        if (!string.IsNullOrWhiteSpace(FixedCarouselEntry))
        {
            if (QuotaEntryKey.TryParseStorageKey(FixedCarouselEntry, out QuotaEntryKey parsed))
            {
                FixedCarouselEntry = parsed.ToStorageKey();
                _fixedCarouselProvider = parsed.Provider;
            }
            else
            {
                FixedCarouselEntry = null;
            }
        }
        else if (Enum.IsDefined(_fixedCarouselProvider))
        {
            FixedCarouselEntry = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, _fixedCarouselProvider).ToStorageKey();
        }
        else
        {
            FixedCarouselEntry = null;
        }

        if (!Enum.IsDefined(_fixedCarouselProvider))
        {
            _fixedCarouselProvider = AiQuotaProviderKind.GeminiWeb;
        }
    }

    private void PruneDisplayOrder()
    {
        lock (_mutationGate)
        {
            List<string> currentOrder = _displayOrder;
            if (currentOrder.Count > 0)
            {
                var next = new List<string>(currentOrder.Count);
                var seen = new HashSet<QuotaEntryKey>();

                foreach (string raw in currentOrder)
                {
                    if (!QuotaEntryKey.TryParseStorageKey(raw, out QuotaEntryKey parsed)
                        || !IsEntryAttached(parsed)
                        || !seen.Add(parsed))
                    {
                        continue;
                    }

                    next.Add(parsed.ToStorageKey());
                }

                _displayOrder = next;
            }

            PruneHiddenOnIslandEntriesCore();
        }
    }

    private void PruneHiddenOnIslandEntries()
    {
        lock (_mutationGate)
        {
            PruneHiddenOnIslandEntriesCore();
        }
    }

    private void PruneHiddenOnIslandEntriesCore()
    {
        List<string> current = _hiddenOnIslandEntries;
        if (current.Count == 0)
        {
            return;
        }

        var next = new List<string>(current.Count);
        var seen = new HashSet<QuotaEntryKey>();

        foreach (string raw in current)
        {
            if (!QuotaEntryKey.TryParseStorageKey(raw, out QuotaEntryKey parsed)
                || !IsEntryAttached(parsed)
                || !seen.Add(parsed))
            {
                continue;
            }

            next.Add(parsed.ToStorageKey());
        }

        _hiddenOnIslandEntries = next;
    }

    private void SyncLegacyFieldsFromDefaultAccounts()
    {
        var attached = new List<string>();

        foreach (AiQuotaProviderKind kind in Enum.GetValues<AiQuotaProviderKind>())
        {
            QuotaEntryKey key = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, kind);
            bool isAttached = IsEntryAttached(key);
            bool isEnabled = IsEntryEnabled(key);

            SetLegacyEnabledField(kind, isEnabled);
            if (isAttached)
            {
                attached.Add(kind.ToString());
            }
        }

        AttachedProviders = attached;

        if (FindAccount(QuotaAccountFamily.Google, QuotaEntryKey.DefaultAccountId) is QuotaAccountConfig googleDefault)
        {
            WriteLabel(GoogleAccountLabelKey, googleDefault.Label);
            foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
            {
                AccountLabels.Remove(kind.ToString());
            }
        }

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.ProviderDisplayOrder)
        {
            if (AiQuotaSettingsText.IsGoogleProvider(kind))
            {
                continue;
            }

            if (FindAccount(FamilyOf(kind), QuotaEntryKey.DefaultAccountId) is QuotaAccountConfig defaultAccount)
            {
                WriteLabel(kind.ToString(), defaultAccount.Label);
            }
        }
    }

    private void ClearLegacyFamilies(IEnumerable<QuotaAccountFamily> families)
    {
        foreach (QuotaAccountFamily family in families)
        {
            foreach (AiQuotaProviderKind kind in ProvidersOf(family))
            {
                SetLegacyEnabledField(kind, false);
                AttachedProviders.Remove(kind.ToString());
                AccountLabels.Remove(kind.ToString());
            }

            if (family == QuotaAccountFamily.Google)
            {
                AccountLabels.Remove(GoogleAccountLabelKey);
            }
        }
    }

    private void SetLegacyEnabledField(AiQuotaProviderKind kind, bool enabled)
    {
        switch (kind)
        {
            case AiQuotaProviderKind.GeminiWeb: _geminiWebEnabled = enabled; break;
            case AiQuotaProviderKind.WorkBuddy: _workBuddyEnabled = enabled; break;
            case AiQuotaProviderKind.OpenCodeGo: _openCodeGoEnabled = enabled; break;
            case AiQuotaProviderKind.AntigravityWeb: _antigravityWebEnabled = enabled; break;
            case AiQuotaProviderKind.DeepSeekWeb: _deepSeekWebEnabled = enabled; break;
            case AiQuotaProviderKind.StitchWeb: _stitchWebEnabled = enabled; break;
            default: break;
        }
    }

    private string ReadGoogleLegacyLabel()
    {
        string shared = ReadLabel(GoogleAccountLabelKey);
        if (shared.Length > 0)
        {
            return shared;
        }

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            string label = ReadLabel(kind.ToString());
            if (label.Length > 0)
            {
                return label;
            }
        }

        return string.Empty;
    }

    private string ReadLabel(string key)
        => AccountLabels.TryGetValue(key, out string? label) ? NormalizeLabel(label) : string.Empty;

    private void WriteLabel(string key, string? label)
    {
        string normalized = NormalizeLabel(label);
        if (normalized.Length == 0)
        {
            AccountLabels.Remove(key);
            return;
        }

        AccountLabels[key] = normalized;
    }

    private static string NormalizeLabel(string? label)
    {
        string trimmed = label?.Trim() ?? string.Empty;
        return trimmed.Length > MaxAccountLabelLength
            ? trimmed[..MaxAccountLabelLength]
            : trimmed;
    }

    private static string? NormalizeGoogleEmail(string? email)
    {
        string trimmed = email?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return null;
        }

        return trimmed.Length > QuotaAccountConfig.MaxGoogleEmailLength
            ? trimmed[..QuotaAccountConfig.MaxGoogleEmailLength]
            : trimmed;
    }

    private static int? NormalizeGoogleAuthUser(int? authUser)
        => authUser is >= QuotaAccountConfig.MinGoogleAuthUser and <= QuotaAccountConfig.MaxGoogleAuthUser
            ? authUser
            : null;
}
