namespace Pawland.Core.AiQuota.Cdp;

/// <summary>
/// 一次 <c>Runtime.evaluate</c> 的结果。只保留按值返回的 JSON 文本，
/// 避免调用方持有已被释放的 <see cref="System.Text.Json.JsonDocument"/>。
/// </summary>
public sealed class ChromiumEvaluationResult
{
    private ChromiumEvaluationResult(bool succeeded, string? valueJson, string? exceptionText)
    {
        Succeeded = succeeded;
        ValueJson = valueJson;
        ExceptionText = exceptionText;
    }

    /// <summary>页面脚本是否正常执行完成。</summary>
    public bool Succeeded { get; }

    /// <summary>返回值的 JSON 文本（字符串值含引号）；脚本返回 <c>undefined</c> 或执行失败时为 <see langword="null"/>。</summary>
    public string? ValueJson { get; }

    /// <summary>页面脚本抛出的异常描述；成功时为 <see langword="null"/>。</summary>
    public string? ExceptionText { get; }

    /// <summary>构造成功结果。</summary>
    /// <param name="valueJson">返回值的 JSON 文本。</param>
    /// <returns>成功结果。</returns>
    public static ChromiumEvaluationResult Success(string? valueJson)
        => new(true, valueJson, null);

    /// <summary>构造失败结果。</summary>
    /// <param name="exceptionText">中文或原始异常描述，可为空串。</param>
    /// <returns>失败结果。</returns>
    public static ChromiumEvaluationResult Failure(string? exceptionText)
        => new(false, null, string.IsNullOrWhiteSpace(exceptionText) ? "页面脚本执行失败。" : exceptionText);
}
