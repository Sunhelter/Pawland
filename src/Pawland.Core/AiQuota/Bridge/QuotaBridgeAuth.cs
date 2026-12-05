using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Pawland.Core.Security;

namespace Pawland.Core.AiQuota.Bridge;

/// <summary>
/// 桥接服务的配对状态机（ADR-0008）：统一管理持久令牌与一次性配对码。
/// </summary>
/// <remarks>
/// <para><b>持久令牌</b>：256-bit 随机串按 Base64Url 编码，仅经 <see cref="ISecretStore"/>
/// 持久化存储，进程内也仅保存在当前实例中，不对外暴露——需要校验的调用方统一通过
/// <see cref="TryValidateToken"/> 验证。</para>
/// <para><b>一次性配对码</b>：128-bit 随机串，默认 120 秒有效期、单次使用即作废，重新签发时直接覆盖旧码；
/// 兑换完成后响应中仅返回持久令牌。</para>
/// <para>令牌与配对码的比较均采用 <see cref="CryptographicOperations.FixedTimeEquals"/>，
/// 避免逐字节短路比较泄露前缀匹配信息。</para>
/// </remarks>
public sealed class QuotaBridgeAuth
{
    /// <summary>持久令牌的随机字节数（256-bit）。</summary>
    public const int TokenByteCount = 32;

    /// <summary>一次性配对码的随机字节数（128-bit）。</summary>
    public const int PairingCodeByteCount = 16;

    /// <summary>配对码默认有效期。</summary>
    public static readonly TimeSpan DefaultPairingCodeLifetime = TimeSpan.FromSeconds(120);

    private readonly Lock _gate = new();
    private readonly ISecretStore _store;
    private readonly Func<DateTimeOffset> _clock;

    private string? _token;
    private bool _loaded;
    private string _pairingCode = string.Empty;
    private DateTimeOffset _pairingExpiresAt;

    /// <summary>初始化桥接服务的配对状态机。</summary>
    /// <param name="store">凭据存储，令牌写入 <see cref="SecretSlots.UserscriptBridgeToken"/>。</param>
    /// <param name="clock">取当前时间的委托，便于测试配对码过期。</param>
    public QuotaBridgeAuth(ISecretStore store, Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(store);

        _store = store;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>是否已存在持久令牌（脚本曾经配对成功）。</summary>
    public bool IsPaired
    {
        get
        {
            lock (_gate)
            {
                return LoadTokenCore() is not null;
            }
        }
    }

    /// <summary>当前是否存在尚未过期的一次性配对码，供配对页区分「未携带配对码」与「配对码已失效」。</summary>
    public bool HasActivePairingCode
    {
        get
        {
            lock (_gate)
            {
                return _pairingCode.Length > 0 && _clock() < _pairingExpiresAt;
            }
        }
    }

    /// <summary>
    /// 判断给定配对码是否为当前未过期、未使用的有效配对码；不会消费该配对码。
    /// </summary>
    /// <param name="code">待核对的配对码，可以为 <see langword="null"/>。</param>
    /// <returns>与当前配对码一致且仍在有效期内时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// 配对页据此避免「页面显示配对码有效、实际兑换却返回 401」：重新签发配对码后，旧标签页中的
    /// 旧码会如实显示为已失效。比较同样采用恒定时间比较。
    /// </remarks>
    public bool IsActivePairingCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        string presented = code.Trim();

        lock (_gate)
        {
            return _pairingCode.Length > 0
                && _clock() < _pairingExpiresAt
                && FixedTimeEquals(_pairingCode, presented);
        }
    }

    /// <summary>签发一个新的配对码，覆盖此前未使用的旧码。</summary>
    /// <param name="ttl">有效期，必须为正数。</param>
    /// <returns>Base64Url 编码的配对码，用于拼接 <c>http://127.0.0.1:&lt;port&gt;/pair?code=...</c>。</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="ttl"/> 不是正数。</exception>
    public string IssuePairingCode(TimeSpan ttl)
    {
        if (ttl <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(ttl), ttl, "配对码有效期必须大于 0。");
        }

