# ADR-0007：信息胶囊架构（定位、天气与模型用量）

- 状态：已接受
- 日期：2026-12-01
- 关联：[ADR-0006](./0006-fluent2-ui-design.md)（Fluent 2 视觉规范）、[ADR-0008](./0008-userscript-quota-bridge.md)（篡改猴本地回环桥接）

## 1. 凭据加密与离线缓存

- **加密存储**：`Pawland.Core` 定义 `ISecretStore`（逻辑槽位读写删）；`Pawland.Native` 的 `DpapiSecretStore` 通过 `[LibraryImport]` 调用 Windows DPAPI（当前用户作用域、`CRYPTPROTECT_UI_FORBIDDEN`、应用级熵 `Pawland.SecretStore.v1`），密文按 `<sha256(槽位名)>.bin` 原子写入 `%APPDATA%\Pawland\credentials\`（上限 1 MB）。
- **槽位清单（`SecretSlots`）**：固定槽位为 `QWeatherKey`、`OpenCodeGoApiKey`（默认账号）与 `UserscriptBridgeToken`；多账号 `OpenCodeGo` 使用 `SecretSlots.OpenCodeGoApiKeyFor(accountId)` 按 `opencode-go-api-key.<accountId>` 隔离存储。`settings.json` 严禁包含任何敏感凭据。
- **离线缓存**：快照与定位/映射缓存经源生成 `System.Text.Json` 原子写入 `%APPDATA%\Pawland\cache\`。启动恢复离线缓存时保留原始 `FetchedAt` 且不强制标记 `IsStale = true`，是否过期统一由 `WeatherSnapshot.IsExpiredAt(now)` / `AiQuotaSnapshot.IsExpiredAt(now)`（默认 2 小时或窗口已重置）判定；`IsStale = true` 仅在拉取失败或断网回退旧快照时标记，并附中文原因，不将未知或失败展示为 `0%` 或清空页面。

## 2. 双路径定位与独立自动定位服务（`Pawland.Core/Location/`）

- **术语与政治中性口径**：代码、注释、文档与界面统一使用「中国大陆」与「其他地区」作为分流口径，不使用「国家」「国别」「国内外」等限定词；行政层级展示名仅做相邻同名去重拼接，不附加主权类前缀标签。
- **系统区域与语言信号（`ISystemLocaleProvider`）**：通过 `.NET` 读取系统区域格式（`RegionInfo.CurrentRegion`）与显示语言（`CultureInfo.CurrentUICulture`），不读取 Windows GeoID。区域格式只在首次安装、尚未确定任何城市时决定自动定位的起始接口（`CN` 优先探测 `ipv4.itdog.cn`，非 `CN` 优先探测 `ipwho.is`）；一旦确定过城市，后续方向一律以当前城市所在地区为准，不再读取区域格式。显示语言按各公共接口支持集安全映射后透传（`ipwho.is`、Open-Meteo、和风天气）。
- **当前城市单一真源（`ICurrentPlaceService`）**：城市是天气与定位共同的主体对象，自动探测与手动检索都只是确定它的手段。真源持有位置（`LocationPlace`）、来源（`PlaceOrigin`：`None` / `Auto` / `Manual`）与确定时刻，并对外提供 `Changed` 事件；`WeatherSettings` 以单份位置字段持久化这三项（`settings.json`），不再有第二个存储位置的文件。只有来源为 `Auto` 的城市按 6 小时有效期失效，`Manual` 确定的城市不会过期；`WeatherSettings.LocationMode` 退化为维护策略（由探测还是由用户继续更新城市），不再参与取值分支。
- **路径一：中国大陆（内置离线对照表）**：
  - 由 `tools/build_mainland_regions.py` 基于开源项目 `xiangyuecn/AreaCity-JsSpider-StatsGov`（MIT）离线生成，提取中国大陆 31 个省级行政区的区县级封顶条目 2,849 条（剔除乡镇与边界多边形，直辖市去除虚拟「市辖区」「县」归集层，不设区地级市与省直辖县按两段保留），将高德 `GCJ-02` 中心坐标反解为 `WGS-84` 并附逐级全拼与简拼，gzip 压缩为 `src/Pawland.Core/Location/Data/mainland-regions.tsv.gz` 随程序集嵌入，时区固定为 `Asia/Shanghai`。
  - `MainlandRegionCatalog` 懒加载嵌入资源，全程离线检索（中文、六位代码、层级边界全拼与简拼）；`MatchCity` 仅精确到地级市时取该市代码序首项区县。
- **路径二：其他地区（免 Key HTTPS 公共服务）**：
  - IP 定位主用 `https://ipwho.is/?lang={lang}`，热备 `https://get.geojs.io/v1/ip/geo.json`。
  - 手动检索使用 Open-Meteo Geocoding（`https://geocoding-api.open-meteo.com/v1/search`，透传 `language`，过滤 `country_code == "CN"`），直接获得 `WGS-84` 坐标与 IANA 时区。
