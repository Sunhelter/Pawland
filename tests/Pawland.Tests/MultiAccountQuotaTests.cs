using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Forms;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 多账号模型用量配置、自定义排序、凭据槽位、调度、轮播与布局的单元测试
/// </summary>
public sealed class MultiAccountQuotaTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 10, 30, 0, TimeSpan.FromHours(8));

    private readonly string _directory;
    private readonly string _settingsPath;
    private readonly string _cachePath;

    public MultiAccountQuotaTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _settingsPath = Path.Combine(_directory, "settings.json");
        _cachePath = Path.Combine(_directory, "ai-quota-cache.json");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清理失败不影响测试结论。
        }
    }

    [Fact]
    public void QuotaEntryKey_NormalizesAndParsesStorageKey()
    {
        Assert.Equal(QuotaEntryKey.DefaultAccountId, QuotaEntryKey.NormalizeAccountId(null));
        Assert.Equal(QuotaEntryKey.DefaultAccountId, QuotaEntryKey.NormalizeAccountId("   "));
        Assert.Equal(QuotaEntryKey.DefaultAccountId, QuotaEntryKey.NormalizeAccountId("@@@"));
        Assert.Equal("acc_01-AZ", QuotaEntryKey.NormalizeAccountId("  acc_01-AZ!@#  "));

        string longId = new('a', 40);
        Assert.Equal(QuotaEntryKey.MaxAccountIdLength, QuotaEntryKey.NormalizeAccountId(longId).Length);

        QuotaEntryKey key = QuotaEntryKey.Create(" acc_work ", AiQuotaProviderKind.GeminiWeb);
        Assert.Equal("acc_work", key.AccountId);
        Assert.Equal("acc_work:GeminiWeb", key.ToStorageKey());

        Assert.True(QuotaEntryKey.TryParseStorageKey("acc_work:geminiweb", out QuotaEntryKey parsed));
        Assert.Equal(key, parsed);

        // 拒绝数字枚举值、多余冒号及非法账号字符。
        Assert.False(QuotaEntryKey.TryParseStorageKey("default:0", out _));
        Assert.False(QuotaEntryKey.TryParseStorageKey("a:b:GeminiWeb", out _));
        Assert.False(QuotaEntryKey.TryParseStorageKey("a b:GeminiWeb", out _));
        Assert.False(QuotaEntryKey.TryParseStorageKey(":GeminiWeb", out _));
        Assert.False(QuotaEntryKey.TryParseStorageKey("default:UnknownProvider", out _));
    }

    [Fact]
    public void Load_LegacySingleAccountJson_MigratesToAccountsAndFixedEntry()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "version": 1,
              "island": {
                "aiQuota": {
                  "geminiWebEnabled": true,
                  "antigravityWebEnabled": false,
                  "stitchWebEnabled": true,
                  "openCodeGoEnabled": true,
                  "attachedProviders": ["GeminiWeb", "AntigravityWeb", "StitchWeb", "OpenCodeGo"],
                  "accountLabels": {
                    "Google": "主力账号",
                    "OpenCodeGo": "研发 Key"
                  },
                  "fixedCarouselProvider": "OpenCodeGo"
                }
              }
            }
            """);

        var store = new JsonSettingsStore(_settingsPath);
        AiQuotaSettings quota = store.Load().Island.AiQuota;

        Assert.Equal(2, quota.Accounts.Count);

        QuotaAccountConfig google = Assert.Single(quota.GetAccounts(QuotaAccountFamily.Google));
        Assert.Equal(QuotaEntryKey.DefaultAccountId, google.Id);
        Assert.Equal("主力账号", google.Label);
        Assert.Equal(
            [AiQuotaProviderKind.GeminiWeb, AiQuotaProviderKind.AntigravityWeb, AiQuotaProviderKind.StitchWeb],
            google.Providers.Select(item => item.Provider));
        Assert.True(quota.IsEntryEnabled(QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.GeminiWeb)));
        Assert.False(quota.IsEntryEnabled(QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.AntigravityWeb)));
        Assert.True(quota.IsEntryEnabled(QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.StitchWeb)));

        QuotaAccountConfig openCode = Assert.Single(quota.GetAccounts(QuotaAccountFamily.OpenCodeGo));
        Assert.Equal(QuotaEntryKey.DefaultAccountId, openCode.Id);
        Assert.Equal("研发 Key", openCode.Label);
        Assert.True(quota.IsEntryEnabled(QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.OpenCodeGo)));

        Assert.Equal("default:OpenCodeGo", quota.FixedCarouselEntry);
        Assert.Equal(
            QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.OpenCodeGo),
            quota.ResolveFixedCarouselEntry());
    }

    [Fact]
    public void MultiAccountConfig_RoundTripsAndIsolatesSwitchesLabelsAndSecretSlots()
    {
        var store = new JsonSettingsStore(_settingsPath);
        var settings = new PawlandSettings();
        AiQuotaSettings quota = settings.Island.AiQuota;

        string googleWorkId = quota.CreateAccountId();
        string openCodeSecondId = quota.CreateAccountId();
        Assert.NotEqual(googleWorkId, openCodeSecondId);
        Assert.StartsWith("acc_", googleWorkId, StringComparison.Ordinal);

        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = QuotaEntryKey.DefaultAccountId,
            Family = QuotaAccountFamily.Google,
            Label = "个人号",
            GoogleEmail = "personal@example.com",
            GoogleAuthUser = 0,
            Providers =
            [
                new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true },
                new QuotaProviderBinding { Provider = AiQuotaProviderKind.AntigravityWeb, Enabled = false },
            ],
        });

        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = googleWorkId,
            Family = QuotaAccountFamily.Google,
            Label = string.Empty,
            GoogleEmail = "work@example.com",
            GoogleAuthUser = 1,
            Providers =
            [
                new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true },
                new QuotaProviderBinding { Provider = AiQuotaProviderKind.StitchWeb, Enabled = true },
            ],
        });

        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = QuotaEntryKey.DefaultAccountId,
            Family = QuotaAccountFamily.OpenCodeGo,
            Label = "主力 Key",
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.OpenCodeGo, Enabled = true }],
        });

        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = openCodeSecondId,
            Family = QuotaAccountFamily.OpenCodeGo,
            Label = string.Empty,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.OpenCodeGo, Enabled = true }],
        });

        store.Save(settings);
        AiQuotaSettings reloaded = store.Load().Island.AiQuota;

        Assert.Equal(2, reloaded.GetAccounts(QuotaAccountFamily.Google).Count);
        Assert.Equal(2, reloaded.GetAccounts(QuotaAccountFamily.OpenCodeGo).Count);

        // 独立开关互不干扰。
        QuotaEntryKey workGemini = QuotaEntryKey.Create(googleWorkId, AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey defaultGemini = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.GeminiWeb);
        Assert.True(reloaded.SetEntryEnabled(workGemini, false));
        Assert.False(reloaded.IsEntryEnabled(workGemini));
        Assert.True(reloaded.IsEntryEnabled(defaultGemini));
        Assert.True(reloaded.GeminiWebEnabled);

        // 有效展示名：有备注取备注，无备注时 Google 优先脱敏邮箱，其余按同家族序号区分。
        Assert.Equal("个人号", reloaded.GetEffectiveEntryLabel(defaultGemini));
        Assert.Equal("wo***@example.com", reloaded.GetEffectiveEntryLabel(workGemini));
        Assert.Equal("主力 Key", reloaded.GetEffectiveEntryLabel(QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.OpenCodeGo)));
        Assert.Equal("账号 2", reloaded.GetEffectiveEntryLabel(QuotaEntryKey.Create(openCodeSecondId, AiQuotaProviderKind.OpenCodeGo)));

        // OpenCode Go 凭据槽位按账号严格隔离。
        Assert.Equal(SecretSlots.OpenCodeGoApiKey, SecretSlots.OpenCodeGoApiKeyFor(null));
        Assert.Equal(SecretSlots.OpenCodeGoApiKey, SecretSlots.OpenCodeGoApiKeyFor(QuotaEntryKey.DefaultAccountId));
        string secondSlot = SecretSlots.OpenCodeGoApiKeyFor(openCodeSecondId);
        Assert.Equal($"{SecretSlots.OpenCodeGoApiKey}.{openCodeSecondId}", secondSlot);
        Assert.True(SecretSlots.IsValid(secondSlot));

        // 单账号未填备注时返回空串。
        var single = new AiQuotaSettings();
        single.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = QuotaEntryKey.DefaultAccountId,
            Family = QuotaAccountFamily.Google,
            GoogleEmail = "solo@example.com",
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
        });
        Assert.Equal(
            string.Empty,
            single.GetEffectiveEntryLabel(QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.GeminiWeb)));
    }

    [Fact]
    public void Normalize_SanitizesAccountsRemovesEmptyAndFiltersForeignProviders()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "version": 1,
              "island": {
                "aiQuota": {
                  "accounts": [
                    {
                      "id": "acc_alpha",
                      "family": "Google",
                      "label": "  超长备注测试超过二十四个字符将被安全截断在这里用于验证上限  ",
                      "googleEmail": "  alpha@example.com  ",
                      "googleAuthUser": 120,
                      "providers": [
                        { "provider": "GeminiWeb", "enabled": true },
                        { "provider": "OpenCodeGo", "enabled": true }
                      ]
                    },
                    {
                      "id": "acc_alpha",
                      "family": "Google",
                      "label": "重复项应丢弃",
                      "providers": [
                        { "provider": "StitchWeb", "enabled": true }
                      ]
                    },
                    {
                      "id": "acc_empty",
                      "family": "OpenCodeGo",
                      "providers": [
                        { "provider": "GeminiWeb", "enabled": true }
                      ]
                    },
                    {
                      "id": "acc_beta",
                      "family": "OpenCodeGo",
                      "googleEmail": "should-clear@example.com",
                      "googleAuthUser": 2,
                      "providers": [
                        { "provider": "OpenCodeGo", "enabled": true }
                      ]
                    }
                  ],
                  "fixedCarouselEntry": "invalid-entry"
                }
              }
            }
            """);

        var store = new JsonSettingsStore(_settingsPath);
        AiQuotaSettings quota = store.Load().Island.AiQuota;

        Assert.Equal(2, quota.Accounts.Count);

        QuotaAccountConfig alpha = Assert.IsType<QuotaAccountConfig>(quota.FindAccount("acc_alpha"));
        Assert.Equal(AiQuotaSettings.MaxAccountLabelLength, alpha.Label.Length);
        Assert.Equal("alpha@example.com", alpha.GoogleEmail);
        Assert.Null(alpha.GoogleAuthUser);
        Assert.Equal([AiQuotaProviderKind.GeminiWeb], alpha.Providers.Select(item => item.Provider));

        QuotaAccountConfig beta = Assert.IsType<QuotaAccountConfig>(quota.FindAccount("acc_beta"));
        Assert.Null(beta.GoogleEmail);
        Assert.Null(beta.GoogleAuthUser);

        Assert.Null(quota.FindAccount("acc_empty"));
        Assert.Null(quota.FixedCarouselEntry);
    }

    [Fact]
    public void DisplayOrder_SupportsMoveAppendPruneAndEnabledFilter()
    {
        var quota = new AiQuotaSettings();

        QuotaEntryKey googleGemini = QuotaEntryKey.Create("acc_g1", AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey googleStitch = QuotaEntryKey.Create("acc_g1", AiQuotaProviderKind.StitchWeb);
        QuotaEntryKey openCode = QuotaEntryKey.Create("acc_o1", AiQuotaProviderKind.OpenCodeGo);
        QuotaEntryKey workBuddy = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.WorkBuddy);

        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_g1",
            Family = QuotaAccountFamily.Google,
            Providers =
            [
                new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true },
                new QuotaProviderBinding { Provider = AiQuotaProviderKind.StitchWeb, Enabled = false },
            ],
        });
        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_o1",
            Family = QuotaAccountFamily.OpenCodeGo,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.OpenCodeGo, Enabled = true }],
        });

        Assert.Equal([googleGemini, googleStitch, openCode], quota.ResolveOrderedEntries());
        Assert.Equal([googleGemini, openCode], quota.ResolveOrderedEntries(enabledOnly: true));

        // 移动条目：将 OpenCodeGo 移到首位。
        Assert.True(quota.MoveDisplayOrder(openCode, -2));
        Assert.Equal([openCode, googleGemini, googleStitch], quota.ResolveOrderedEntries());
        Assert.False(quota.MoveDisplayOrder(openCode, -1));

        // 新接入条目未出现在 DisplayOrder 中，自动追加在末尾。
        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = QuotaEntryKey.DefaultAccountId,
            Family = QuotaAccountFamily.WorkBuddy,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.WorkBuddy, Enabled = true }],
        });
        Assert.Equal([openCode, googleGemini, googleStitch, workBuddy], quota.ResolveOrderedEntries());
        Assert.Equal([openCode, googleGemini, workBuddy], quota.ResolveOrderedEntries(enabledOnly: true));

        // 删除账号自动清理 DisplayOrder 中已失效条目。
        Assert.True(quota.RemoveAccount("acc_g1"));
        Assert.Equal([openCode, workBuddy], quota.ResolveOrderedEntries());
        Assert.DoesNotContain(quota.DisplayOrder, item => item.StartsWith("acc_g1:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CapsuleService_RefreshesMultipleOpenCodeAccountsConcurrentlyWithIsolatedKeys()
    {
        var settings = new AiQuotaSettings();
        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = QuotaEntryKey.DefaultAccountId,
            Family = QuotaAccountFamily.OpenCodeGo,
            Label = "主账号",
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.OpenCodeGo, Enabled = true }],
        });
        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_second",
            Family = QuotaAccountFamily.OpenCodeGo,
            Label = "团队账号",
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.OpenCodeGo, Enabled = true }],
        });

        QuotaEntryKey firstKey = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.OpenCodeGo);
        QuotaEntryKey secondKey = QuotaEntryKey.Create("acc_second", AiQuotaProviderKind.OpenCodeGo);
        settings.SetDisplayOrder([secondKey, firstKey]);

        var secrets = new InMemorySecretStore();
        secrets.WriteString(SecretSlots.OpenCodeGoApiKeyFor(firstKey.AccountId), "oc_sk_first");
        secrets.WriteString(SecretSlots.OpenCodeGoApiKeyFor(secondKey.AccountId), "oc_sk_second");

        var handler = new RecordingHttpMessageHandler(request =>
        {
            string? auth = request.Header("Authorization");
            int percent = auth == "Bearer oc_sk_first" ? 20 : 65;
            return HttpResponses.Json(
                $$"""{"usage":{"rolling":{"status":"ok","percent":{{percent}},"resetsAt":"2026-12-18T12:00:00Z"} } }""");
        });
        using var httpClient = new HttpClient(handler);
        var provider = new OpenCodeGoQuotaProvider(secrets, httpClient);
        var cache = new JsonFileCache<AiQuotaCacheState>(_cachePath, CapsulesJsonContext.Default.AiQuotaCacheState);
        var service = new AiQuotaCapsuleService(settings, [provider], cache, () => Now);

        IReadOnlyList<AiQuotaSnapshot> snapshots = await service.RefreshAsync(force: true, cancellationToken: TestRuntime.Token);

        Assert.Equal(2, snapshots.Count);
        Assert.Equal([secondKey, firstKey], snapshots.Select(item => item.EntryKey));
        Assert.Equal("团队账号", snapshots[0].AccountLabel);
        Assert.Equal(35.0, snapshots[0].TightestRemainingPercent()!.Value, 6);
        Assert.Equal("主账号", snapshots[1].AccountLabel);
        Assert.Equal(80.0, snapshots[1].TightestRemainingPercent()!.Value, 6);

        // 仅刷新单个账号条目，只发出一次对应账号的请求。
        IReadOnlyList<AiQuotaSnapshot> single = await service.RefreshEntryAsync(
            firstKey,
            force: true,
            cancellationToken: TestRuntime.Token);
        Assert.Equal(firstKey, Assert.Single(single).EntryKey);
        Assert.Equal(3, handler.CallCount);
    }

    [Fact]
    public void CapsuleService_IngestsRestoresAndForgetsDualGoogleAccountsIndependently()
    {
        var settings = new AiQuotaSettings();
        QuotaEntryKey googleA = QuotaEntryKey.Create("acc_ga", AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey googleB = QuotaEntryKey.Create("acc_gb", AiQuotaProviderKind.GeminiWeb);

        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_ga",
            Family = QuotaAccountFamily.Google,
            Label = "工作号",
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
        });
        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_gb",
            Family = QuotaAccountFamily.Google,
            Label = "生活号",
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
        });
        settings.SetDisplayOrder([googleB, googleA]);

        var geminiProvider = new FakeAiQuotaProvider(AiQuotaProviderKind.GeminiWeb, "Gemini")
        {
            Transport = AiQuotaProviderTransport.BridgePush,
        };
        var cache = new JsonFileCache<AiQuotaCacheState>(_cachePath, CapsulesJsonContext.Default.AiQuotaCacheState);
        var service = new AiQuotaCapsuleService(settings, [geminiProvider], cache, () => Now);

        AiQuotaIngestResult resA = service.IngestSnapshot(new AiQuotaSnapshot
        {
            AccountId = "acc_ga",
            Provider = AiQuotaProviderKind.GeminiWeb,
            DisplayName = "Gemini",
            FetchedAt = Now,
            Windows = [new QuotaWindow { Label = "5 小时", RemainingPercent = 70.0 }],
        });
        AiQuotaIngestResult resB = service.IngestSnapshot(new AiQuotaSnapshot
        {
            AccountId = "acc_gb",
            Provider = AiQuotaProviderKind.GeminiWeb,
            DisplayName = "Gemini",
            FetchedAt = Now,
            Windows = [new QuotaWindow { Label = "5 小时", RemainingPercent = 15.0 }],
        });

        Assert.True(resA.Applied);
        Assert.True(resB.Applied);
        Assert.Equal("工作号", resA.Snapshot.AccountLabel);
        Assert.Equal("生活号", resB.Snapshot.AccountLabel);

        // CurrentSnapshots 按自定义展示顺序返回，聚合按条目分别计数并命中紧迫账号。
        Assert.Equal([googleB, googleA], service.CurrentSnapshots.Select(item => item.EntryKey));
        AiQuotaAggregate aggregate = service.CurrentAggregate;
        Assert.Equal(2, aggregate.ProviderCount);
        Assert.Equal(0, aggregate.FailedProviderCount);
        Assert.Equal(googleB, aggregate.TightestEntry);
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, aggregate.TightestProvider);
        Assert.Equal(15.0, aggregate.TightestRemainingPercent!.Value, 6);

        // 重建服务从离线缓存完整恢复两个独立账号。
        var restoredService = new AiQuotaCapsuleService(settings, [geminiProvider], cache, () => Now);
        restoredService.RestoreFromCache();
        Assert.NotNull(restoredService.FindSnapshot(googleA));
        Assert.NotNull(restoredService.FindSnapshot(googleB));
        Assert.Equal(70.0, restoredService.FindSnapshot(googleA)!.TightestRemainingPercent()!.Value, 6);
        Assert.Equal(15.0, restoredService.FindSnapshot(googleB)!.TightestRemainingPercent()!.Value, 6);

        // 移除单个账号不影响另一个账号的快照与离线缓存。
        Assert.True(restoredService.ForgetAccount("acc_ga"));
        Assert.Null(restoredService.FindSnapshot(googleA));
        Assert.NotNull(restoredService.FindSnapshot(googleB));

        AiQuotaCacheState? persisted = cache.Load();
        Assert.NotNull(persisted);
        Assert.Null(persisted.Find(googleA));
        Assert.NotNull(persisted.Find(googleB));
    }

    [Fact]
    public void CarouselState_SupportsMultiAccountTimedLatestAndFixedModes()
    {
        var settings = new AiQuotaSettings
        {
            CarouselMode = AiQuotaCarouselMode.Timed,
            CarouselIntervalSeconds = 10,
        };
        QuotaEntryKey accA = QuotaEntryKey.Create("acc_a", AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey accB = QuotaEntryKey.Create("acc_b", AiQuotaProviderKind.GeminiWeb);

        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_a",
            Family = QuotaAccountFamily.Google,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
        });
        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_b",
            Family = QuotaAccountFamily.Google,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
        });

        AiQuotaSnapshot[] snapshots =
        [
            new() { AccountId = "acc_a", Provider = AiQuotaProviderKind.GeminiWeb, DisplayName = "Gemini", FetchedAt = Now },
            new() { AccountId = "acc_b", Provider = AiQuotaProviderKind.GeminiWeb, DisplayName = "Gemini", FetchedAt = Now },
        ];

        var state = new AiQuotaCarouselState(settings);

        // 定时轮播在同平台双账号之间切换。
        Assert.Equal(accA, state.TickEntry(snapshots, Now));
        Assert.Equal(accA, state.TickEntry(snapshots, Now.AddSeconds(9)));
        Assert.Equal(accB, state.TickEntry(snapshots, Now.AddSeconds(10)));
        Assert.Equal(accA, state.TickEntry(snapshots, Now.AddSeconds(20)));

        // 按最新更新切换精确落到对应账号条目。
        settings.CarouselMode = AiQuotaCarouselMode.OnLatestRefresh;
        Assert.Equal(accB, state.OnEntryRefreshed(snapshots, accB, Now.AddSeconds(25)));
        Assert.Equal(accB, state.CurrentEntry);
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, state.CurrentProvider);

        // 固定模式精确锁定到指定账号条目。
        settings.CarouselMode = AiQuotaCarouselMode.Fixed;
        settings.SetFixedCarouselEntry(accA);
        Assert.Equal(accA, state.TickEntry(snapshots, Now.AddSeconds(30)));
        settings.SetFixedCarouselEntry(accB);
        Assert.Equal(accB, state.TickEntry(snapshots, Now.AddSeconds(31)));
    }

    [Fact]
    public void CapsuleLayout_CustomMixedOrder_ComputesExactEvenWidths()
    {
        // 单一类别与既有 (ringCount, balanceCount) 结果完全一致。
        Assert.Equal(
            CapsuleLayout.AiSlotWidthFor(AiQuotaCapsuleDisplayMode.AllSpread, 2, 2),
            CapsuleLayout.AiSlotWidthFor(AiQuotaCapsuleDisplayMode.AllSpread, [false, false, true, true]));

        // 混排 [环, 余额, 环]：24 + 10 + 72 + 10 + 24 + 12 = 152 px。
        double ringBalanceRing = CapsuleLayout.AiSlotWidthFor(
            AiQuotaCapsuleDisplayMode.AllSpread,
            [false, true, false]);
        Assert.Equal(152.0, ringBalanceRing);

        // 混排 [余额, 环, 余额]：72 + 10 + 24 + 10 + 72 + 12 = 200 px。
        double balanceRingBalance = CapsuleLayout.AiSlotWidthFor(
            AiQuotaCapsuleDisplayMode.AllSpread,
            [true, false, true]);
        Assert.Equal(200.0, balanceRingBalance);

        // 空列表回退占位宽度。
        Assert.Equal(
            CapsuleLayout.AiSpreadPlaceholderWidth + CapsuleLayout.AiStaleDotWidth,
            CapsuleLayout.AiSlotWidthFor(AiQuotaCapsuleDisplayMode.AllSpread, []));

        // 完整胶囊宽度与偶数校验。
        double fullWidth = CapsuleLayout.WidthFor(
            IslandAppearance.FloatingIsland,
            weatherEnabled: true,
            quotaEnabled: true,
            AiQuotaCapsuleDisplayMode.AllSpread,
            [false, true, false]);
        Assert.Equal(304.0, fullWidth);
        Assert.Equal(0.0, fullWidth % 2.0, 6);
    }

    [Fact]
    public void TooltipsAndEntryText_IncludeAccountLabelAndFormatBadges()
    {
        var snapshot = new AiQuotaSnapshot
        {
            AccountId = "acc_work",
            Provider = AiQuotaProviderKind.GeminiWeb,
            DisplayName = "Gemini",
            AccountLabel = "工作号",
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow { Label = "5 小时", RemainingPercent = 40.0 },
                new QuotaWindow { Label = "每周", RemainingPercent = 80.0 },
            ],
        };

        string ringTooltip = CapsuleSummary.FormatQuotaRingTooltip(snapshot, Now);
        string textTooltip = CapsuleSummary.FormatAiTooltip(snapshot, Now);

        Assert.StartsWith("Gemini · 工作号 · 5h 60% / 周 20%", ringTooltip, StringComparison.Ordinal);
        Assert.StartsWith("Gemini · 工作号：60%", textTooltip, StringComparison.Ordinal);

        Assert.Equal("Gemini · 工作号", AiQuotaSettingsText.FormatEntryTitle(AiQuotaProviderKind.GeminiWeb, "工作号"));
        Assert.Equal("Gemini", AiQuotaSettingsText.FormatEntryTitle(AiQuotaProviderKind.GeminiWeb, "  "));

        Assert.Equal("工", AiQuotaSettingsText.FormatCompactBadge("工作号", 2));
        Assert.Equal("A", AiQuotaSettingsText.FormatCompactBadge(" Alpha ", 3));
        Assert.Equal("2", AiQuotaSettingsText.FormatCompactBadge(null, 2));
        Assert.Equal("1", AiQuotaSettingsText.FormatCompactBadge("   ", 0));
    }

    [Fact]
    public void NormalizeAvatarUrl_EnforcesGoogleHttpsDomainWhitelistAndLengthLimit()
    {
        const string validLh3 = "https://lh3.googleusercontent.com/a/avatar-sample=s96-c";
        const string validRoot = "https://googleusercontent.com/avatar.png";
        const string validGgpht = "https://yt3.ggpht.com/avatar-sample=s88-c";
        const string validGgphtRoot = "https://ggpht.com/avatar.png";

        Assert.Equal(validLh3, QuotaAccountConfig.NormalizeAvatarUrl($"  {validLh3}  "));
        Assert.Equal(validRoot, QuotaAccountConfig.NormalizeAvatarUrl(validRoot));
        Assert.Equal(validGgpht, QuotaAccountConfig.NormalizeAvatarUrl(validGgpht));
        Assert.Equal(validGgphtRoot, QuotaAccountConfig.NormalizeAvatarUrl(validGgphtRoot));

        // 拦截非 HTTPS、非白名单域名、伪造后缀、带端口/凭据、控制字符、空格与超长地址。
        Assert.Null(QuotaAccountConfig.NormalizeAvatarUrl(null));
        Assert.Null(QuotaAccountConfig.NormalizeAvatarUrl("   "));
        Assert.Null(QuotaAccountConfig.NormalizeAvatarUrl("http://lh3.googleusercontent.com/a/avatar"));
        Assert.Null(QuotaAccountConfig.NormalizeAvatarUrl("https://example.com/avatar.png"));
        Assert.Null(QuotaAccountConfig.NormalizeAvatarUrl("https://evil-googleusercontent.com/a/avatar"));
        Assert.Null(QuotaAccountConfig.NormalizeAvatarUrl("https://lh3.googleusercontent.com.example.com/a/avatar"));
        Assert.Null(QuotaAccountConfig.NormalizeAvatarUrl("https://lh3.googleusercontent.com:8443/a/avatar"));
        Assert.Null(QuotaAccountConfig.NormalizeAvatarUrl("https://user@lh3.googleusercontent.com/a/avatar"));
        Assert.Null(QuotaAccountConfig.NormalizeAvatarUrl("https://lh3.googleusercontent.com/a/av\ratar"));
        Assert.Null(QuotaAccountConfig.NormalizeAvatarUrl("https://lh3.googleusercontent.com/a/av atar"));

        string overLimit = "https://lh3.googleusercontent.com/a/" + new string('x', QuotaAccountConfig.MaxAvatarUrlLength);
        Assert.Null(QuotaAccountConfig.NormalizeAvatarUrl(overLimit));
    }

    [Fact]
    public void AccountAvatarUrl_RoundTripsNormalizesPreservesOnUpdateAndClearsNonGoogleFamily()
    {
        const string initialAvatar = "https://lh3.googleusercontent.com/a/initial-avatar=s96-c";
        const string updatedAvatar = "https://lh4.googleusercontent.com/a/updated-avatar=s96-c";

        var settings = new PawlandSettings();
        AiQuotaSettings quota = settings.Island.AiQuota;

        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = QuotaEntryKey.DefaultAccountId,
            Family = QuotaAccountFamily.Google,
            Label = "个人号",
            GoogleEmail = "user1@example.com",
            AvatarUrl = initialAvatar,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
        });

        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = QuotaEntryKey.DefaultAccountId,
            Family = QuotaAccountFamily.OpenCodeGo,
            Label = "API Key",
            AvatarUrl = initialAvatar,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.OpenCodeGo, Enabled = true }],
        });

        Assert.Equal(initialAvatar, quota.FindAccount(QuotaAccountFamily.Google, QuotaEntryKey.DefaultAccountId)?.AvatarUrl);
        Assert.Null(quota.FindAccount(QuotaAccountFamily.OpenCodeGo, QuotaEntryKey.DefaultAccountId)?.AvatarUrl);

        // 更新账号备注时不传 AvatarUrl 应保留原有有效头像。
        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = QuotaEntryKey.DefaultAccountId,
            Family = QuotaAccountFamily.Google,
            Label = "主力账号",
            GoogleEmail = "user1@example.com",
            AvatarUrl = null,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
        });
        Assert.Equal(initialAvatar, quota.FindAccount(QuotaAccountFamily.Google, QuotaEntryKey.DefaultAccountId)?.AvatarUrl);

        // 传入新的合法头像地址应更新。
        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = QuotaEntryKey.DefaultAccountId,
            Family = QuotaAccountFamily.Google,
            Label = "主力账号",
            GoogleEmail = "user1@example.com",
            AvatarUrl = updatedAvatar,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
        });
        Assert.Equal(updatedAvatar, quota.FindAccount(QuotaAccountFamily.Google, QuotaEntryKey.DefaultAccountId)?.AvatarUrl);

        // 落盘与重载保持一致，非法地址在 Normalize 时清洗为 null。
        var store = new JsonSettingsStore(_settingsPath);
        store.Save(settings);
        AiQuotaSettings reloaded = store.Load().Island.AiQuota;
        Assert.Equal(updatedAvatar, reloaded.FindAccount(QuotaAccountFamily.Google, QuotaEntryKey.DefaultAccountId)?.AvatarUrl);

        reloaded.FindAccount(QuotaAccountFamily.Google, QuotaEntryKey.DefaultAccountId)!.AvatarUrl = "https://example.com/bad.png";
        store.Save(new PawlandSettings { Island = new IslandSettings { AiQuota = reloaded } });
        AiQuotaSettings sanitized = store.Load().Island.AiQuota;
        Assert.Null(sanitized.FindAccount(QuotaAccountFamily.Google, QuotaEntryKey.DefaultAccountId)?.AvatarUrl);
    }

    [Fact]
    public void ReplaceBridgeAccounts_PreservesOpenCodeGoMaintainsDisplayOrderAndCapsAt20()
    {
        var quota = new AiQuotaSettings();

        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = QuotaEntryKey.DefaultAccountId,
            Family = QuotaAccountFamily.OpenCodeGo,
            Label = "主 API Key",
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.OpenCodeGo, Enabled = true }],
        });
        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_api2",
            Family = QuotaAccountFamily.OpenCodeGo,
            Label = "备用 API Key",
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.OpenCodeGo, Enabled = false }],
        });
        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_old",
            Family = QuotaAccountFamily.Google,
            Label = "旧 Google",
            Providers =
            [
                new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true },
                new QuotaProviderBinding { Provider = AiQuotaProviderKind.StitchWeb, Enabled = true },
            ],
        });
        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = QuotaEntryKey.DefaultAccountId,
            Family = QuotaAccountFamily.WorkBuddy,
            Label = "保留 WorkBuddy",
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.WorkBuddy, Enabled = true }],
        });

        QuotaEntryKey openCodeDefault = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.OpenCodeGo);
        QuotaEntryKey openCodeSecond = QuotaEntryKey.Create("acc_api2", AiQuotaProviderKind.OpenCodeGo);
        QuotaEntryKey oldGemini = QuotaEntryKey.Create("acc_old", AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey oldStitch = QuotaEntryKey.Create("acc_old", AiQuotaProviderKind.StitchWeb);
        QuotaEntryKey workBuddyKey = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.WorkBuddy);
        quota.SetDisplayOrder([oldGemini, openCodeDefault, workBuddyKey, oldStitch, openCodeSecond]);

        IReadOnlyList<QuotaEntryKey> removed = quota.ReplaceBridgeAccounts(
        [
            // 非桥接家族、空来源与跨家族错配来源均应过滤。
            new QuotaAccountConfig
            {
                Id = "acc_should_ignore",
                Family = QuotaAccountFamily.OpenCodeGo,
                Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.OpenCodeGo, Enabled = true }],
            },
            new QuotaAccountConfig
            {
                Id = "acc_empty_providers",
                Family = QuotaAccountFamily.Google,
                Providers = [],
            },
            new QuotaAccountConfig
            {
                Id = QuotaEntryKey.DefaultAccountId,
                Family = QuotaAccountFamily.WorkBuddy,
                Label = "更新后 WorkBuddy",
                Providers =
                [
                    new QuotaProviderBinding { Provider = AiQuotaProviderKind.WorkBuddy, Enabled = false },
                    new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true },
                ],
            },
            // 同家族重复规范化 Id 去重：保留首项。
            new QuotaAccountConfig
            {
                Id = " acc_new ",
                Family = QuotaAccountFamily.Google,
                Label = "  超长备注测试超过二十四个字符将被安全截断在这里用于验证上限  ",
                GoogleEmail = "  new@example.com  ",
                GoogleAuthUser = 3,
                AvatarUrl = "https://lh3.googleusercontent.com/a/new-avatar=s96-c",
                Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
            },
            new QuotaAccountConfig
            {
                Id = "acc_new",
                Family = QuotaAccountFamily.Google,
                Label = "重复项应丢弃",
                Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.StitchWeb, Enabled = true }],
            },
        ]);

        Assert.Equal([oldGemini, oldStitch], removed);
        Assert.Equal(2, quota.GetAccounts(QuotaAccountFamily.OpenCodeGo).Count);
        Assert.Null(quota.FindAccount("acc_should_ignore"));
        Assert.Null(quota.FindAccount("acc_old"));

        QuotaAccountConfig newGoogle = Assert.IsType<QuotaAccountConfig>(quota.FindAccount(QuotaAccountFamily.Google, "acc_new"));
        Assert.Equal(AiQuotaSettings.MaxAccountLabelLength, newGoogle.Label.Length);
        Assert.Equal("new@example.com", newGoogle.GoogleEmail);
        Assert.Equal(3, newGoogle.GoogleAuthUser);
        Assert.Equal("https://lh3.googleusercontent.com/a/new-avatar=s96-c", newGoogle.AvatarUrl);
        Assert.Equal([AiQuotaProviderKind.GeminiWeb], newGoogle.Providers.Select(item => item.Provider));

        QuotaAccountConfig updatedWorkBuddy = Assert.IsType<QuotaAccountConfig>(
            quota.FindAccount(QuotaAccountFamily.WorkBuddy, QuotaEntryKey.DefaultAccountId));
        Assert.Equal("更新后 WorkBuddy", updatedWorkBuddy.Label);
        Assert.Equal([AiQuotaProviderKind.WorkBuddy], updatedWorkBuddy.Providers.Select(item => item.Provider));
        Assert.False(quota.IsEntryEnabled(workBuddyKey));

        // 展示顺序保留既有条目顺序、剔除已移除条目、新增条目追加至末尾。
        QuotaEntryKey newGemini = QuotaEntryKey.Create("acc_new", AiQuotaProviderKind.GeminiWeb);
        Assert.Equal([openCodeDefault, workBuddyKey, openCodeSecond, newGemini], quota.ResolveOrderedEntries());

        // 超过 20 个桥接账号时裁剪至上限，OpenCodeGo 仍完整保留。
        var oversized = new List<QuotaAccountConfig>(25);
        for (int index = 0; index < 25; index++)
        {
            oversized.Add(new QuotaAccountConfig
            {
                Id = $"acc_g_{index}",
                Family = QuotaAccountFamily.Google,
                Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
            });
        }

        quota.ReplaceBridgeAccounts(oversized);
        Assert.Equal(20, quota.GetAccounts(QuotaAccountFamily.Google).Count);
        Assert.Equal(2, quota.GetAccounts(QuotaAccountFamily.OpenCodeGo).Count);
    }

    [Fact]
    public void ReplaceBridgeAccounts_ClearAllBridgeAccounts_DoesNotResurrectOnReload()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "version": 1,
              "island": {
                "aiQuota": {
                  "geminiWebEnabled": true,
                  "workBuddyEnabled": true,
                  "attachedProviders": ["GeminiWeb", "StitchWeb", "WorkBuddy"],
                  "accountLabels": {
                    "Google": "主力谷歌",
                    "WorkBuddy": "工作积分"
                  }
                }
              }
            }
            """);

        var store = new JsonSettingsStore(_settingsPath);
        PawlandSettings loaded = store.Load();
        AiQuotaSettings quota = loaded.Island.AiQuota;

        Assert.Equal(2, quota.Accounts.Count);

        IReadOnlyList<QuotaEntryKey> removed = quota.ReplaceBridgeAccounts([]);
        Assert.Equal(3, removed.Count);
        Assert.Empty(quota.Accounts);
        Assert.False(quota.GeminiWebEnabled);
        Assert.False(quota.StitchWebEnabled);
        Assert.False(quota.WorkBuddyEnabled);
        Assert.Empty(quota.AttachedProviders);
        Assert.Empty(quota.AccountLabels);
        Assert.Empty(quota.DisplayOrder);

        store.Save(loaded);
        AiQuotaSettings reloaded = store.Load().Island.AiQuota;

        Assert.Empty(reloaded.Accounts);
        Assert.False(reloaded.GeminiWebEnabled);
        Assert.False(reloaded.WorkBuddyEnabled);
        Assert.False(reloaded.IsProviderAttached(AiQuotaProviderKind.GeminiWeb));
        Assert.False(reloaded.IsProviderAttached(AiQuotaProviderKind.WorkBuddy));
    }

    [Fact]
    public void SyncBridgeAccounts_ForgetsRemovedEntryCachesAndRetainsKeptAndOpenCodeGo()
    {
        var settings = new AiQuotaSettings();
        QuotaEntryKey openCodeKey = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.OpenCodeGo);
        QuotaEntryKey keepGemini = QuotaEntryKey.Create("acc_keep", AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey removeStitch = QuotaEntryKey.Create("acc_keep", AiQuotaProviderKind.StitchWeb);
        QuotaEntryKey removeWorkBuddy = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.WorkBuddy);

        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = QuotaEntryKey.DefaultAccountId,
            Family = QuotaAccountFamily.OpenCodeGo,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.OpenCodeGo, Enabled = true }],
        });
        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_keep",
            Family = QuotaAccountFamily.Google,
            Providers =
            [
                new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true },
                new QuotaProviderBinding { Provider = AiQuotaProviderKind.StitchWeb, Enabled = true },
            ],
        });
        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = QuotaEntryKey.DefaultAccountId,
            Family = QuotaAccountFamily.WorkBuddy,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.WorkBuddy, Enabled = true }],
        });

        IAiQuotaProvider[] providers =
        [
            new FakeAiQuotaProvider(AiQuotaProviderKind.OpenCodeGo, "OpenCode Go"),
            new FakeAiQuotaProvider(AiQuotaProviderKind.GeminiWeb, "Gemini") { Transport = AiQuotaProviderTransport.BridgePush },
            new FakeAiQuotaProvider(AiQuotaProviderKind.StitchWeb, "Stitch") { Transport = AiQuotaProviderTransport.BridgePush },
            new FakeAiQuotaProvider(AiQuotaProviderKind.WorkBuddy, "WorkBuddy") { Transport = AiQuotaProviderTransport.BridgePush },
        ];
        var cache = new JsonFileCache<AiQuotaCacheState>(_cachePath, CapsulesJsonContext.Default.AiQuotaCacheState);
        var service = new AiQuotaCapsuleService(settings, providers, cache, () => Now);

        service.IngestSnapshot(new AiQuotaSnapshot
        {
            AccountId = openCodeKey.AccountId,
            Provider = AiQuotaProviderKind.OpenCodeGo,
            DisplayName = "OpenCode Go",
            FetchedAt = Now,
            Windows = [new QuotaWindow { Label = "5 小时", RemainingPercent = 80.0 }],
        });
        service.IngestSnapshot(new AiQuotaSnapshot
        {
            AccountId = "acc_keep",
            Provider = AiQuotaProviderKind.GeminiWeb,
            DisplayName = "Gemini",
            FetchedAt = Now,
            Windows = [new QuotaWindow { Label = "5 小时", RemainingPercent = 60.0 }],
        });
        service.IngestSnapshot(new AiQuotaSnapshot
        {
            AccountId = "acc_keep",
            Provider = AiQuotaProviderKind.StitchWeb,
            DisplayName = "Stitch",
            FetchedAt = Now,
            Windows = [new QuotaWindow { Label = "每日", RemainingPercent = 50.0 }],
        });
        service.IngestSnapshot(new AiQuotaSnapshot
        {
            AccountId = QuotaEntryKey.DefaultAccountId,
            Provider = AiQuotaProviderKind.WorkBuddy,
            DisplayName = "WorkBuddy",
            FetchedAt = Now,
            Windows = [new QuotaWindow { Label = "积分", RemainingAmount = 100.0 }],
        });

        QuotaBridgeAccountsSyncSummary summary = service.SyncBridgeAccounts(
        [
            new QuotaAccountConfig
            {
                Id = "acc_keep",
                Family = QuotaAccountFamily.Google,
                Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
            },
            new QuotaAccountConfig
            {
                Id = QuotaEntryKey.DefaultAccountId,
                Family = QuotaAccountFamily.DeepSeekWeb,
                Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.DeepSeekWeb, Enabled = true }],
            },
        ]);

        Assert.Equal(2, summary.AccountCount);
        Assert.Equal(2, summary.EntryCount);
        Assert.Equal([removeStitch, removeWorkBuddy], summary.RemovedEntries);

        Assert.NotNull(service.FindSnapshot(openCodeKey));
        Assert.NotNull(service.FindSnapshot(keepGemini));
        Assert.Null(service.FindSnapshot(removeStitch));
        Assert.Null(service.FindSnapshot(removeWorkBuddy));

        AiQuotaCacheState persisted = Assert.IsType<AiQuotaCacheState>(cache.Load());
        Assert.NotNull(persisted.Find(openCodeKey));
        Assert.NotNull(persisted.Find(keepGemini));
        Assert.Null(persisted.Find(removeStitch));
        Assert.Null(persisted.Find(removeWorkBuddy));
    }

    [Fact]
    public void GoogleFamily_IncludesFlowAndAiStudioBillingAndCountsAsBalanceProviders()
    {
        Assert.Equal(QuotaAccountFamily.Google, AiQuotaSettings.FamilyOf(AiQuotaProviderKind.GoogleFlowWeb));
        Assert.Equal(QuotaAccountFamily.Google, AiQuotaSettings.FamilyOf(AiQuotaProviderKind.AiStudioBillingWeb));

        IReadOnlyList<AiQuotaProviderKind> googleProviders = AiQuotaSettings.ProvidersOf(QuotaAccountFamily.Google);
        Assert.Contains(AiQuotaProviderKind.GoogleFlowWeb, googleProviders);
        Assert.Contains(AiQuotaProviderKind.AiStudioBillingWeb, googleProviders);

        var settings = new AiQuotaSettings();
        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_google",
            Family = QuotaAccountFamily.Google,
            Providers =
            [
                new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true },
                new QuotaProviderBinding { Provider = AiQuotaProviderKind.GoogleFlowWeb, Enabled = true },
                new QuotaProviderBinding { Provider = AiQuotaProviderKind.AiStudioBillingWeb, Enabled = true },
            ],
        });

        QuotaEntryKey flowKey = QuotaEntryKey.Create("acc_google", AiQuotaProviderKind.GoogleFlowWeb);
        QuotaEntryKey billingKey = QuotaEntryKey.Create("acc_google", AiQuotaProviderKind.AiStudioBillingWeb);
        Assert.True(QuotaEntryKey.TryParseStorageKey("acc_google:GoogleFlowWeb", out QuotaEntryKey parsedFlow));
        Assert.True(QuotaEntryKey.TryParseStorageKey("acc_google:AiStudioBillingWeb", out QuotaEntryKey parsedBilling));
        Assert.Equal(flowKey, parsedFlow);
        Assert.Equal(billingKey, parsedBilling);
    }

    [Fact]
    public void HiddenOnIslandEntries_RoundTripsAndFiltersVisibleEntries()
    {
        var store = new JsonSettingsStore(_settingsPath);
        PawlandSettings settings = PawlandSettings.CreateDefault();
        AiQuotaSettings quota = settings.Island.AiQuota;

        QuotaEntryKey openCodeKey = QuotaEntryKey.Create("acc_oc", AiQuotaProviderKind.OpenCodeGo);
        QuotaEntryKey geminiKey = QuotaEntryKey.Create("acc_google", AiQuotaProviderKind.GeminiWeb);

        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_oc",
            Family = QuotaAccountFamily.OpenCodeGo,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.OpenCodeGo, Enabled = true }],
        });
        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_google",
            Family = QuotaAccountFamily.Google,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
        });

        Assert.True(quota.SetEntryHiddenOnIsland(geminiKey, true));
        Assert.False(quota.SetEntryHiddenOnIsland(geminiKey, true));
        Assert.False(quota.SetEntryHiddenOnIsland(QuotaEntryKey.Create("acc_missing", AiQuotaProviderKind.WorkBuddy), true));

        Assert.True(quota.IsEntryEnabled(geminiKey));
        Assert.True(quota.IsEntryHiddenOnIsland(geminiKey));
        Assert.False(quota.IsEntryVisibleOnIsland(geminiKey));
        Assert.True(quota.IsEntryVisibleOnIsland(openCodeKey));
        Assert.Equal([openCodeKey], quota.ResolveIslandVisibleEntries());

        store.Save(settings);
        PawlandSettings reloaded = store.Load();
        Assert.True(reloaded.Island.AiQuota.IsEntryEnabled(geminiKey));
        Assert.True(reloaded.Island.AiQuota.IsEntryHiddenOnIsland(geminiKey));
        Assert.Equal([openCodeKey], reloaded.Island.AiQuota.ResolveIslandVisibleEntries());

        Assert.True(reloaded.Island.AiQuota.SetEntryHiddenOnIsland(geminiKey, false));
        Assert.False(reloaded.Island.AiQuota.IsEntryHiddenOnIsland(geminiKey));
        Assert.Equal(2, reloaded.Island.AiQuota.ResolveIslandVisibleEntries().Count);
    }

    [Fact]
    public void ReplaceBridgeAccounts_PreservesExistingHiddenEntriesAndPrunesRemoved()
    {
        var quota = new AiQuotaSettings();
        QuotaEntryKey openCodeKey = QuotaEntryKey.Create("acc_oc", AiQuotaProviderKind.OpenCodeGo);
        QuotaEntryKey keepGemini = QuotaEntryKey.Create("acc_keep", AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey removeWorkBuddy = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.WorkBuddy);

        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_oc",
            Family = QuotaAccountFamily.OpenCodeGo,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.OpenCodeGo, Enabled = true }],
        });
        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_keep",
            Family = QuotaAccountFamily.Google,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
        });
        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = QuotaEntryKey.DefaultAccountId,
            Family = QuotaAccountFamily.WorkBuddy,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.WorkBuddy, Enabled = true }],
        });

        quota.SetEntryHiddenOnIsland(openCodeKey, true);
        quota.SetEntryHiddenOnIsland(keepGemini, true);
        quota.SetEntryHiddenOnIsland(removeWorkBuddy, true);

        quota.ReplaceBridgeAccounts(
        [
            new QuotaAccountConfig
            {
                Id = "acc_keep",
                Family = QuotaAccountFamily.Google,
                Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
            },
            new QuotaAccountConfig
            {
                Id = QuotaEntryKey.DefaultAccountId,
                Family = QuotaAccountFamily.DeepSeekWeb,
                Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.DeepSeekWeb, Enabled = true }],
            },
        ]);

        Assert.True(quota.IsEntryHiddenOnIsland(openCodeKey));
        Assert.True(quota.IsEntryHiddenOnIsland(keepGemini));
        Assert.True(quota.IsEntryEnabled(keepGemini));
        Assert.False(quota.IsEntryHiddenOnIsland(removeWorkBuddy));
        Assert.Equal(
            [QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.DeepSeekWeb)],
            quota.ResolveIslandVisibleEntries());
    }

    [Fact]
    public void IslandVisibleSnapshots_ExcludesHiddenWhileCurrentSnapshotsKeepsThem()
    {
        var settings = new AiQuotaSettings();
        QuotaEntryKey openCodeKey = QuotaEntryKey.Create("acc_oc", AiQuotaProviderKind.OpenCodeGo);
        QuotaEntryKey geminiKey = QuotaEntryKey.Create("acc_google", AiQuotaProviderKind.GeminiWeb);

        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_oc",
            Family = QuotaAccountFamily.OpenCodeGo,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.OpenCodeGo, Enabled = true }],
        });
        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_google",
            Family = QuotaAccountFamily.Google,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
        });

        IAiQuotaProvider[] providers =
        [
            new FakeAiQuotaProvider(AiQuotaProviderKind.OpenCodeGo, "OpenCode Go"),
            new FakeAiQuotaProvider(AiQuotaProviderKind.GeminiWeb, "Gemini") { Transport = AiQuotaProviderTransport.BridgePush },
        ];
        var cache = new JsonFileCache<AiQuotaCacheState>(_cachePath, CapsulesJsonContext.Default.AiQuotaCacheState);
        var service = new AiQuotaCapsuleService(settings, providers, cache, () => Now);

        service.IngestSnapshot(new AiQuotaSnapshot
        {
            AccountId = openCodeKey.AccountId,
            Provider = AiQuotaProviderKind.OpenCodeGo,
            DisplayName = "OpenCode Go",
            FetchedAt = Now,
            Windows = [new QuotaWindow { Label = "5 小时", RemainingPercent = 80.0 }],
        });
        service.IngestSnapshot(new AiQuotaSnapshot
        {
            AccountId = geminiKey.AccountId,
            Provider = AiQuotaProviderKind.GeminiWeb,
            DisplayName = "Gemini",
            FetchedAt = Now,
            Windows = [new QuotaWindow { Label = "5 小时", RemainingPercent = 60.0 }],
        });

        settings.SetEntryHiddenOnIsland(geminiKey, true);

        Assert.Equal(2, service.CurrentSnapshots.Count);
        AiQuotaSnapshot visible = Assert.Single(service.IslandVisibleSnapshots);
        Assert.Equal(openCodeKey, visible.EntryKey);
    }

    [Fact]
    public void AiQuotaCarouselState_SkipsHiddenEntriesIncludingFixedTarget()
    {
        var settings = new AiQuotaSettings
        {
            CarouselMode = AiQuotaCarouselMode.Fixed,
        };
        QuotaEntryKey geminiKey = QuotaEntryKey.Create("acc_google", AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey workBuddyKey = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.WorkBuddy);

        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_google",
            Family = QuotaAccountFamily.Google,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
        });
        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = QuotaEntryKey.DefaultAccountId,
            Family = QuotaAccountFamily.WorkBuddy,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.WorkBuddy, Enabled = true }],
        });
        settings.SetFixedCarouselEntry(geminiKey);
        settings.SetEntryHiddenOnIsland(geminiKey, true);

        var carousel = new AiQuotaCarouselState(settings);
        AiQuotaSnapshot[] snapshots =
        [
            new AiQuotaSnapshot
            {
                AccountId = geminiKey.AccountId,
                Provider = AiQuotaProviderKind.GeminiWeb,
                DisplayName = "Gemini",
                FetchedAt = Now,
                Windows = [new QuotaWindow { Label = "5 小时", RemainingPercent = 50.0 }],
            },
            new AiQuotaSnapshot
            {
                AccountId = workBuddyKey.AccountId,
                Provider = AiQuotaProviderKind.WorkBuddy,
                DisplayName = "WorkBuddy",
                FetchedAt = Now,
                Windows = [new QuotaWindow { Label = "剩余积分", RemainingAmount = 100.0 }],
            },
        ];

        QuotaEntryKey? selected = carousel.TickEntry(snapshots, Now);
        Assert.Equal(workBuddyKey, selected);
    }

    [Fact]
    public void GetTooltipAccountLabel_And_Tooltips_UseFullUnmaskedAccount()
    {
        var settings = new AiQuotaSettings();
        QuotaEntryKey googleEmailOnly = QuotaEntryKey.Create("acc_g1", AiQuotaProviderKind.AntigravityWeb);
        QuotaEntryKey googleLabeled = QuotaEntryKey.Create("acc_g2", AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey googleNoEmail = QuotaEntryKey.Create("acc_g3", AiQuotaProviderKind.StitchWeb);
        QuotaEntryKey workBuddyLabeled = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.WorkBuddy);

        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_g1",
            Family = QuotaAccountFamily.Google,
            GoogleEmail = "alpha.user@example.com",
            GoogleAuthUser = 0,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.AntigravityWeb, Enabled = true }],
        });
        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_g2",
            Family = QuotaAccountFamily.Google,
            Label = "工作号",
            GoogleEmail = "work.user@example.com",
            GoogleAuthUser = 1,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
        });
        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_g3",
            Family = QuotaAccountFamily.Google,
            GoogleAuthUser = 2,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.StitchWeb, Enabled = true }],
        });
        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = QuotaEntryKey.DefaultAccountId,
            Family = QuotaAccountFamily.WorkBuddy,
            Label = "主账号",
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.WorkBuddy, Enabled = true }],
        });

        Assert.Equal("alpha.user@example.com", settings.GetTooltipAccountLabel(googleEmailOnly));
        Assert.Equal("工作号（work.user@example.com）", settings.GetTooltipAccountLabel(googleLabeled));
        Assert.Equal("登录顺序 3", settings.GetTooltipAccountLabel(googleNoEmail));
        Assert.Equal("主账号", settings.GetTooltipAccountLabel(workBuddyLabeled));

        var snapshot = new AiQuotaSnapshot
        {
            AccountId = googleEmailOnly.AccountId,
            Provider = AiQuotaProviderKind.AntigravityWeb,
            DisplayName = "Antigravity",
            AccountLabel = "al***@example.com",
            Succeeded = true,
            FetchedAt = Now,
            Windows = [new QuotaWindow { Label = "5 小时", RemainingPercent = 80.0 }],
        };

        string ringTooltip = CapsuleSummary.FormatQuotaRingTooltip(
            snapshot,
            Now,
            settings.GetTooltipAccountLabel(googleEmailOnly));
        string textTooltip = CapsuleSummary.FormatAiTooltip(
            snapshot,
            Now,
            settings.GetTooltipAccountLabel(googleEmailOnly));

        Assert.StartsWith("Antigravity · alpha.user@example.com · ", ringTooltip, StringComparison.Ordinal);
        Assert.StartsWith("Antigravity · alpha.user@example.com：", textTooltip, StringComparison.Ordinal);
    }

    [Fact]
    public void HiddenOnIslandEntries_NormalizeAndKeyMatching_RespectsProviderCaseAndAccountCase()
    {
        var store = new JsonSettingsStore(_settingsPath);
        PawlandSettings root = PawlandSettings.CreateDefault();
        AiQuotaSettings settings = root.Island.AiQuota;
        QuotaEntryKey googleKey = QuotaEntryKey.Create("Acc_Google", AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey workBuddyKey = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.WorkBuddy);

        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "Acc_Google",
            Family = QuotaAccountFamily.Google,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
        });
        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = QuotaEntryKey.DefaultAccountId,
            Family = QuotaAccountFamily.WorkBuddy,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.WorkBuddy, Enabled = true }],
        });

        settings.HiddenOnIslandEntries =
        [
            "Acc_Google:geminiweb",
            "Acc_Google:GeminiWeb",
            "acc_google:GeminiWeb",
            "invalid-key",
            "orphan_account:WorkBuddy",
        ];

        store.Save(root);
        AiQuotaSettings normalized = store.Load().Island.AiQuota;

        Assert.Equal(["Acc_Google:GeminiWeb"], normalized.HiddenOnIslandEntries);
        Assert.True(normalized.IsEntryHiddenOnIsland(googleKey));
        Assert.False(normalized.IsEntryHiddenOnIsland(QuotaEntryKey.Create("acc_google", AiQuotaProviderKind.GeminiWeb)));

        Assert.True(normalized.SetEntryHiddenOnIsland(workBuddyKey, true));
        Assert.True(normalized.RemoveAccount(QuotaAccountFamily.Google, "Acc_Google"));
        Assert.False(normalized.IsEntryHiddenOnIsland(googleKey));
        Assert.True(normalized.IsEntryHiddenOnIsland(workBuddyKey));

        Assert.True(normalized.DetachProvider(AiQuotaProviderKind.WorkBuddy));
        Assert.Empty(normalized.HiddenOnIslandEntries);
    }

    [Fact]
    public void AiQuotaCarouselState_WhenAllEnabledEntriesHidden_ReturnsNull()
    {
        var settings = new AiQuotaSettings
        {
            CarouselMode = AiQuotaCarouselMode.OnLatestRefresh,
        };
        QuotaEntryKey geminiKey = QuotaEntryKey.Create("acc_google", AiQuotaProviderKind.GeminiWeb);
        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_google",
            Family = QuotaAccountFamily.Google,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
        });
        settings.SetEntryHiddenOnIsland(geminiKey, true);

        var carousel = new AiQuotaCarouselState(settings);
        var snapshot = new AiQuotaSnapshot
        {
            AccountId = geminiKey.AccountId,
            Provider = AiQuotaProviderKind.GeminiWeb,
            DisplayName = "Gemini",
            Succeeded = true,
            FetchedAt = Now,
            Windows = [new QuotaWindow { Label = "5 小时", RemainingPercent = 50.0 }],
        };

        Assert.Null(carousel.TickEntry([snapshot], Now));
    }

    [Fact]
    public void GetTooltipAccountLabel_NegativeGoogleAuthUser_FallsBackToAccountOrdinal()
    {
        var settings = new AiQuotaSettings();
        QuotaEntryKey googleKey = QuotaEntryKey.Create("acc_neg", AiQuotaProviderKind.GeminiWeb);
        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_neg",
            Family = QuotaAccountFamily.Google,
            GoogleAuthUser = -1,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
        });
        settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "acc_second",
            Family = QuotaAccountFamily.Google,
            GoogleAuthUser = 1,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
        });

        Assert.Equal("账号 1", settings.GetTooltipAccountLabel(googleKey));
    }
}