        string code = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(PairingCodeByteCount));

        lock (_gate)
        {
            _pairingCode = code;
            _pairingExpiresAt = _clock() + ttl;
        }

        return code;
    }

    /// <summary>使用一次性配对码换取持久令牌；成功后该配对码立即作废。</summary>
    /// <param name="code">脚本提交的配对码。</param>
    /// <param name="token">换取到的持久令牌；失败时为空串。</param>
    /// <returns>配对码有效且未过期时为 <see langword="true"/>。</returns>
    /// <remarks>令牌不存在时在此生成并持久化；写入凭据存储失败时仍返回内存中的令牌，本次运行不受影响。</remarks>
    public bool TryExchangePairingCode(string? code, out string token)
    {
        token = string.Empty;

        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        string presented = code.Trim();

        lock (_gate)
        {
            if (_pairingCode.Length == 0 || _clock() >= _pairingExpiresAt)
            {
                // 同步清除已过期配对码，避免后续重复校验。
                _pairingCode = string.Empty;
                return false;
            }

            if (!FixedTimeEquals(_pairingCode, presented))
            {
                return false;
            }

            // 单次使用：校验通过后立即作废，再签发或返回持久令牌。
            _pairingCode = string.Empty;
            token = LoadTokenCore() ?? CreateTokenCore();
            return true;
        }
    }

    /// <summary>校验请求头中的 <c>X-Pawland-Token</c>。</summary>
    /// <param name="token">请求头提供的令牌，可以为 <see langword="null"/>。</param>
    /// <returns>与当前持久令牌完全一致时为 <see langword="true"/>。</returns>
    public bool TryValidateToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        lock (_gate)
        {
            string? current = LoadTokenCore();
            return current is not null && FixedTimeEquals(current, token.Trim());
        }
    }

    /// <summary>吊销当前持久令牌：旧脚本将立即收到 401，需重新配对后才能继续同步。</summary>
    /// <returns>成功删除持久化凭据时为 <see langword="true"/>。</returns>
    public bool ResetToken()
    {
        lock (_gate)
        {
            _loaded = true;
            _token = null;
            _pairingCode = string.Empty;

            try
            {
                return _store.Delete(SecretSlots.UserscriptBridgeToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // 即使删除持久化文件失败，内存中也已吊销，本次运行不会再接受旧令牌。
                return false;
            }
        }
    }

    /// <summary>首次使用时从凭据存储读取令牌；无法读取、解密失败或内容为空均按「未配对」处理。</summary>
    private string? LoadTokenCore()
    {
        if (_loaded)
        {
            return _token;
        }

        _loaded = true;

        try
        {
            string? stored = _store.ReadString(SecretSlots.UserscriptBridgeToken);
            _token = string.IsNullOrWhiteSpace(stored) ? null : stored.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _token = null;
        }

        return _token;
    }

    /// <summary>生成并保存新的持久令牌。</summary>
    /// <returns>新令牌；写入凭据存储失败时仍返回内存中的令牌。</returns>
    private string CreateTokenCore()
    {
        string token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenByteCount));
        _token = token;
        _loaded = true;

        try
        {
            _store.WriteString(SecretSlots.UserscriptBridgeToken, token);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // 凭据目录不可写时仍可在当前运行会话中使用，下次启动需重新配对。
        }

        return token;
    }

    /// <summary>恒定时间比较两段文本：先比长度再逐字节比较，不提前退出。</summary>
    /// <param name="expected">期望值（本类持有的令牌或配对码）。</param>
    /// <param name="actual">调用方提交的值。</param>
    private static bool FixedTimeEquals(string expected, string actual)
    {
        byte[] left = Encoding.UTF8.GetBytes(expected);
        byte[] right = Encoding.UTF8.GetBytes(actual);

        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }
}
