namespace Pawland.Core.Settings;

/// <summary>
/// 配置存储契约。实现必须保证：文件不存在时返回默认值而不是抛异常，
/// 写入要么完整成功、要么保持原文件不变（ADR-0005）。
/// </summary>
public interface ISettingsStore
{
    /// <summary>配置文件的完整路径，供设置界面展示或打开所在目录。</summary>
    string FilePath { get; }

    /// <summary>读取配置；任何读取或解析失败都回退到默认值，不抛异常。</summary>
    /// <returns>可用的配置实例，永不为 <c>null</c>。</returns>
    PawlandSettings Load();

    /// <summary>保存配置，必要时创建目录；写入过程对并发读取不可见。</summary>
    /// <param name="settings">要保存的配置。</param>
    void Save(PawlandSettings settings);
}
