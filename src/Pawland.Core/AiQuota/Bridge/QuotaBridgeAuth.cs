using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Pawland.Core.Security;

namespace Pawland.Core.AiQuota.Bridge;

/// <summary>桥接服务的配对状态机（ADR-0008）：持久令牌与一次性配对码，比较一律走恒定时间实现。</summary>
public sealed class QuotaBridgeAuth
{
    public const int TokenByteCount = 32;

    public const int PairingCodeByteCount = 16;

    public static readonly TimeSpan DefaultPairingCodeLifetime = TimeSpan.FromSeconds(120);

    private readonly Lock _gate = new();
    private readonly ISecretStore _store;
    private readonly Func<DateTimeOffset> _clock;

    private string? _token;
    private bool _loaded;
    private string _pairingCode = string.Empty;
    private DateTimeOffset _pairingExpiresAt;

    public QuotaBridgeAuth(ISecretStore store, Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(store);

        _store = store;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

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
                // 删除持久化文件失败时内存中也已吊销，本次运行不再接受旧令牌。
                return false;
            }
        }
    }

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
            // 凭据目录不可写时仍可在当前会话使用，下次启动需重新配对。
        }

        return token;
    }

    // 先比长度再逐字节比较，不提前退出。
    private static bool FixedTimeEquals(string expected, string actual)
    {
        byte[] left = Encoding.UTF8.GetBytes(expected);
        byte[] right = Encoding.UTF8.GetBytes(actual);

        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }
}
