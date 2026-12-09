using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace TUnit.Engine.Discovery;

/// <summary>
/// Whether code compiled into one assembly can use another assembly's internal members, as the C# compiler decides it:
/// the same assembly, or a friend named by <see cref="InternalsVisibleToAttribute"/>. Reflection discovery uses it to
/// accept exactly what source-generated code in the test assembly could reference (internal test methods, #7677, and
/// internal row types, #7904), so both modes agree.
/// </summary>
internal static class FriendAssemblyAccess
{
    private static readonly ConcurrentDictionary<(Assembly Declaring, Assembly Friend), bool> Cache = new();

    /// <summary>Whether <paramref name="accessingAssembly"/> can see the internals of <paramref name="declaringAssembly"/>.</summary>
    internal static bool GrantsInternalsTo(Assembly declaringAssembly, Assembly accessingAssembly)
    {
        if (declaringAssembly == accessingAssembly)
        {
            return true;
        }

        return Cache.GetOrAdd((declaringAssembly, accessingAssembly), static key =>
        {
            var friendName = key.Friend.GetName();
            foreach (var attribute in key.Declaring.GetCustomAttributes<InternalsVisibleToAttribute>())
            {
                if (IsFriendAssembly(attribute.AssemblyName, friendName))
                {
                    return true;
                }
            }

            return false;
        });
    }

    // Matches the compiler's friend check: the simple name must match, and a declaration that names a public key only
    // grants access to an assembly signed with that key. Without this, generated code in a differently signed assembly
    // would not compile, so reflection must not accept what it could not reference.
    internal static bool IsFriendAssembly(string friendDeclaration, AssemblyName candidate)
    {
        AssemblyName declared;
        try
        {
            declared = new AssemblyName(friendDeclaration);
        }
        catch (Exception e) when (e is ArgumentException or FileLoadException)
        {
            return false;
        }

        if (!string.Equals(declared.Name, candidate.Name, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var declaredKey = declared.GetPublicKey();
        if (declaredKey is not { Length: > 0 })
        {
            return true;
        }

        var candidateKey = candidate.GetPublicKey();
        if (candidateKey is null || candidateKey.Length != declaredKey.Length)
        {
            return false;
        }

        for (var i = 0; i < declaredKey.Length; i++)
        {
            if (declaredKey[i] != candidateKey[i])
            {
                return false;
            }
        }

        return true;
    }
}
