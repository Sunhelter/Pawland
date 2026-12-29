using System.Text;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Native.Security;

namespace Pawland.Native.Tests;

/// <summary>
/// DPAPI 凭据存储的契约测试：密文不含明文、读写往返、覆盖与删除、损坏与跨熵回退、
/// 非法槽位拒绝与并发读写（ADR-0007）。每个测试使用独立临时目录，不触碰用户的 <c>%APPDATA%</c>。
/// </summary>
public sealed class DpapiSecretStoreTests : IDisposable
{
    private const string Slot = SecretSlots.QWeatherKey;

    private readonly string _directory;

    public DpapiSecretStoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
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
    public void Constructor_UsesCredentialsDirectoryByDefault()
    {
        var store = new DpapiSecretStore();

        Assert.Equal(PawlandPaths.CredentialsDirectory, store.CredentialsDirectory);
    }

    [Fact]
    public void Write_DoesNotStorePlaintextOnDisk()
    {
        var store = new DpapiSecretStore(_directory);
        byte[] plaintext = Encoding.UTF8.GetBytes("sk-qweather-secret-value");

        store.Write(Slot, plaintext);

        string file = Assert.Single(Directory.GetFiles(_directory));
        Assert.EndsWith(".bin", file, StringComparison.Ordinal);
        Assert.False(File.ReadAllBytes(file).AsSpan().IndexOf(plaintext) >= 0);
        Assert.DoesNotContain("sk-qweather-secret-value", File.ReadAllText(file, Encoding.Latin1));
    }