- **统一模型与独立调度**：
  - `LocationPlace` 统一承载 `LocationKey`（中国大陆为六位区划代码，其他地区或未匹配区划代码时为 `coord:{lon:F2},{lat:F2}`）、`IsMainlandChina`、`RegionCode`、`FullName`、`ShortName`、`Latitude`、`Longitude`（`WGS-84`）与 `TimeZone`。
  - `LocationSearchService` 执行「内置中国大陆目录优先，本地命中数为 0 时再查其他地区」分流，手动选中的结果写入 `ICurrentPlaceService.ApplyManual`。
  - `AutoLocationService` 按当前城市所在地区选择探测方向（大陆城市先查 `ipv4.itdog.cn` 并用内置对照表匹配，其他地区城市先查 `ipwho.is`，识别出大陆出口时再补查对照表取区县级精度），探测成功后写回 `ICurrentPlaceService.ApplyAutoLocation`，自身不另存城市；暴露 `LocationProbeState`（`Idle / Locating / Resolved / Failed`）与 `StateChanged`，单飞去重（调用方取消不影响共享探测），`Reset` 只让自动定位结果失效并保留城市作为方向依据。仅在存在已启用消费方时按需探测（天气关闭时保持网络静默）。
  - `WeatherCapsuleService` 只读当前城市，不区分定位方式：刷新、退避与缓存逻辑因此只有一套。

## 3. 天气胶囊（`Pawland.Core/Weather/`）

- **数据源与位置转换（`WeatherLocationResolver`）**：
  - **Open-Meteo（默认免 Key）**：直接复用 `LocationPlace` 的 `WGS-84` 坐标与时区，零地理编码请求、零额外缓存。
  - **和风天气（`QWeather`，自备 Key）**：专属 `*.qweatherapi.com` Host 由 `QWeatherProvider.TryNormalizeHost` 校验，API Key 经 `X-QW-Api-Key` 请求头传递。请求次数由服务端按 Key 统计，同一个 Key 可能在多处使用，本地不做计数，失败原因一律按官方 HTTP 状态码与 RFC 7807 `error.type` 判定：`401`、`403` 搭配 `invalid-host` / `account-suspension` / `security-restriction` 时暂停 1 小时，`403` 搭配 `no-credit` / `overdue` 与 `429` 搭配 `over-monthly-limit` 时暂停至下月 1 日，其余 `429` 按 `Retry-After` 暂停。位置反查由同一实现兼任 `IPlaceWeatherLocationResolver`：按 `(LocationKey, QWeather)` 查持久化缓存 `weather-location-map.json`（保留 `Provider` 与 `ProviderRemark`），未命中时请求 `/geo/v2/city/lookup?location={lon:F2},{lat:F2}&lang={lang}&number=1`，用 `TryReadLocationId` 校验官方 `LocationID`（3–12 位 ASCII 字母数字且至少含 1 位数字）；`400` 搭配 `no-such-location`、空结果集或候选缺合法 ID 时回退经纬度且不写缓存，其余失败直接给出原因。实况与 3 日预报分层缓存，逐日预报在内存中按「地点参数 + 日期」复用，预报失败时保留已取得的实况；请求优先使用 `LocationID` 并透传 `lang`。
- **配置与调度**：
  - `WeatherSettings` 保存数据源、定位方式、和风 Host、刷新间隔（10 / 15 / 30 / 60 分钟，默认 15 分钟），以及当前城市的 7 个非敏感位置字段与来源、确定时刻；城市信息不完整时 `Normalize()` 清除来源与确定时刻，并把定位方式回退至 `WeatherLocationMode.Auto`。
  - `WeatherCapsuleService` 消费 `ICurrentPlaceService`，支持单飞去重、指数退避（上限 60 分钟）与熔断冷却，`snapshot.CityName` 固定展示末级 `ShortName`。
- **设置页与灵动岛展示约束**：
  - 手动选择采用单行可编辑 `ComboBox`（`CityBox`，`Width="320"`、`Height="34"`、`IsEditable="True"`、`IsTextSearchEnabled="False"`、`StaysOpenOnEdit="True"`），优先本地过滤内置大陆表，本地无命中时防抖查询其他地区接口；
  - `AutoCityRow` 直接订阅 `AutoLocationService` 状态，并展示 `ICurrentPlaceService` 的当前城市完整地名；非模态提示统一走设置窗口顶部浮层 `SettingsWindow.ShowHint(...)`（无页面底部 `StatusText`）；
  - 灵动岛展开卡片与收起态悬停提示仅展示 `ShortName`。

