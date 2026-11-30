using System.Runtime.CompilerServices;

// 测试工程直接校验转义等内部纯逻辑，避免通过 P/Invoke 反查菜单文本。
[assembly: InternalsVisibleTo("Pawland.Native.Tests")]
