namespace Pawland.Core.Weather;

/// <summary>天气请求失败的归类，决定上层是退避重试、暂停自动刷新还是提示用户改配置。</summary>
public enum WeatherFailureKind
{
    /// <summary>没有失败。</summary>
    None = 0,

    /// <summary>网络不可达或服务端返回了非预期的状态码。</summary>
    Network = 1,

    /// <summary>请求超时。</summary>
    Timeout = 2,

    /// <summary>响应不是合法 JSON 或缺少必要字段。</summary>
    InvalidResponse = 3,

    /// <summary>选定的数据源缺少必需凭据（例如和风天气没有填写 Key）。</summary>
    MissingCredential = 4,

    /// <summary>服务端拒绝了访问（HTTP 401/403 或和风业务码 401/403）。</summary>
    Unauthorized = 5,

    /// <summary>请求过于频繁（HTTP 429 或和风业务码 429）。</summary>
    RateLimited = 6,

    /// <summary>本地月度请求配额已用尽，主动熔断。</summary>
    QuotaExceeded = 7,

    /// <summary>此前已触发熔断，本次请求根本没有发出。</summary>
    Paused = 8,

    /// <summary>无法确定城市位置。</summary>
    LocationUnavailable = 9,
}
