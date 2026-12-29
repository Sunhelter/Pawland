using System.Text.Json;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// Wiz batchexecute 分片解析辅助
/// </summary>
internal static class WizBatchExecuteParser
{
    private const string RpcResultMarker = "wrb.fr";

    private const int MaxChunkDepth = 3;
    private const int MaxLineAttempts = 64;
    private const int MaxBodyAttempts = 256;

    internal static bool LooksLikeLoginPage(string text)
        => text.Contains("accounts.google.com", StringComparison.OrdinalIgnoreCase);

    internal static bool TryFindRpcEntry<TResult>(
        string text,
        string rpcId,
        Func<JsonElement, (bool Found, TResult Value)> readEntry,
        out TResult result)
    {
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();

            if (line.Length == 0 || IsLengthMarker(line))
            {
                continue;
            }

            if (TryFindInFragment(line, rpcId, MaxLineAttempts, readEntry, out result))
            {
                return true;
            }
        }

        return TryFindInFragment(text, rpcId, MaxBodyAttempts, readEntry, out result);
    }

    private static bool TryFindInFragment<TResult>(
        string fragment,
        string rpcId,
        int maxAttempts,
        Func<JsonElement, (bool Found, TResult Value)> readEntry,
        out TResult result)
    {
        result = default!;
        int index = 0;
        int attempts = 0;

        while (index < fragment.Length && attempts < maxAttempts)
        {
            int start = fragment.IndexOf('[', index);
            if (start < 0)
            {
                break;
            }

            attempts++;

            if (TrySliceArray(fragment, start, out string slice))
            {
                try
                {
                    using JsonDocument document = JsonDocument.Parse(slice);
                    if (TryFindEntries(document.RootElement, 0, rpcId, readEntry, out result))
                    {
                        return true;
                    }

                    // 整个数组已解析且不含目标条目时直接跳过，避免大分片下无效耗尽尝试次数。
                    index = start + slice.Length;
                    continue;
                }
                catch (JsonException)
                {
                    // 当前片段并非完整 JSON，继续向后查找下一个数组起点。
                }
            }

            index = start + 1;
        }

        return false;
    }

    private static bool TryFindEntries<TResult>(
        JsonElement element,
        int depth,
        string rpcId,
        Func<JsonElement, (bool Found, TResult Value)> readEntry,
        out TResult result)
    {
        result = default!;

        if (depth > MaxChunkDepth || element.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        if (element.GetArrayLength() >= 3
            && element[0].ValueKind == JsonValueKind.String
            && element[1].ValueKind == JsonValueKind.String)
        {
            if (string.Equals(element[0].GetString(), RpcResultMarker, StringComparison.Ordinal)
                && string.Equals(element[1].GetString(), rpcId, StringComparison.Ordinal))
            {
                (bool found, TResult value) = readEntry(element);
                if (found)
                {
                    result = value;
                    return true;
                }

                return false;
            }

            return false;
        }

        foreach (JsonElement child in element.EnumerateArray())
        {
            if (TryFindEntries(child, depth + 1, rpcId, readEntry, out result))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TrySliceArray(string text, int start, out string slice)
    {
        slice = string.Empty;

        if (start < 0 || start >= text.Length || text[start] != '[')
        {
            return false;
        }

        int depth = 0;
        bool inString = false;
        bool escaped = false;

        for (int index = start; index < text.Length; index++)
        {
            char current = text[index];

            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (current == '\\')
                {
                    escaped = true;
                }
                else if (current == '"')
                {
                    inString = false;
                }

                continue;
            }

            switch (current)
            {
                case '"':
                    inString = true;
                    break;
                case '[':
                    depth++;
                    break;
                case ']':
                    depth--;
                    if (depth == 0)
                    {
                        slice = text[start..(index + 1)];
                        return true;
                    }

                    break;
                default:
                    break;
            }
        }

        return false;
    }

    private static bool IsLengthMarker(string line)
        => line.Length > 0 && line.All(char.IsAsciiDigit);
}