## 4. 模型用量胶囊（`Pawland.Core/AiQuota/`）

- **来源与展示分类（共 8 源）**：
  - **额度百分比类（4 源）**：`GeminiWeb`、`OpenCodeGo`、`AntigravityWeb`、`StitchWeb`；灵动岛使用双层圆环（外环 5 小时 / 滚动、内环每周；Stitch 单窗口落外环），设置页使用横向进度条。
  - **积分 / 余额桶双环类（2 源）**：`WorkBuddy`（积分包与 7 天内过期汇总）与 `AiStudioBillingWeb`（Gemini API 可用赠金、其他赠金与本月费用）；灵动岛与设置页均采用无时间刻度的双层圆环（外环 7 天内过期已用比例、内环剩余额度已用比例；缺少可用比例时收起态回退至文本槽位）。
  - **纯余额 / 点数类（2 源）**：`DeepSeekWeb`（账户余额与当日用量）与 `GoogleFlowWeb`（Flow 剩余点数与重置时间，并产出账号优先套餐等级）；灵动岛收起态以余额 / 点数文本展示，展开卡片统一复用精简 `ProviderCard` 列表。
- **公共积分/赠金汇总抽象（`CreditBucketSummary`）**：`WorkBuddy` 积分包与 `AiStudioBillingWeb` 赠金包统一由 `Pawland.Core/Capsules/CreditBucketSummary.cs` 以 `CreditBucket`（可用 / 已用 / 总额 / 单位 / 过期时刻 / 资格标记）纯函数聚合计算总剩余、总已用、总容量、剩余比例、最早过期时刻及可选即将过期窗口。
- **多账号与自定义排序**：
  - Core 层统一以 `QuotaEntryKey(AccountId, Provider)` 为快照、缓存、轮播与调度主键；`AiQuotaSettings.Accounts` 持久化多账号配置（`Google` 与 `OpenCodeGo` 均支持多账号，既有单账号配置在 `Normalize()` 时平滑迁移为 `AccountId = "default"`）。
  - **控制面与配置所有权分工**：API 直连来源（`OpenCodeGo`）由桌面端独立管理，新增弹窗每次均以空白表单创建独立 `accountId` 与加密密钥槽，编辑通过独立弹窗完成；浏览器同步来源（Google 系、`WorkBuddy`、`DeepSeekWeb`）的配置主权归浏览器侧统一管理，桌面端仅接收并持久化回抛的账号清单与额度快照，在设置页与灵动岛展开卡片均提供拖拽排序（`DisplayOrder`）及仅影响灵动岛显示的显隐控制（`HiddenOnIslandEntries` / 眼睛图标，不影响浏览器端配置主权），设置页另保留跳转浏览器配置页入口。
  - `AiQuotaSettings.DisplayOrder` 按 `QuotaEntryKey` 粒度保存用户自定义展示顺序，由 `ResolveOrderedEntries()` 统一驱动灵动岛收起态（全部铺开与定时轮播）、固定来源选择以及展开面板卡片列表顺序。
- **采集分工**：`OpenCodeGo` 使用个人 API Key（按账号加密槽位）+ HTTP 直连 `GET https://opencode.ai/inference/go/v1/usage`；其余 7 个网页源由浏览器同步扩展或篡改猴脚本原位采集并经本机回环桥接推送（详见 ADR-0008）。默认全部来源关闭，首次安装零外部请求。
- **快照与调度**：
  - `AiQuotaSnapshot`（含 `AccountId`）/ `QuotaWindow` 内部以剩余比例存储，展示时统一换算为已用百分比并按三档语义色（`< 80%` 绿、`80%–99%` 黄、`≥ 100%` 红）着色，附带 `ResetCountdown` / `ResetPrecision` 与可选 `UsedAmount` / `TotalAmount`。
  - 后台调度由桌面端 `AiQuotaSyncQueue` 统一管理所有卡片（浏览器同步源与 API Key 直连源），共用同一个 `StaggeredPollIntervalMinutes`（默认 2 分钟）常规门控、按最久未更新轮转排序与手动优先队列（3 分钟派发租约）；两侧仅执行方式不同（浏览器经 `/v1/bridge/plan` 领单、直连源由 `CapsuleCoordinator` 独立 `PeriodicTimer` 按需出队并互相对在线的另一端让位），均不随岛体显隐暂停，总开关关闭或无直连来源时自动停表保持零功耗。收起态单源轮播支持「按最新更新切换（默认）/ 自定义间隔 / 固定单源」。
