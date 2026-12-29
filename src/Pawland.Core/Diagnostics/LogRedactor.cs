using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pawland.Core.Diagnostics;

/// <summary>
/// 日志脱敏与摘要工具
/// </summary>
public static partial class LogRedactor
{
    private const string RedactedPlaceholder = "[redacted]";
    private const string RedactedIpPlaceholder = "[redacted-ip]";
    private const string RedactedAvatarPath = "/[avatar]";
    private const string QWeatherHostSuffix = ".qweatherapi.com";
    private const string MaskedQWeatherHost = "***.qweatherapi.com";
    private const int MaxJsonDepth = 4;

    /// <summary>
    /// 脱敏邮箱地址，非法格式返回空串
    /// </summary>
    public static string MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return string.Empty;
        }

        string trimmed = email.Trim();
        int atIndex = trimmed.IndexOf('@', StringComparison.Ordinal);
        if (atIndex <= 0 || atIndex >= trimmed.Length - 1)
        {
            return string.Empty;
        }

        if (trimmed.IndexOf('@', atIndex + 1) >= 0)
        {
            return string.Empty;
        }

        foreach (char ch in trimmed)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                return string.Empty;
            }
        }

        ReadOnlySpan<char> local = trimmed.AsSpan(0, atIndex);
        ReadOnlySpan<char> domain = trimmed.AsSpan(atIndex + 1);

        int dotIndex = domain.IndexOf('.');
        if (dotIndex <= 0
            || dotIndex >= domain.Length - 1
            || domain[0] == '.'
            || domain[^1] == '.'
            || domain.Contains("..", StringComparison.Ordinal))
        {
            return string.Empty;
        }

        int visiblePrefixLength = local.Length <= 2 ? 1 : 2;
        return string.Concat(local[..visiblePrefixLength], "***@", domain);
    }

    /// <summary>
    /// 格式化脱敏后的 HTTP 请求目标
    /// </summary>
    public static string FormatHttpTarget(Uri? uri)
    {
        if (uri is null)
        {
            return string.Empty;
        }

        if (!uri.IsAbsoluteUri)
        {
            string raw = uri.OriginalString;
            int cut = raw.IndexOfAny(['?', '#']);
            return CollapseWhitespace(cut < 0 ? raw : raw[..cut]);
        }

        string host = uri.Host;
        string authority;
        if (host.Length > QWeatherHostSuffix.Length
            && host.EndsWith(QWeatherHostSuffix, StringComparison.OrdinalIgnoreCase))
        {
            authority = uri.IsDefaultPort
                ? MaskedQWeatherHost
                : string.Concat(MaskedQWeatherHost, ":", uri.Port.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            authority = uri.Authority;
        }

        string path = IsAvatarHost(host) ? RedactedAvatarPath : uri.AbsolutePath;
        return string.Concat(uri.Scheme, "://", authority, path);
    }

    private static bool IsAvatarHost(string host)
        => IsDomainOrSubdomain(host, "googleusercontent.com")
            || IsDomainOrSubdomain(host, "ggpht.com");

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

    /// <summary>
    /// 清洗敏感文本并按上限截断
    /// </summary>
    public static string RedactSensitiveText(string? text, int maxLength = 240)
    {
        if (string.IsNullOrWhiteSpace(text) || maxLength <= 0)
        {
            return string.Empty;
        }

        int scanLimit = (int)Math.Min(Math.Max((long)maxLength * 4, 2048L), int.MaxValue);
        string candidate = text.Length > scanLimit ? text[..scanLimit] : text;

        string redacted = AuthSchemeRegex().Replace(candidate, "$1 " + RedactedPlaceholder);

        redacted = QuotedCookieHeaderRegex().Replace(redacted, "$1\"" + RedactedPlaceholder + "\"");
        redacted = UnquotedCookieHeaderRegex().Replace(redacted, "$1" + RedactedPlaceholder);

        redacted = QuotedSensitiveKeyValueRegex().Replace(redacted, "$1\"" + RedactedPlaceholder + "\"");
        redacted = UnquotedSensitiveKeyValueRegex().Replace(redacted, "$1" + RedactedPlaceholder);

        redacted = BillingAccountPathRegex().Replace(redacted, "$1" + RedactedPlaceholder);
        redacted = WindowsUserPathRegex().Replace(redacted, "$1[user-dir]");

        redacted = EmailRegex().Replace(
            redacted,
            static match =>
            {
                string masked = MaskEmail(match.Value);
                return masked.Length > 0 ? masked : match.Value;
            });

        redacted = IPv4Regex().Replace(
            redacted,
            static match => match.Value.StartsWith("127.", StringComparison.Ordinal)
                ? match.Value
                : RedactedIpPlaceholder);

        redacted = IPv6Regex().Replace(
            redacted,
            static match => IsLoopbackIPv6(match.Value)
                ? match.Value
                : RedactedIpPlaceholder);

        string collapsed = CollapseWhitespace(redacted);
        return Truncate(collapsed, maxLength);
    }

    private static bool IsLoopbackIPv6(string value)
        => string.Equals(value, "::1", StringComparison.Ordinal)
            || string.Equals(value, "0:0:0:0:0:0:0:1", StringComparison.Ordinal);

    /// <summary>
    /// 提取并脱敏上游错误响应体摘要
    /// </summary>
    public static string SummarizeErrorBody(string? body, int maxLength = 200)
    {
        if (string.IsNullOrWhiteSpace(body) || maxLength <= 0)
        {
            return string.Empty;
        }

        string cleaned = StripXssiPrefix(body);
        if (cleaned.Length == 0)
        {
            return string.Empty;
        }

        string? extracted = TryExtractJsonErrorSummary(cleaned);
        if (string.IsNullOrWhiteSpace(extracted))
        {
            int rawPrefixLimit = Math.Max(maxLength * 4, 1024);
            extracted = cleaned.Length <= rawPrefixLimit ? cleaned : cleaned[..rawPrefixLimit];
        }

        return RedactSensitiveText(extracted, maxLength);
    }

    private static string StripXssiPrefix(string body)
    {
        ReadOnlySpan<char> span = body.AsSpan().TrimStart();
        if (span.StartsWith(")]}'", StringComparison.Ordinal))
        {
            span = span[4..].TrimStart();
            if (span.Length > 0 && span[0] == ',')
            {
                span = span[1..].TrimStart();
            }
        }

        return span.TrimEnd().ToString();
    }

    private static string? TryExtractJsonErrorSummary(string text)
    {
        if (text.Length == 0 || (text[0] != '{' && text[0] != '['))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            return ExtractFromJsonElement(document.RootElement, depth: 0);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ExtractFromJsonElement(JsonElement element, int depth)
    {
        if (depth > MaxJsonDepth)
        {
            return null;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            return ExtractFromJsonObject(element, depth);
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            return ExtractFromJsonArray(element, depth);
        }

        return null;
    }

    private static string? ExtractFromJsonObject(JsonElement obj, int depth)
    {
        if (TryGetPropertyIgnoreCase(obj, "error", out JsonElement errorElement))
        {
            if (errorElement.ValueKind == JsonValueKind.Object)
            {
                string? nested = FormatObjectErrorFields(errorElement);
                if (!string.IsNullOrWhiteSpace(nested))
                {
                    return nested;
                }
            }
            else if (errorElement.ValueKind == JsonValueKind.String)
            {
                string? errorText = ReadScalar(errorElement);
                string? extra = ReadFirstString(obj, "error_description", "message", "detail");
                string? formatted = CombineErrorParts(ReadFirstScalar(obj, "code"), errorText, extra);
                if (!string.IsNullOrWhiteSpace(formatted))
                {
                    return formatted;
                }
            }
        }

        string? direct = FormatObjectErrorFields(obj);
        if (!string.IsNullOrWhiteSpace(direct))
        {
            return direct;
        }

        if (TryGetPropertyIgnoreCase(obj, "errors", out JsonElement errorsElement)
            && errorsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in errorsElement.EnumerateArray())
            {
                string? nested = ExtractFromJsonElement(item, depth + 1);
                if (!string.IsNullOrWhiteSpace(nested))
                {
                    return nested;
                }
            }
        }

        return null;
    }

    private static string? FormatObjectErrorFields(JsonElement obj)
    {
        string? code = ReadFirstScalar(obj, "code");
        string? status = ReadFirstString(obj, "status");
        string? message = ReadFirstString(obj, "message", "detail", "msg", "error_description");

        if (message is null
            && TryGetPropertyIgnoreCase(obj, "detail", out JsonElement detailObj)
            && detailObj.ValueKind == JsonValueKind.Object)
        {
            message = ReadFirstString(detailObj, "message", "error", "reason");
        }

        return CombineErrorParts(code, status, message);
    }

    private static string? ExtractFromJsonArray(JsonElement array, int depth)
    {
        foreach (JsonElement item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object)
            {
                string? fromObject = ExtractFromJsonObject(item, depth + 1);
                if (!string.IsNullOrWhiteSpace(fromObject))
                {
                    return fromObject;
                }
            }
        }

        string? rpcCode = null;
        string? rpcStatus = null;
        string? rpcMessage = null;
        CollectRpcArrayError(array, depth, ref rpcCode, ref rpcStatus, ref rpcMessage);

        return CombineErrorParts(rpcCode, rpcStatus, rpcMessage);
    }

    private static void CollectRpcArrayError(
        JsonElement array,
        int depth,
        ref string? rpcCode,
        ref string? rpcStatus,
        ref string? rpcMessage)
    {
        if (depth > MaxJsonDepth)
        {
            return;
        }

        int index = 0;
        bool skipRpcId = false;

        foreach (JsonElement item in array.EnumerateArray())
        {
            if (rpcCode is not null && rpcStatus is not null && rpcMessage is not null)
            {
                return;
            }

            int currentIndex = index++;
            if (skipRpcId && currentIndex == 1 && item.ValueKind == JsonValueKind.String)
            {
                continue;
            }

            switch (item.ValueKind)
            {
                case JsonValueKind.Number:
                    if (rpcCode is null && item.TryGetInt64(out long numericCode))
                    {
                        rpcCode = numericCode.ToString(CultureInfo.InvariantCulture);
                    }

                    break;

                case JsonValueKind.String:
                    string? text = ReadScalar(item);
                    if (currentIndex == 0 && string.Equals(text, "wrb.fr", StringComparison.OrdinalIgnoreCase))
                    {
                        skipRpcId = true;
                        break;
                    }

                    if (string.IsNullOrWhiteSpace(text) || IsGoogleRpcEnvelopeMarker(text))
                    {
                        break;
                    }

                    if (rpcStatus is null && IsErrorCodeToken(text))
                    {
                        rpcStatus = text;
                    }
                    else if (rpcMessage is null)
                    {
                        rpcMessage = text;
                    }

                    break;

                case JsonValueKind.Array:
                    CollectRpcArrayError(item, depth + 1, ref rpcCode, ref rpcStatus, ref rpcMessage);
                    break;

                case JsonValueKind.Object:
                    string? fromObject = ExtractFromJsonObject(item, depth + 1);
                    if (!string.IsNullOrWhiteSpace(fromObject) && rpcMessage is null)
                    {
                        rpcMessage = fromObject;
                    }

                    break;
            }
        }
    }

    private static bool IsGoogleRpcEnvelopeMarker(string value)
        => string.Equals(value, "wrb.fr", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "er", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "di", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "e", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "af.httprm", StringComparison.OrdinalIgnoreCase);

    private static bool IsErrorCodeToken(string value)
    {
        if (value.Length is < 3 or > 48)
        {
            return false;
        }

        bool hasLetter = false;
        foreach (char ch in value)
        {
            if (ch is >= 'A' and <= 'Z')
            {
                hasLetter = true;
                continue;
            }

            if (ch is >= '0' and <= '9' or '_')
            {
                continue;
            }

            return false;
        }

        return hasLetter;
    }

    private static string? CombineErrorParts(string? code, string? status, string? message)
    {
        string head;
        if (!string.IsNullOrWhiteSpace(code) && !string.IsNullOrWhiteSpace(status))
        {
            head = string.Concat(code, " ", status);
        }
        else if (!string.IsNullOrWhiteSpace(code))
        {
            head = code;
        }
        else if (!string.IsNullOrWhiteSpace(status))
        {
            head = status;
        }
        else
        {
            head = string.Empty;
        }

        if (head.Length == 0)
        {
            return string.IsNullOrWhiteSpace(message) ? null : message;
        }

        return string.IsNullOrWhiteSpace(message)
            ? head
            : string.Concat(head, ": ", message);
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (JsonProperty property in obj.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string? ReadFirstScalar(JsonElement obj, params string[] names)
    {
        foreach (string name in names)
        {
            if (TryGetPropertyIgnoreCase(obj, name, out JsonElement element))
            {
                string? value = ReadScalar(element);
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }

        return null;
    }

    private static string? ReadFirstString(JsonElement obj, params string[] names)
    {
        foreach (string name in names)
        {
            if (TryGetPropertyIgnoreCase(obj, name, out JsonElement element)
                && element.ValueKind == JsonValueKind.String)
            {
                string? value = ReadScalar(element);
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }

        return null;
    }

    private static string? ReadScalar(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString()?.Trim(),
        JsonValueKind.Number => element.GetRawText(),
        _ => null,
    };

    private static string CollapseWhitespace(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        bool lastWasSpace = false;

        foreach (char ch in value.Trim())
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace)
                {
                    builder.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            builder.Append(ch);
            lastWasSpace = false;
        }

        return builder.ToString().Trim();
    }

    private static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        if (maxLength == 1)
        {
            return "…";
        }

        return string.Concat(value.AsSpan(0, maxLength - 1).TrimEnd(), "…");
    }

    [GeneratedRegex(
        @"\b(Bearer|Basic|SAPISID(?:1P|3P)?HASH)\s+[^\s,;'" + "\"" + @"}\]]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AuthSchemeRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9_-])([""']?(?:set-cookie|cookie)[""']?\s*[:=]\s*)(?:""[^""\r\n]*""|'[^'\r\n]*')",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuotedCookieHeaderRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9_-])((?:set-cookie|cookie)\s*[:=]\s*)(?!""\[redacted\]"")[^\r\n]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnquotedCookieHeaderRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9_-])([""']?(?:authorization|x-pawland-token|x-qw-api-key|api[-_]?key|user[-_]?token|access[-_]?token|refresh[-_]?token|id[-_]?token|client[-_]?secret|billing[-_]?account[-_]?id|ebp|token|secret|password|code|sapisid|snlm0e)[""']?\s*[:=]\s*)(?:""[^""\r\n]*""|'[^'\r\n]*')",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuotedSensitiveKeyValueRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9_-])([""']?(?:authorization|x-pawland-token|x-qw-api-key|api[-_]?key|user[-_]?token|access[-_]?token|refresh[-_]?token|id[-_]?token|client[-_]?secret|billing[-_]?account[-_]?id|ebp|token|secret|password|code|sapisid|snlm0e)[""']?\s*[:=]\s*)(?!(?:Bearer|Basic|SAPISID(?:1P|3P)?HASH)\s+\[redacted\])(?!""?\[redacted\]""?)[^\s&;,\}\]\""'\r\n]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnquotedSensitiveKeyValueRegex();

    [GeneratedRegex(
        @"(billingAccounts/)[^/\s""'&;,\}\]]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BillingAccountPathRegex();

    [GeneratedRegex(
        @"([A-Za-z]:[\\/]Users[\\/])(?:[^\\/:*?""'<>|\r\n=,&;]+(?=[\\/])|[^\\/\s""'<>|]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsUserPathRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9._%+-])[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}(?![A-Za-z0-9.-])",
        RegexOptions.CultureInvariant)]
    private static partial Regex EmailRegex();

    [GeneratedRegex(
        @"(?<![0-9.])(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?:\.(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)){3}(?![0-9.])",
        RegexOptions.CultureInvariant)]
    private static partial Regex IPv4Regex();

    [GeneratedRegex(
        @"(?<![0-9A-Fa-f:])(?:(?:[0-9A-Fa-f]{1,4}:){7}[0-9A-Fa-f]{1,4}|(?:[0-9A-Fa-f]{1,4}:){1,6}:[0-9A-Fa-f]{1,4}|(?:[0-9A-Fa-f]{1,4}:){1,5}(?::[0-9A-Fa-f]{1,4}){1,2}|(?:[0-9A-Fa-f]{1,4}:){1,4}(?::[0-9A-Fa-f]{1,4}){1,3}|(?:[0-9A-Fa-f]{1,4}:){1,3}(?::[0-9A-Fa-f]{1,4}){1,4}|(?:[0-9A-Fa-f]{1,4}:){1,2}(?::[0-9A-Fa-f]{1,4}){1,5}|[0-9A-Fa-f]{1,4}:(?::[0-9A-Fa-f]{1,4}){1,6}|:(?::[0-9A-Fa-f]{1,4}){1,7}|(?:[0-9A-Fa-f]{1,4}:){1,7}:)(?![0-9A-Fa-f:])",
        RegexOptions.CultureInvariant)]
    private static partial Regex IPv6Regex();
}
