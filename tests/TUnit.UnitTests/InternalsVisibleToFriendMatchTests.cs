using System.Reflection;
using TUnit.Engine.Discovery;

namespace TUnit.UnitTests;

// Reflection discovery treats an internal test method in another assembly as a test only when that
// assembly is a friend the compiler would accept, including the public key of a signed friend (#7677).
public class InternalsVisibleToFriendMatchTests
{
    private static readonly byte[] Key = CreateKey(1);
    private static readonly byte[] OtherKey = CreateKey(2);

    [Test]
    public async Task Name_Only_Declaration_Matches_Unsigned_Assembly()
    {
        var result = ReflectionTestDataCollector.IsFriendAssembly("My.Tests", Candidate("My.Tests", null));
        await Assert.That(result).IsTrue();
    }

    [Test]
    public async Task Name_Only_Declaration_Matches_Signed_Assembly()
    {
        var result = ReflectionTestDataCollector.IsFriendAssembly("My.Tests", Candidate("My.Tests", Key));
        await Assert.That(result).IsTrue();
    }

    [Test]
    public async Task Name_Only_Declaration_Rejects_Different_Name()
    {
        var result = ReflectionTestDataCollector.IsFriendAssembly("My.Tests", Candidate("Other.Tests", null));
        await Assert.That(result).IsFalse();
    }

    [Test]
    public async Task Declaration_With_Key_Matches_Same_Key()
    {
        var result = ReflectionTestDataCollector.IsFriendAssembly(Declaration("My.Tests", Key), Candidate("My.Tests", Key));
        await Assert.That(result).IsTrue();
    }

    [Test]
    public async Task Declaration_With_Key_Rejects_Different_Key()
    {
        var result = ReflectionTestDataCollector.IsFriendAssembly(Declaration("My.Tests", Key), Candidate("My.Tests", OtherKey));
        await Assert.That(result).IsFalse();
    }

    [Test]
    public async Task Declaration_With_Key_Rejects_Unsigned_Assembly()
    {
        var result = ReflectionTestDataCollector.IsFriendAssembly(Declaration("My.Tests", Key), Candidate("My.Tests", null));
        await Assert.That(result).IsFalse();
    }

    [Test]
    public async Task Malformed_Declaration_Does_Not_Match()
    {
        var result = ReflectionTestDataCollector.IsFriendAssembly("My.Tests, PublicKey=xyz", Candidate("My.Tests", Key));
        await Assert.That(result).IsFalse();
    }

    private static AssemblyName Candidate(string name, byte[]? publicKey)
    {
        var assemblyName = new AssemblyName(name);
        if (publicKey != null)
        {
            assemblyName.SetPublicKey(publicKey);
        }

        return assemblyName;
    }

    private static string Declaration(string name, byte[] publicKey)
    {
        var hex = new System.Text.StringBuilder(publicKey.Length * 2);
        foreach (var b in publicKey)
        {
            hex.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
        }

        return $"{name}, PublicKey={hex}";
    }

    private static byte[] CreateKey(byte seed)
    {
        var key = new byte[160];
        for (var i = 0; i < key.Length; i++)
        {
            key[i] = (byte)(seed * 31 + i);
        }

        return key;
    }
}