    [Fact]
    public void Write_FileIsNamedBySlotHashNotSlotName()
    {
        var store = new DpapiSecretStore(_directory);

        store.Write(Slot, [1, 2, 3]);

        string file = Assert.Single(Directory.GetFiles(_directory));
        Assert.Equal(64 + ".bin".Length, Path.GetFileName(file).Length);
        Assert.DoesNotContain(Slot, Path.GetFileName(file), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Write_Read_RoundTripsChineseText()
    {
        var store = new DpapiSecretStore(_directory);
        const string secret = "和风天气-中文密钥-测试";

        store.WriteString(Slot, secret);

        Assert.Equal(secret, store.ReadString(Slot));
        Assert.Equal(Encoding.UTF8.GetBytes(secret), store.Read(Slot)!);
    }

    [Fact]
    public void Write_Read_EmptyArrayRoundTrips()
    {
        var store = new DpapiSecretStore(_directory);

        store.Write(Slot, []);

        byte[]? value = store.Read(Slot);
        Assert.NotNull(value);
        Assert.Empty(value!);
    }

    [Fact]
    public void Write_OverwritesExistingValue()
    {
        var store = new DpapiSecretStore(_directory);
        store.WriteString(Slot, "第一次写入");

        store.WriteString(Slot, "第二次写入");

        Assert.Equal("第二次写入", store.ReadString(Slot));
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public void Write_CopiesCallerArray()
    {
        var store = new DpapiSecretStore(_directory);
        byte[] plaintext = Encoding.UTF8.GetBytes("原始内容");

        store.Write(Slot, plaintext);
        plaintext.AsSpan().Fill((byte)'x');

        Assert.Equal("原始内容", store.ReadString(Slot));
    }

    [Fact]
    public void Write_NullValue_Throws()
    {
        var store = new DpapiSecretStore(_directory);

        Assert.Throws<ArgumentNullException>(() => store.Write(Slot, null!));
    }

    [Fact]
    public void Write_CiphertextLargerThanReadLimit_ThrowsWithoutCreatingFile()
    {
        var store = new DpapiSecretStore(_directory);

        // 读取侧上限为 1 MB（DpapiSecretStore.MaxCiphertextBytes），写入侧必须同样拦住。
        byte[] oversized = new byte[(1024 * 1024) + 1];

        Assert.Throws<InvalidOperationException>(() => store.Write(Slot, oversized));
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public void Delete_ExistingSlot_ReturnsTrueAndRemovesFile()
    {
        var store = new DpapiSecretStore(_directory);
        store.WriteString(Slot, "待删除");
        Assert.Single(Directory.GetFiles(_directory));

        Assert.True(store.Delete(Slot));
        Assert.Empty(Directory.GetFiles(_directory));
        Assert.Null(store.Read(Slot));
    }

    [Fact]
    public void Delete_MissingSlot_ReturnsFalse()
    {
        var store = new DpapiSecretStore(_directory);

        Assert.False(store.Delete(Slot));
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public void Delete_LockedFile_ThrowsIOException()
    {
        var store = new DpapiSecretStore(_directory);
        store.WriteString(Slot, "待删除");
        string filePath = Assert.Single(Directory.GetFiles(_directory));

        using var holder = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Throws<IOException>(() => store.Delete(Slot));
    }

    [Fact]
    public void Read_MissingSlot_ReturnsNull()
    {
        var store = new DpapiSecretStore(_directory);

        Assert.Null(store.Read(Slot));
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public void Read_CorruptedCiphertext_ReturnsNullAndKeepsFile()
    {
        var store = new DpapiSecretStore(_directory);
        store.WriteString(Slot, "会被篡改的密文");
        string file = Assert.Single(Directory.GetFiles(_directory));

        byte[] payload = File.ReadAllBytes(file);
        for (int index = 0; index < payload.Length; index++)
        {
            payload[index] ^= 0xFF;
        }

        File.WriteAllBytes(file, payload);

        Assert.Null(store.Read(Slot));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Read_EmptyFile_ReturnsNull()
    {
        var store = new DpapiSecretStore(_directory);
        store.WriteString(Slot, "内容");
        string file = Assert.Single(Directory.GetFiles(_directory));
        File.WriteAllBytes(file, []);

        Assert.Null(store.Read(Slot));
    }

    [Fact]
    public void Read_TruncatedCiphertext_ReturnsNull()
    {
        var store = new DpapiSecretStore(_directory);
        store.WriteString(Slot, "会被截断的密文");
        string file = Assert.Single(Directory.GetFiles(_directory));
        byte[] payload = File.ReadAllBytes(file);

        File.WriteAllBytes(file, payload[..(payload.Length / 2)]);

        Assert.Null(store.Read(Slot));
    }

    [Fact]
    public void Read_WithDifferentEntropy_ReturnsNull()
    {
        var writer = new DpapiSecretStore(_directory, "entropy-one"u8.ToArray());
        var reader = new DpapiSecretStore(_directory, "entropy-two"u8.ToArray());
        writer.WriteString(Slot, "跨熵不可读");

        Assert.Equal("跨熵不可读", writer.ReadString(Slot));
        Assert.Null(reader.Read(Slot));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("../escape")]
    [InlineData("sub/dir")]
    [InlineData(".hidden")]
    [InlineData("trailing.")]
    [InlineData("dot..dot")]
    [InlineData("qweather:key")]
    public void Write_InvalidSlot_ThrowsArgumentException(string slot)
    {
        var store = new DpapiSecretStore(_directory);

        Assert.Throws<ArgumentException>(() => store.Write(slot, [1]));
        Assert.Throws<ArgumentException>(() => store.Read(slot));
        Assert.Throws<ArgumentException>(() => store.Delete(slot));
    }

    [Fact]
    public void Write_SlotLongerThanLimit_ThrowsArgumentException()
    {
        var store = new DpapiSecretStore(_directory);
        string slot = new('a', SecretSlots.MaxLength + 1);

        Assert.Throws<ArgumentException>(() => store.Write(slot, [1]));
    }

    [Fact]
    public void ConcurrentReadWrite_StaysConsistent()
    {
        var store = new DpapiSecretStore(_directory);
        byte[] expected = "并发写入的凭据"u8.ToArray();
        store.Write(Slot, expected);

        Parallel.For(0, 200, index =>
        {
            if (index % 3 == 0)
            {
                store.Write(Slot, expected);
            }
            else if (index % 17 == 0)
            {
                store.Delete(Slot);
            }
            else
            {
                byte[]? value = store.Read(Slot);
                Assert.True(value is null || value.AsSpan().SequenceEqual(expected));
            }
        });

        store.Write(Slot, expected);
        Assert.Equal(expected, store.Read(Slot)!);
    }

    [Fact]
    public void SeparateInstances_SeeEachOthersCiphertext()
    {
        var writer = new DpapiSecretStore(_directory, "shared-entropy"u8.ToArray());
        var reader = new DpapiSecretStore(_directory, "shared-entropy"u8.ToArray());

        writer.WriteString(Slot, "同一熵下的另一实例");

        Assert.Equal("同一熵下的另一实例", reader.ReadString(Slot));
    }
}
