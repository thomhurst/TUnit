using System.Buffers;
using System.Collections.Concurrent;
#if NET8_0_OR_GREATER
using System.Collections.Frozen;
#endif
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Microsoft.Testing.Platform.Requests;
using TUnit.Core;
using TUnit.Core.Exceptions;
using TUnit.Core.Helpers;
using TUnit.Engine.Building;
using TUnit.Engine.Building.Interfaces;
using TUnit.Engine.Helpers;
using TUnit.Engine.Services;
using TUnit.Inference;
using TUnit.Engine.Services.TestExecution;

namespace TUnit.Engine.Discovery;

/// Discovers tests at runtime using reflection with assembly scanning and caching
[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection mode isn't used in AOT scenarios")]
[UnconditionalSuppressMessage("Trimming", "IL2062", Justification = "Reflection mode isn't used in AOT scenarios")]
[UnconditionalSuppressMessage("Trimming", "IL2065", Justification = "Reflection mode isn't used in AOT scenarios")]
[UnconditionalSuppressMessage("Trimming", "IL2067:Target parameter argument does not satisfy \'DynamicallyAccessedMembersAttribute\' in call to target method. The parameter of method does not have matching annotations.")]
[UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Reflection mode isn't used in AOT scenarios")]
[UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Reflection mode isn't used in AOT scenarios")]
[UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Reflection mode isn't used in AOT scenarios")]
[UnconditionalSuppressMessage("Trimming", "IL2111:Method with parameters or return value with `DynamicallyAccessedMembersAttribute` is accessed via reflection. Trimmer can\'t guarantee availability of the requirements of the method.")]
[UnconditionalSuppressMessage("AOT", "IL3000", Justification = "Reflection mode isn't used in AOT scenarios")]
[UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Reflection mode isn't used in AOT scenarios")]
[UnconditionalSuppressMessage("Trimming", "IL2055:Either the type on which the MakeGenericType is called can\'t be statically determined, or the type parameters to be used for generic arguments can\'t be statically determined.")]
[UnconditionalSuppressMessage("Trimming", "IL2060:Call to \'System.Reflection.MethodInfo.MakeGenericMethod\' can not be statically analyzed. It\'s not possible to guarantee the availability of requirements of the generic method.")]
internal sealed class ReflectionTestDataCollector : ITestDataCollector
{
    // Per-session state: each TUnitServiceProvider instantiates its own collector, and these
    // fields must not leak between sessions. Under MTP server mode the test host can serve
    // many sessions sequentially or concurrently; static caches here would cause session N+1
    // to see session N's assemblies as "already scanned" and return zero tests (issue #6001).
    private readonly ConcurrentDictionary<Assembly, bool> _scannedAssemblies = new();
    private ImmutableList<TestMetadata> _discoveredTests = ImmutableList<TestMetadata>.Empty;

    // Process-wide caches: pure reflection metadata that doesn't change across sessions.
    private static readonly ConcurrentDictionary<Assembly, Type[]> _assemblyTypesCache = new();
    private static readonly ConcurrentDictionary<Type, MethodInfo[]> _typeMethodsCache = new();

    private static Assembly[] Assemblies => field ??= FindAssemblies();

    private static Assembly[] FindAssemblies()
    {
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();

        if (assemblies.Length == 0)
        {
            return [ Assembly.GetEntryAssembly() ?? Assembly.GetCallingAssembly() ];
        }

        return  assemblies;
    }

    private async Task<List<TestMetadata>> ProcessAssemblyAsync(Assembly assembly, HashSet<Type>? selectedTypes, SemaphoreSlim semaphore)
    {
        await semaphore.WaitAsync().ConfigureAwait(false);
        try
        {
            // A pruned scan covers only some of the assembly's classes, so it must not mark the assembly scanned.
            if (selectedTypes is null && !_scannedAssemblies.TryAdd(assembly, true))
            {
                return [];
            }

            try
            {
                return await DiscoverTestsInAssembly(assembly, selectedTypes).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Create a failed test metadata for the assembly that couldn't be scanned
                var failedTest = CreateFailedTestMetadataForAssembly(assembly, ex);
                return [failedTest];
            }
        }
        finally
        {
            semaphore.Release();
        }
    }

    public Task<IEnumerable<TestMetadata>> CollectTestsAsync(string testSessionId)
    {
        return CollectTestsAsync(testSessionId, filterHints: default);
    }

    public Task<IEnumerable<TestMetadata>> CollectTestsAsync(string testSessionId, ITestExecutionFilter? filter)
    {
        return CollectTestsAsync(testSessionId, MetadataFilterMatcher.ExtractFilterHints(filter));
    }

    private async Task<IEnumerable<TestMetadata>> CollectTestsAsync(string testSessionId, FilterHints filterHints)
    {
#if NET
        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            throw new Exception("Using TUnit Reflection mechanisms isn't supported in AOT mode");
        }
#endif

        var allAssemblies = Assemblies;

        var assembliesList = new List<Assembly>(allAssemblies.Length);
        foreach (var assembly in allAssemblies)
        {
            if (ShouldScanAssembly(assembly))
            {
                assembliesList.Add(assembly);
            }
        }
        var assemblies = assembliesList;

        // Building a class's metadata (data sources, generic inference) is most of the discovery cost, so a
        // filter that names an assembly, namespace or class builds only the classes it can match (#7969).
        // A hint for the method alone matches every type, so it would prune nothing.
        var canPruneTypes = filterHints.AssemblyName != null || filterHints.Namespace != null || filterHints.ClassName != null;

        // Dynamic tests are never pruned, and a builder can give one a [DependsOn] at run time, which the
        // declared attributes do not show. Collect them first so their dependency classes are kept too.
        List<TestMetadata>? dynamicTests = null;
        HashSet<Type>? selectedTypes = null;
        if (canPruneTypes)
        {
            dynamicTests = await DiscoverDynamicTests(testSessionId).ConfigureAwait(false);
            selectedTypes = SelectTypesForFilter(assemblies, filterHints, DependencyClassMatcher.GetDependencyClasses(dynamicTests));
        }

        var maxConcurrency = Math.Max(1, Math.Min(assemblies.Count, Environment.ProcessorCount * 2));
        var semaphore = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        var tasks = new Task<List<TestMetadata>>[assemblies.Count];

        for (var i = 0; i < assemblies.Count; i++)
        {
            var assembly = assemblies[i];
            var index = i;

            tasks[index] = ProcessAssemblyAsync(assembly, selectedTypes, semaphore);
        }

        // Wait for all tasks to complete
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        var totalCount = results.Sum(r => r.Count);
        var newTests = new List<TestMetadata>(totalCount);
        foreach (var tests in results)
        {
            newTests.AddRange(tests);
        }

        // Discover dynamic tests from DynamicTestBuilderAttribute methods
        dynamicTests ??= await DiscoverDynamicTests(testSessionId).ConfigureAwait(false);
        newTests.AddRange(dynamicTests);

        if (selectedTypes is not null)
        {
            // The scanned-assembly set was not updated, so these tests are not kept for later calls either.
            return newTests;
        }

        // Atomic swap - no lock needed for readers
        ImmutableList<TestMetadata> original, updated;
        do
        {
            original = _discoveredTests;
            updated = original.AddRange(newTests);
        } while (Interlocked.CompareExchange(ref _discoveredTests, updated, original) != original);

        return _discoveredTests;
    }

    /// <summary>
    /// Selects the types whose tests the filter can match, as source-generated discovery does, plus every type
    /// a selected type depends on through <see cref="DependsOnAttribute"/>, transitively, so the dependency
    /// expansion after collection still finds those tests. Returns <see langword="null"/>, meaning scan every
    /// type, if the attributes cannot be read.
    /// </summary>
    internal static HashSet<Type>? SelectTypesForFilter(IReadOnlyList<Assembly> assemblies, FilterHints filterHints,
        IEnumerable<Type>? additionalDependencyClasses = null)
    {
        // Compare the assembly name once per assembly: CouldTypeMatch would allocate an AssemblyName per type.
        var typeHints = filterHints with { AssemblyName = null };
        var selected = new HashSet<Type>();
        var pending = new Queue<Type>();

        foreach (var assembly in assemblies)
        {
            // OrdinalIgnoreCase, as FilterHints.CouldTypeMatch: the authoritative TreeNodeFilter matches case-insensitively.
            if (filterHints.AssemblyName != null
                && !string.Equals(assembly.GetName().Name, filterHints.AssemblyName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var type in GetAssemblyTypes(assembly))
            {
                if (typeHints.CouldTypeMatch(type) && selected.Add(type))
                {
                    pending.Enqueue(type);
                }
            }
        }

        try
        {
            HashSet<Type>? visitedDependencyClasses = null;

            void SelectDependencyClass(Type dependencyClass)
            {
                visitedDependencyClasses ??= [];
                if (!visitedDependencyClasses.Add(dependencyClass))
                {
                    return;
                }

                foreach (var assembly in assemblies)
                {
                    foreach (var candidate in GetAssemblyTypes(assembly))
                    {
                        if (!selected.Contains(candidate) && DependencyClassMatcher.CouldSatisfy(candidate, dependencyClass) && selected.Add(candidate))
                        {
                            pending.Enqueue(candidate);
                        }
                    }
                }
            }

            if (additionalDependencyClasses != null)
            {
                foreach (var dependencyClass in additionalDependencyClasses)
                {
                    SelectDependencyClass(dependencyClass);
                }
            }

            while (pending.Count > 0)
            {
                foreach (var dependencyClass in GetDependencyClasses(pending.Dequeue()))
                {
                    SelectDependencyClass(dependencyClass);
                }
            }
        }
        catch (Exception)
        {
            return null;
        }

        return selected;
    }

    // The classes named by the [DependsOn] attributes on a type, its base types and their methods. A dependency
    // without a class refers to the dependent's own class, which is selected already.
    private static IEnumerable<Type> GetDependencyClasses(Type type)
    {
        for (var current = type; current != null && current != typeof(object); current = current.BaseType)
        {
            foreach (var attribute in current.GetCustomAttributes<DependsOnAttribute>(inherit: false))
            {
                if (attribute.ClassMetadata != null)
                {
                    yield return attribute.ClassMetadata;
                }
            }

            foreach (var method in current.GetMethods(TestMethodBindingFlags))
            {
                foreach (var attribute in method.GetCustomAttributes<DependsOnAttribute>(inherit: false))
                {
                    if (attribute.ClassMetadata != null)
                    {
                        yield return attribute.ClassMetadata;
                    }
                }
            }
        }
    }


    // Source generation calls a test method from generated code in the test assembly, so it supports public
    // methods and the internal and protected internal methods that assembly can see. Private, protected and
    // private protected test methods do not compile there, so reflection never treats them as tests (#7677).
    private const BindingFlags TestMethodBindingFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static bool HasSupportedTestMethodAccessibility(MethodInfo method, Type testClass)
    {
        if (method.IsPublic)
        {
            return true;
        }

        if (!method.IsAssembly && !method.IsFamilyOrAssembly)
        {
            return false;
        }

        var declaringAssembly = method.DeclaringType?.Assembly;
        return declaringAssembly != null
            && FriendAssemblyAccess.GrantsInternalsTo(declaringAssembly, testClass.Assembly);
    }

    private static MethodInfo[] GetAllTestMethods([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods)] Type type)
    {
        return _typeMethodsCache.GetOrAdd(type, static t =>
        {
            var methods = new List<MethodInfo>(20);
            // Hiding is decided on the declaration, before class type arguments can
            // make distinct overloads (for example Foo(T) and Foo(string)) coincide.
            // ConcurrentDictionary invokes this factory outside its locks, so looking up
            // the generic definition in the same cache is safe.
            var definitionMethods = t.IsConstructedGenericType ? GetAllTestMethods(t.GetGenericTypeDefinition()) : null;
            var nearerDeclarations = definitionMethods == null ? new List<MethodInfo>(20) : null;
            var currentType = t;

            while (currentType != null && currentType != typeof(object))
            {
                var declarations = currentType.GetMethods(TestMethodBindingFlags);
                foreach (var method in declarations)
                {
                    // Walk from nearest to furthest declarations: overrides at every level
                    // suppress base tests even without [Test]; hiding requires [Test].
                    // A constructed type keeps only methods its generic definition kept, and that list
                    // already passed the accessibility check, so the first branch does not repeat it.
                    if (definitionMethods != null
                        ? !ContainsMethodDefinition(definitionMethods, method)
                        : !HasSupportedTestMethodAccessibility(method, t)
                            || (currentType != t && IsSuppressedByDeclaredMethod(method, nearerDeclarations!)))
                    {
                        continue;
                    }

                    methods.Add(method);
                }
                // Suppressed tests still hide older declarations further up the hierarchy.
                nearerDeclarations?.AddRange(declarations);
                currentType = currentType.BaseType;
            }

            return methods.ToArray();
        });
    }

    private static bool ContainsMethodDefinition(MethodInfo[] methods, MethodInfo method)
    {
        foreach (var candidate in methods)
        {
            if (candidate.MetadataToken == method.MetadataToken && candidate.Module == method.Module)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSuppressedByDeclaredMethod(MethodInfo baseMethod, List<MethodInfo> methods)
    {
        foreach (var derived in methods)
        {
            if (derived.DeclaringType != baseMethod.DeclaringType
                && (OverridesBaseMethod(derived, baseMethod)
                    || (derived.IsDefined(typeof(TestAttribute), inherit: false) && HidesBaseMethod(derived, baseMethod))))
            {
                return true;
            }
        }

        return false;
    }

    private static bool OverridesBaseMethod(MethodInfo derivedMethod, MethodInfo baseMethod)
    {
        if (!derivedMethod.IsVirtual || !baseMethod.IsVirtual)
        {
            return false;
        }

        var derivedDefinition = derivedMethod.GetBaseDefinition();
        var baseDefinition = baseMethod.GetBaseDefinition();
        return derivedDefinition.MetadataToken == baseDefinition.MetadataToken
            && derivedDefinition.Module == baseDefinition.Module;
    }

    private static bool HidesBaseMethod(MethodInfo derivedMethod, MethodInfo baseMethod)
    {
        if (derivedMethod.Name != baseMethod.Name
            || derivedMethod.GetGenericArguments().Length != baseMethod.GetGenericArguments().Length
            || derivedMethod.GetBaseDefinition() != derivedMethod)
        {
            return false;
        }

        var derivedParameters = derivedMethod.GetParameters();
        var baseParameters = baseMethod.GetParameters();
        if (derivedParameters.Length != baseParameters.Length)
        {
            return false;
        }

        for (var i = 0; i < derivedParameters.Length; i++)
        {
            if (!HaveSameSignatureType(derivedParameters[i].ParameterType, baseParameters[i].ParameterType))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HaveSameSignatureType(Type derivedType, Type baseType)
    {
        if (derivedType == baseType)
        {
            return true;
        }

        // Method type parameter names do not form part of a signature. Class type
        // parameters have already been substituted by the constructed base hierarchy.
        if (derivedType.IsGenericParameter && baseType.IsGenericParameter)
        {
            return derivedType.DeclaringMethod != null && baseType.DeclaringMethod != null
                && derivedType.GenericParameterPosition == baseType.GenericParameterPosition;
        }

        if (derivedType.HasElementType && baseType.HasElementType)
        {
            return derivedType.IsArray == baseType.IsArray
                && derivedType.IsByRef == baseType.IsByRef
                && derivedType.IsPointer == baseType.IsPointer
                && (!derivedType.IsArray || derivedType.GetArrayRank() == baseType.GetArrayRank())
                && HaveSameSignatureType(derivedType.GetElementType()!, baseType.GetElementType()!);
        }

        if (!derivedType.IsGenericType || !baseType.IsGenericType
            || derivedType.GetGenericTypeDefinition() != baseType.GetGenericTypeDefinition())
        {
            return false;
        }

        var derivedArguments = derivedType.GetGenericArguments();
        var baseArguments = baseType.GetGenericArguments();
        for (var i = 0; i < derivedArguments.Length; i++)
        {
            if (!HaveSameSignatureType(derivedArguments[i], baseArguments[i]))
            {
                return false;
            }
        }

        return true;
    }

    // Read-many during reflection discovery (one Contains per assembly).
    // Frozen on net8+ for faster lookups.
#if NET8_0_OR_GREATER
    private static readonly System.Collections.Frozen.FrozenSet<string> ExcludedAssemblyNames =
        new HashSet<string>
        {
#else
    private static readonly HashSet<string> ExcludedAssemblyNames =
        new()
        {
#endif
        "mscorlib",
        "System",
        "System.Core",
        "System.Runtime",
        "System.Private.CoreLib",
        "System.Collections",
        "System.Linq",
        "System.Threading",
        "System.Text.RegularExpressions",
        "System.Diagnostics.Debug",
        "System.Runtime.Extensions",
        "System.Collections.Concurrent",
        "System.Text.Json",
        "System.Memory",
        "System.Net.Http",
        "System.IO.FileSystem",
        "System.Console",
        "System.Diagnostics.Process",
        "System.ComponentModel.TypeConverter",
        "System.ComponentModel.Primitives",
        "System.ObjectModel",
        "System.Private.Uri",
        "System.Private.Xml",
        "netstandard",

        // Microsoft platform assemblies
        "Microsoft.CSharp",
        "Microsoft.Win32.Primitives",
        "Microsoft.Win32.Registry",
        "Microsoft.VisualBasic.Core",
        "Microsoft.VisualBasic",

        // TUnit framework assemblies (except test projects)
        "TUnit",
        "TUnit.Core",
        "TUnit.Engine",
        "TUnit.Assertions",

        // Test platform assemblies
        "testhost",
        "Microsoft.TestPlatform.CoreUtilities",
        "Microsoft.TestPlatform.CommunicationUtilities",
        "Microsoft.TestPlatform.CrossPlatEngine",
        "Microsoft.TestPlatform.Common",
        "Microsoft.TestPlatform.PlatformAbstractions",
        "Microsoft.Testing.Platform",

        // Common third-party assemblies
        "Newtonsoft.Json",
        "Castle.Core",
        "Moq",
        "xunit.core",
        "xunit.assert",
        "xunit.execution.desktop",
        "nunit.framework",
        "FluentAssertions",
        "AutoFixture",
        "FakeItEasy",
        "Shouldly",
        "NSubstitute",
        "Rhino.Mocks"
        }
#if NET8_0_OR_GREATER
        .ToFrozenSet()
#endif
        ;

    // Matches whole directory names rather than substrings: a substring test on "ref" also
    // matched user paths such as "C:\src\reflection-tests" or "~/refactoring/", which
    // silently excluded every test assembly from reflection discovery.
    private static readonly string[] ExcludedLocationDirectoryNames =
    [
        "ref",
        "runtimes",
        "Microsoft.NETCore.App",
        "Microsoft.AspNetCore.App",
        "Microsoft.WindowsDesktop.App",
    ];

    internal static bool IsFrameworkOrReferenceAssemblyLocation(string location)
    {
        var directory = Path.GetDirectoryName(location);
        while (!string.IsNullOrEmpty(directory))
        {
            var directoryName = Path.GetFileName(directory);
            foreach (var excluded in ExcludedLocationDirectoryNames)
            {
                if (string.Equals(directoryName, excluded, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            directory = Path.GetDirectoryName(directory);
        }

        return false;
    }

    private static bool ShouldScanAssembly(Assembly assembly)
    {
        var name = assembly.GetName().Name;
        if (name == null)
        {
            return false;
        }

        if (ExcludedAssemblyNames.Contains(name))
        {
            return false;
        }

        if (name.EndsWith(".resources", StringComparison.Ordinal) || name.EndsWith(".XmlSerializers", StringComparison.Ordinal))
        {
            return false;
        }

        if (assembly.IsDynamic)
        {
            return false;
        }

        try
        {
            var location = assembly.Location;
            if (!string.IsNullOrEmpty(location) && IsFrameworkOrReferenceAssemblyLocation(location))
            {
                return false;
            }
        }
        catch
        {
            // In single-file mode, assembly.Location might throw - but we should still scan the assembly
            // Don't return false here, continue with other checks
        }

        var referencedAssemblies = AssemblyReferenceCache.GetReferencedAssemblies(assembly);
        var hasTUnitReference = false;
        foreach (var reference in referencedAssemblies)
        {
            if (reference.Name != null && (reference.Name.StartsWith("TUnit", StringComparison.Ordinal) || reference.Name == "TUnit"))
            {
                hasTUnitReference = true;
                break;
            }
        }

        if (!hasTUnitReference)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Filters the non-null entries out of <see cref="ReflectionTypeLoadException.Types"/>, using a
    /// pooled scratch buffer to avoid the per-failure allocations of the old LINQ Where().ToArray().
    /// </summary>
    private static Type[] FilterLoadedTypes(Type?[]? loadedTypes)
    {
        if (loadedTypes is null || loadedTypes.Length == 0)
        {
            return [];
        }

        var tempArray = ArrayPool<Type>.Shared.Rent(loadedTypes.Length);
        try
        {
            var validCount = 0;
            foreach (var type in loadedTypes)
            {
                if (type != null)
                {
                    tempArray[validCount++] = type;
                }
            }

            if (validCount == 0)
            {
                return [];
            }

            var result = new Type[validCount];
            Array.Copy(tempArray, result, validCount);
            return result;
        }
        finally
        {
            ArrayPool<Type>.Shared.Return(tempArray);
        }
    }

    internal static Type[] GetAssemblyTypes(Assembly assembly)
    {
        return _assemblyTypesCache.GetOrAdd(assembly, asm =>
        {
            try
            {
                return asm.GetTypes();
            }
            catch (ReflectionTypeLoadException reflectionTypeLoadException)
            {
                return FilterLoadedTypes(reflectionTypeLoadException.Types);
            }
            catch (Exception)
            {
                return [];
            }
        });
    }

    private static async Task<List<TestMetadata>> DiscoverTestsInAssembly(Assembly assembly, HashSet<Type>? selectedTypes)
    {
        var discoveredTests = new List<TestMetadata>(100);

        var types = GetAssemblyTypes(assembly);

        if (types.Length == 0)
        {
            return discoveredTests;
        }

        foreach (var type in types)
        {
            if (selectedTypes != null && !selectedTypes.Contains(type))
            {
                continue;
            }

            if (!type.IsClass || IsCompilerGenerated(type))
            {
                continue;
            }

            if (type.IsAbstract)
            {
                continue;
            }

            if (type.IsGenericTypeDefinition)
            {
                var genericTests = await DiscoverGenericTests(type).ConfigureAwait(false);
                discoveredTests.AddRange(genericTests);
                continue;
            }

            MethodInfo[] testMethods;
            try
            {
                // Check if this class inherits tests from base classes
                var inheritsTests = type.IsDefined(typeof(InheritsTestsAttribute), inherit: false);

                if (inheritsTests)
                {
                    // Get all methods including inherited ones
                    // Optimize: Manual filtering instead of LINQ Where().ToArray()
                    var allMethods = GetAllTestMethods(type);
                    var testMethodsList = new List<MethodInfo>();
                    foreach (var method in allMethods)
                    {
                        if (method.IsDefined(typeof(TestAttribute), inherit: false) && !method.IsAbstract)
                        {
                            testMethodsList.Add(method);
                        }
                    }
                    testMethods = testMethodsList.ToArray();
                }
                else
                {
                    var declaredMethods = type.GetMethods(TestMethodBindingFlags);
                    var testMethodsList = new List<MethodInfo>(declaredMethods.Length);
                    foreach (var method in declaredMethods)
                    {
                        if (method.IsDefined(typeof(TestAttribute), inherit: false) && !method.IsAbstract && HasSupportedTestMethodAccessibility(method, type))
                        {
                            testMethodsList.Add(method);
                        }
                    }
                    testMethods = testMethodsList.ToArray();
                }
            }
            catch (Exception)
            {
                continue;
            }

            foreach (var method in testMethods)
            {
                // Resolve method-level generic instantiations
                foreach (var (resolvedMethod, failedMetadata, methodArguments) in ResolveMethodInstantiations(type, method))
                {
                    if (failedMetadata != null)
                    {
                        discoveredTests.Add(failedMetadata);
                        continue;
                    }

                    try
                    {
                        var metadata = BuildTestMetadata(type, resolvedMethod, methodDataSources: methodArguments);
                        discoveredTests.Add(metadata);
                    }
                    catch (Exception ex)
                    {
                        var failedTest = CreateFailedTestMetadata(type, resolvedMethod, ex);
                        discoveredTests.Add(failedTest);
                    }
                }
            }
        }

        return discoveredTests;
    }

    private static async Task<List<TestMetadata>> DiscoverGenericTests(Type genericTypeDefinition)
    {
        var discoveredTests = new List<TestMetadata>(100);

        // Get test methods from the generic type definition first (needed for both data sources and GenerateGenericTest)
        // Optimize: Manual filtering instead of LINQ Where().ToArray()
        var methods = genericTypeDefinition.IsDefined(typeof(InheritsTestsAttribute), inherit: false)
            ? GetAllTestMethods(genericTypeDefinition)
            : genericTypeDefinition.GetMethods(TestMethodBindingFlags);
        var testMethodsList = new List<MethodInfo>();
        foreach (var method in methods)
        {
            if (method.IsDefined(typeof(TestAttribute), inherit: false) && !method.IsAbstract && HasSupportedTestMethodAccessibility(method, genericTypeDefinition))
            {
                testMethodsList.Add(method);
            }
        }
        var testMethods = testMethodsList.ToArray();

        if (testMethods.Length == 0)
        {
            return discoveredTests;
        }

        try
        {
            await DiscoverGenericTestsAsync(discoveredTests, genericTypeDefinition, testMethods).ConfigureAwait(false);
            return discoveredTests;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A failure while discovering one generic class fails that class's tests only, never the whole
            // assembly scan (#7208). Cancellation still stops discovery.
            var failedTests = new List<TestMetadata>(testMethods.Length);
            foreach (var method in testMethods)
            {
                failedTests.Add(CreateFailedTestMetadata(genericTypeDefinition, method, ex));
            }

            return failedTests;
        }
    }

    private static async Task DiscoverGenericTestsAsync(List<TestMetadata> discoveredTests, Type genericTypeDefinition, MethodInfo[] testMethods)
    {
        // Extract class-level data sources that will determine the generic type arguments
        var classDataSources = ReflectionAttributeExtractor.ExtractDataSources(genericTypeDefinition);
        var declaredClassDataSources = classDataSources;

        // Type arguments that break the class's constraints become failed tests for that row or
        // type only, never a failure of the whole assembly scan (#7107).
        var constraintViolations = new ReflectionGenericConstraintViolations(genericTypeDefinition, testMethods);

        // Check for GenerateGenericTest attributes that explicitly specify type arguments
        var generateGenericTestAttributes = genericTypeDefinition.GetCustomAttributes<GenerateGenericTestAttribute>(inherit: false).ToArray();

        // Without class-level data sources, method-level [Arguments] rows may infer the class's type
        // arguments instead (#7106). They do so alongside [GenerateGenericTest], as in the source generator.
        Dictionary<MethodInfo, List<Type[]>>? methodRowTypeArguments = null;
        var methodRowTests = classDataSources.Length == 0
            ? BuildTestsFromMethodRows(genericTypeDefinition, testMethods, generateGenericTestAttributes, out methodRowTypeArguments)
            : null;

        // Class rows whose values go to no type parameter infer no instantiation, so they are not grouped
        // by type. They supply the constructor arguments of the instantiations that method rows infer, and
        // alone they supply no class type argument, so an [Arguments(null)] method row infers object, as in
        // the source generator (#7209).
        var typeFreeClassRows = methodRowTests == null
            ? SplitTypeFreeClassRows(genericTypeDefinition, ref classDataSources)
            : null;

        // With class-level [Arguments] rows, method rows run only on the class instantiation their own values
        // infer (#7118)
        var methodRowClassTypeArguments = methodRowTests == null
            ? InferClassTypeArgumentsOfMethodRows(genericTypeDefinition, testMethods, classDataSources.Length + (typeFreeClassRows?.Length ?? 0),
                nullValuesArrayInfersObject: GenericClassInferencePolicy.NullMethodRowInfersObject(classDataSources.Length > 0, generateGenericTestAttributes.Length > 0),
                inferMethodSources: classDataSources.Length == 0 && typeFreeClassRows != null)
            : null;

        // [GenerateGenericTest] types' class constraint violations are reported before the class rows'
        var generateGenericTestTypeArguments = GetValidGenerateGenericTestTypeArguments(generateGenericTestAttributes, constraintViolations);
        // Method rows that infer types no class row infers build their instance from every class row, so keep
        // them all as discovery read them rather than reading the sources again (#7161)
        var allClassRows = methodRowClassTypeArguments != null && typeFreeClassRows == null && !HasClassArgumentsRows(classDataSources) ? new List<IDataSourceAttribute>(classDataSources.Length) : null;
        // Own-class sources whose types only [GenerateGenericTest] supplies, read on its instantiations (#7208)
        var deferredOwnSources = generateGenericTestAttributes.Length > 0 ? new List<IDataSourceAttribute>() : null;
        var classRowGroups = methodRowTests == null
            ? await GroupClassRowsByTypeArgumentsAsync(genericTypeDefinition, classDataSources, constraintViolations, allClassRows, deferredOwnSources).ConfigureAwait(false)
            : null;

        foreach (var typeArguments in generateGenericTestTypeArguments)
        {
            if (classRowGroups != null && IsInferredByClassRows(classRowGroups, typeArguments))
            {
                // The class rows' instantiation of these types stands for both, as in the source generator (#7118),
                // so it also reads the own-class sources this instantiation would have read (#7208)
                AddDeferredOwnSources(classRowGroups!, typeArguments, deferredOwnSources);
                continue;
            }

            try
            {
                // No class data for GenerateGenericTest - it just provides type arguments
                AddTestsForInstantiation(discoveredTests, genericTypeDefinition, typeArguments, testMethods, classRowSources: null, methodRowTypeArguments, methodRowClassTypeArguments);
            }
            catch (Exception ex)
            {
                discoveredTests.Add(CreateGenericTypeCreationFailedMetadata(genericTypeDefinition, new InvalidOperationException(
                    $"Failed to create concrete type for {genericTypeDefinition.FullName ?? genericTypeDefinition.Name} from [GenerateGenericTest]. " +
                    $"Error: {ex.Message}. " +
                    $"Generic parameter count: {genericTypeDefinition.GetGenericArguments().Length}, " +
                    $"Type arguments provided: {typeArguments.Length}", ex)));
            }
        }

        if (methodRowTests != null)
        {
            discoveredTests.AddRange(methodRowTests);

            // Return any tests discovered from method rows and GenerateGenericTest attributes
            AddConstraintViolationTests(discoveredTests, constraintViolations, classDataSuppliesTypeArguments: false);
            AddUninferredClassTypeFailures(discoveredTests, genericTypeDefinition, testMethods, declaredClassDataSources, generateGenericTestAttributes);
            return;
        }

        // One concrete generic type per distinct set of inferred type arguments, carrying every class row
        // that inferred it, so rows sharing a type each still produce a test (#7106)
        foreach (var (typeArguments, classRowSources, rowCount) in classRowGroups!)
        {
            try
            {
                // Type-free rows also join methods that infer the types established by this class row.
                AddTestsForInstantiation(discoveredTests, genericTypeDefinition, typeArguments, testMethods, classRowSources, methodRowTypeArguments: null, methodRowClassTypeArguments, typeFreeClassRows);
            }
            catch (Exception ex)
            {
                discoveredTests.Add(CreateGenericTypeCreationFailedMetadata(genericTypeDefinition, new InvalidOperationException(
                    $"Failed to create concrete type for {genericTypeDefinition.FullName ?? genericTypeDefinition.Name}. " +
                    $"Error: {ex.Message}. " +
                    $"Generic parameter count: {genericTypeDefinition.GetGenericArguments().Length}, " +
                    $"Type arguments provided: {typeArguments.Length}, " +
                    $"Data rows: {rowCount}", ex)));
            }
        }

        if (methodRowClassTypeArguments != null)
        {
            discoveredTests.AddRange(BuildTestsForMethodRowsWithoutClassRow(genericTypeDefinition, testMethods, methodRowClassTypeArguments, classRowGroups!, allClassRows, typeFreeClassRows, generateGenericTestAttributes));
        }

        // Type-free class rows, split off above, supply no class type argument, so the method rows' types are
        // checked against the class's constraints as without a class row (#7209)
        AddConstraintViolationTests(discoveredTests, constraintViolations, classDataSuppliesTypeArguments: classDataSources.Length > 0);
        AddUninferredClassTypeFailures(discoveredTests, genericTypeDefinition, testMethods, declaredClassDataSources, generateGenericTestAttributes);
    }

    /// <summary>
    /// Whether <paramref name="test"/> was discovered for <paramref name="method"/> of the generic class: the same overload,
    /// not only the same name, so one overload's test cannot hide another overload's failure. A closed class's method keeps
    /// its definition's metadata token.
    /// </summary>
    private static bool IsTestOfMethod(TestMetadata test, Type genericTypeDefinition, MethodInfo method)
    {
        if (test.TestMethodName != method.Name
            || !(test.TestClassType == genericTypeDefinition
                 || test.TestClassType is { IsConstructedGenericType: true } closed && closed.GetGenericTypeDefinition() == genericTypeDefinition))
        {
            return false;
        }

        var parameters = method.GetParameters();
        var testParameters = test.MethodMetadata.Parameters;
        if (testParameters.Length != parameters.Length)
        {
            return false;
        }

        if (testParameters.Length > 0 && testParameters[0].ReflectionInfo is ParameterInfo { Member: MethodBase testMethod })
        {
            return testMethod.MetadataToken == method.MetadataToken && testMethod.Module == method.Module;
        }

        for (var i = 0; i < parameters.Length; i++)
        {
            if (testParameters[i].Name != parameters[i].Name)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Fails, rather than drops, each non-generic test method whose own data sources leave the class type arguments
    /// unknown when no class source or [GenerateGenericTest] supplies them: for example a [MethodDataSource] declaring
    /// object[] rows (#7885), beside a type-free class row or none (#7390). Mirrors the generator's
    /// <c>hasUninferredMethodData</c> failure, with the shared message.
    /// </summary>
    private static void AddUninferredClassTypeFailures(List<TestMetadata> discoveredTests, Type genericTypeDefinition, MethodInfo[] testMethods,
        IDataSourceAttribute[] classDataSources, GenerateGenericTestAttribute[] generateGenericTestAttributes)
    {
        if (generateGenericTestAttributes.Length > 0)
        {
            return;
        }

        foreach (var classDataSource in classDataSources)
        {
            if (!ClassRowSuppliesNoTypeArguments(genericTypeDefinition, classDataSource, includePartialRows: true))
            {
                return;
            }
        }

        foreach (var method in testMethods)
        {
            // Only declared-row sources: other sources' class types are resolved from their values at run time.
            var methodDataSources = ReflectionAttributeExtractor.ExtractDataSources(method);
            if (method.IsGenericMethodDefinition
                || !Array.Exists(method.GetParameters(), static p => p.ParameterType.ContainsGenericParameters)
                || methodDataSources.Length == 0
                || !Array.TrueForAll(methodDataSources, static source => source is MethodDataSourceAttribute or ArgumentsAttribute)
                || !Array.Exists(methodDataSources, static source => source is MethodDataSourceAttribute)
                || discoveredTests.Exists(test => IsTestOfMethod(test, genericTypeDefinition, method)))
            {
                continue;
            }

            discoveredTests.Add(CreateFailedTestMetadata(genericTypeDefinition, method,
                new GenericTypeResolutionException(GenericClassInferencePolicy.UninferredClassTypesMessage)));
        }
    }

    /// <summary>
    /// Closes <paramref name="genericTypeDefinition"/> over <paramref name="typeArguments"/> and adds a test for
    /// every method-level instantiation of each test method, skipping methods whose own [Arguments] rows already
    /// inferred these type arguments (those tests come from <see cref="BuildTestsFromMethodRows"/>).
    /// Method rows that infer class type arguments (<paramref name="methodRowClassTypeArguments"/>) run only on
    /// the instantiation they infer (#7118). A [GenerateGenericTest] instantiation (no
    /// <paramref name="classRowSources"/>) that no method row infers runs every method row.
    /// Throws if the concrete type cannot be created; tests added before the failure are kept.
    /// </summary>
    private static void AddTestsForInstantiation(
        List<TestMetadata> discoveredTests,
        Type genericTypeDefinition,
        Type[] typeArguments,
        MethodInfo[] testMethods,
        IDataSourceAttribute[]? classRowSources,
        Dictionary<MethodInfo, List<Type[]>>? methodRowTypeArguments,
        Type[]?[]?[]? methodRowClassTypeArguments,
        IDataSourceAttribute[]? typeFreeClassRows = null)
    {
        // Create concrete type with validation
        var concreteType = ReflectionGenericTypeResolver.CreateConcreteType(genericTypeDefinition, typeArguments);

        for (var methodIndex = 0; methodIndex < testMethods.Length; methodIndex++)
        {
            var genericMethod = testMethods[methodIndex];
            var concreteMethod = FindConcreteMethod(concreteType, genericMethod);

            if (concreteMethod == null || IsInferredFromMethodRows(methodRowTypeArguments, genericMethod, typeArguments))
            {
                continue;
            }

            var rowTypeArguments = methodRowClassTypeArguments?[methodIndex];
            // A method-inferred instantiation also uses type-free constructor rows when another
            // class row already established the same types, matching generated discovery (#7387).
            var methodClassRowSources = classRowSources;
            if (classRowSources != null && typeFreeClassRows != null && InfersTypeArguments(rowTypeArguments, typeArguments))
            {
                methodClassRowSources = [.. classRowSources, .. typeFreeClassRows];
            }

            // Resolve method-level generic instantiations
            foreach (var (resolvedMethod, methodFailedMetadata, methodArguments) in ResolveMethodInstantiations(concreteType, concreteMethod))
            {
                if (methodFailedMetadata != null)
                {
                    discoveredTests.Add(methodFailedMetadata);
                    continue;
                }

                var methodRows = methodArguments;

                // The generic method definition beside the instantiations that typed sources' declared types
                // close (#7206) runs the other sources, scoped to these class types like every source below
                var typedSourceRemainder = methodRows != null && resolvedMethod.IsGenericMethodDefinition;
                if (typedSourceRemainder)
                {
                    methodRows = null;
                }

                if (methodRows == null && classRowSources == null)
                {
                    // Method rows inferring these types run on it alone, with the rows inferring none;
                    // without such rows, every method row runs on it, as in the source generator (#7118)
                    methodRows = InfersTypeArguments(rowTypeArguments, typeArguments)
                        ? ScopeMethodRowsToClassTypeArguments(concreteType, resolvedMethod, rowTypeArguments, typeArguments)
                        : null;
                    if (typedSourceRemainder)
                    {
                        methodRows = methodRows == null ? methodArguments : ExcludeDeclaredTypedSources(resolvedMethod, methodRows);
                    }
                }
                else if (methodRows == null)
                {
                    methodRows = ScopeMethodRowsToClassTypeArguments(concreteType, resolvedMethod, rowTypeArguments, typeArguments);
                    if (typedSourceRemainder)
                    {
                        methodRows = methodRows == null ? methodArguments : ExcludeDeclaredTypedSources(resolvedMethod, methodRows);
                    }

                    if (methodRows is [])
                    {
                        // Every method row infers another instantiation, so none runs on this one
                        continue;
                    }
                }

                discoveredTests.Add(BuildTestMetadata(concreteType, resolvedMethod, methodClassRowSources, methodRows));
            }
        }
    }

    private static void AddConstraintViolationTests(List<TestMetadata> discoveredTests, ReflectionGenericConstraintViolations constraintViolations, bool classDataSuppliesTypeArguments)
    {
        constraintViolations.AddMethodRowViolations(classDataSuppliesTypeArguments);
        discoveredTests.AddRange(constraintViolations.CreateMetadata());
    }

    private static TestMetadata CreateGenericTypeCreationFailedMetadata(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties)]
        Type genericTypeDefinition,
        Exception exception)
    {
        // Fails this type instantiation only, instead of the whole assembly scan.
        return new FailedTestMetadata(exception, $"[GENERIC TYPE CREATION FAILED] {genericTypeDefinition.Name}")
        {
            TestName = $"[GENERIC TYPE CREATION FAILED] {genericTypeDefinition.Name}",
            TestClassType = genericTypeDefinition,
            TestMethodName = "GenericTypeCreationFailed",
            FilePath = "Unknown",
            LineNumber = 0,
            MethodMetadata = CreateDummyMethodMetadata(genericTypeDefinition, "GenericTypeCreationFailed"),
            AttributeFactory = () => [],
            DataSources = [],
            ClassDataSources = [],
            PropertyDataSources = []
        };
    }

    /// <summary>
    /// The class-level data rows that infer one set of class type arguments: one static data source per
    /// original source, and the number of rows they hold.
    /// </summary>
    private readonly record struct ClassRowGroup(Type[] TypeArguments, IDataSourceAttribute[] ClassDataSources, int RowCount);

    /// <summary>
    /// Evaluates the class-level data sources of a generic type definition and groups their rows by the
    /// type arguments each row infers. Each group keeps one static data source per original source, so
    /// every row runs as its own test on the shared concrete type, mirroring the source generator.
    /// Rows whose type arguments break the class's constraints go to <paramref name="constraintViolations"/>
    /// instead of a group (#7107). When <paramref name="allClassRows"/> is given, it also receives one static
    /// data source per original source holding every row that source yielded, whatever its types (#7161).
    /// </summary>
    private static async Task<List<ClassRowGroup>> GroupClassRowsByTypeArgumentsAsync(
        Type genericTypeDefinition,
        IDataSourceAttribute[] classDataSources,
        ReflectionGenericConstraintViolations constraintViolations,
        List<IDataSourceAttribute>? allClassRows,
        List<IDataSourceAttribute>? deferredOwnSources)
    {
        var typeArgumentGroups = new List<Type[]>();
        var sourcesByGroup = new List<List<IDataSourceAttribute>>();
        var rowCounts = new List<int>();

        foreach (var dataSource in classDataSources)
        {
            // A [MethodDataSource] naming a member of the generic class itself is read on the closed class
            // its member's declared row type infers (#7208)
            MethodMetadata? sourceClassMetadata = null;
            ParameterMetadata[]? sourceConstructorParameters = null;
            Type[]? memberTypeArguments = null;
            if (ReadsMemberOfOpenClass(dataSource))
            {
                memberTypeArguments = InferClassTypeArgumentsFromOwnMemberRowType(genericTypeDefinition, (MethodDataSourceAttribute)dataSource, out var inferenceConstructor);
                if (memberTypeArguments == null && deferredOwnSources != null)
                {
                    // [GenerateGenericTest] supplies the types, and its instantiations read this source on the
                    // closed class at run time
                    deferredOwnSources.Add(dataSource);
                    allClassRows?.Add(dataSource);
                    continue;
                }

                if (memberTypeArguments == null)
                {
                    throw new InvalidOperationException(
                        $"The class-level [MethodDataSource(\"{((MethodDataSourceAttribute)dataSource).MethodNameProvidingDataSource}\")] on generic class " +
                        $"{genericTypeDefinition.FullName ?? genericTypeDefinition.Name} names a member of the class itself, so it can only be read " +
                        "once the class's type arguments are known, but its declared type does not infer them. " +
                        "Add [GenerateGenericTest], declare the member's rows with " +
                        "the constructor parameter's type (such as IEnumerable<string> for C<T>(T value)), or move the member " +
                        "to a non-generic class and name that class in the attribute.");
                }

                if (constraintViolations.TryAddClassViolation(memberTypeArguments))
                {
                    continue;
                }

                var closedType = ReflectionGenericTypeResolver.CreateConcreteType(genericTypeDefinition, memberTypeArguments);
                sourceClassMetadata = CreateDummyMethodMetadata(closedType, "Discovery");
                sourceConstructorParameters = GetClosedConstructorParameters(closedType, inferenceConstructor!);
            }

            var rowFactories = dataSource is MethodDataSourceAttribute ? new List<Func<Task<object?[]?>>>() : null;
            var dataItems = await GetDataFromSourceAsync(dataSource, sourceClassMetadata!, sourceConstructorParameters, rowFactories).ConfigureAwait(false);

            // Raw and grouped sources share each row's evaluated value and original factory.
            EvaluatedDataRow?[]? evaluatedItems = null;
            for (var i = 0; i < dataItems.Count; i++)
            {
                var item = dataItems[i];
                var evaluated = item is null ? null : GenericClassRowPartition.EvaluateWrappedFactory(item);
                if (rowFactories is not null || !ReferenceEquals(evaluated, item))
                {
                    evaluatedItems ??= new EvaluatedDataRow?[dataItems.Count];
                    evaluatedItems[i] = new EvaluatedDataRow(evaluated,
                        rowFactories is not null ? rowFactories[i] : () => Task.FromResult<object?[]?>(item?.ToArray()));
                }
            }

            allClassRows?.Add(new StaticDataSourceAttribute(dataItems.ToArray())
            {
                PartitionOf = dataSource,
                DeferEnumeration = dataSource.DeferEnumeration,
                SkipIfEmpty = dataSource.SkipIfEmpty,
                EvaluatedRows = evaluatedItems
            });

            // Indices of the rows from this source, per group index, in row order
            var rowsByGroup = new Dictionary<int, List<int>>();

            // A typed class source's declared types, bound through the constructor they fit, close the class for every
            // row, as the generator closes it (#7543); empty when the source declares none.
            Type[]? declaredTypedClassTypes = null;

            for (var rowIndex = 0; rowIndex < dataItems.Count; rowIndex++)
            {
                var dataRow = evaluatedItems?[rowIndex]?.Row ?? dataItems[rowIndex];
                if (dataRow == null || dataRow.Length == 0
                    || dataSource is MethodDataSourceAttribute { ClassProvidingDataSource: not null }
                    && !GenericClassRowPartition.HasNonNullValues(dataRow))
                {
                    continue;
                }

                // Determine generic type arguments from the data. The null value of an [Arguments<T>(null)] row
                // infers its declared T instead, as in the source generator. Every row of an own-class member
                // takes the types its declared rows inferred through the constructor, which the member was read
                // with: a row's value can't infer them, whether it is null or binds to a T[] parameter (#7208).
                declaredTypedClassTypes ??= InferClassTypesFromTypedClassSource(genericTypeDefinition, dataSource) ?? Type.EmptyTypes;
                var typeArguments = memberTypeArguments
                    ?? (declaredTypedClassTypes.Length > 0 ? declaredTypedClassTypes : null)
                    ?? InferTypeArgumentsFromRowValues(genericTypeDefinition, dataSource, dataRow)
                    ?? InferTypeArgumentsFromNullTypedArgumentsRow(genericTypeDefinition, dataSource, dataRow);
                if (typeArguments == null || typeArguments.Length == 0 || constraintViolations.TryAddClassViolation(typeArguments))
                {
                    continue;
                }

                var groupIndex = IndexOfTypeArguments(typeArgumentGroups, typeArguments);
                if (groupIndex < 0)
                {
                    groupIndex = typeArgumentGroups.Count;
                    typeArgumentGroups.Add(typeArguments);
                    sourcesByGroup.Add([]);
                    rowCounts.Add(0);
                }

                if (!rowsByGroup.TryGetValue(groupIndex, out var rows))
                {
                    rows = [];
                    rowsByGroup[groupIndex] = rows;
                }

                rows.Add(rowIndex);
            }

            // Tests receive the rows evaluated here rather than the source itself, so the source is read
            // once and tests get the very objects discovery inferred their types from. The partition
            // records its source, which TestBuilder restores to the test's attributes, so per-row settings
            // ([Arguments(Skip/DisplayName/Categories)]) and registration callbacks still apply. It keeps the
            // source's DeferEnumeration, so discovery still shows one placeholder per instantiation and the
            // rows expand at runtime from this partition, without reading the source again.
            foreach (var entry in rowsByGroup)
            {
                var rowIndices = entry.Value;
                var groupRows = new object?[rowIndices.Count][];
                var groupEvaluatedRows = evaluatedItems is null ? null : new EvaluatedDataRow?[rowIndices.Count];
                for (var i = 0; i < rowIndices.Count; i++)
                {
                    groupRows[i] = dataItems[rowIndices[i]];
                    if (groupEvaluatedRows is not null)
                    {
                        groupEvaluatedRows[i] = evaluatedItems![rowIndices[i]];
                    }
                }

                sourcesByGroup[entry.Key].Add(new StaticDataSourceAttribute(groupRows)
                {
                    PartitionOf = dataSource,
                    DeferEnumeration = dataSource.DeferEnumeration,
                    EvaluatedRows = groupEvaluatedRows
                });
                rowCounts[entry.Key] += entry.Value.Count;
            }
        }

        var result = new List<ClassRowGroup>(typeArgumentGroups.Count);
        for (var i = 0; i < typeArgumentGroups.Count; i++)
        {
            result.Add(new ClassRowGroup(typeArgumentGroups[i], sourcesByGroup[i].ToArray(), rowCounts[i]));
        }

        return result;
    }

    /// <summary>
    /// The class type arguments a class data row infers from the values the instance is built with. A
    /// <see cref="TestDataRow{T}"/> row is unwrapped as execution unwraps it, so <c>TestDataRow&lt;int&gt;</c> rows
    /// infer <c>C&lt;int&gt;</c>, not <c>C&lt;TestDataRow&lt;int&gt;&gt;</c>; the partition keeps the wrapper for its row
    /// metadata. A <c>Func</c> inside the wrapper is not invoked here, because execution invokes it for each test.
    /// </summary>
    private static Type[]? InferTypeArgumentsFromRowValues(Type genericTypeDefinition, IDataSourceAttribute dataSource, object?[] dataRow)
    {
        if (dataRow is [ITestDataRow testDataRow])
        {
            if (testDataRow.GetData() is Delegate)
            {
                return ReflectionGenericTypeResolver.DetermineGenericTypeArguments(genericTypeDefinition, dataSource, dataRow);
            }

            dataRow = TestDataRowUnwrapper.UnwrapArray(dataRow).Data;
            if (dataRow.Length == 0)
            {
                return null;
            }
        }

        return ReflectionGenericTypeResolver.DetermineGenericTypeArguments(genericTypeDefinition, dataSource, dataRow);
    }

    /// <summary>
    /// The class type argument that an <see cref="ArgumentsAttribute{T}"/> row with a null value infers, for a class
    /// with one type parameter, as the source generator infers it. The null value binds to the first parameter of the
    /// class row's constructor (<see cref="ReflectionGenericTypeResolver.FindRowConstructor"/>), so the declared T is mapped through that parameter's type:
    /// <c>[Arguments&lt;string[]&gt;(null)]</c> on <c>C&lt;T&gt;(T[] values)</c> infers <c>string</c>, not
    /// <c>string[]</c>. Null for any other row, or when the parameter type does not match the declared type.
    /// </summary>
    private static Type[]? InferTypeArgumentsFromNullTypedArgumentsRow(Type genericTypeDefinition, IDataSourceAttribute dataSource, object?[] dataRow)
    {
        if (dataRow is not [null]
            || dataSource.GetType() is not { IsGenericType: true } sourceType
            || sourceType.GetGenericTypeDefinition() != typeof(ArgumentsAttribute<>)
            || genericTypeDefinition.GetGenericArguments() is not [var typeParameter]
            || ReflectionGenericTypeResolver.FindRowConstructor(genericTypeDefinition, dataRow) is not { } constructor
            || constructor.GetParameters() is not [var parameter, ..])
        {
            return null;
        }

        return ReflectionGenericTypeResolver.MatchTypeParameter(parameter.ParameterType, sourceType.GetGenericArguments()[0], typeParameter) is { } typeArgument
            ? [typeArgument]
            : null;
    }

    /// <summary>
    /// Finds the method on a constructed generic type or its bases that corresponds to a method of its generic type
    /// definition. Matches by metadata identity rather than name so overloaded test methods resolve to
    /// their own counterpart instead of throwing <see cref="AmbiguousMatchException"/>.
    /// </summary>
    private static MethodInfo? FindConcreteMethod(Type concreteType, MethodInfo genericMethod)
    {
        foreach (var method in GetAllTestMethods(concreteType))
        {
            if (method.MetadataToken == genericMethod.MetadataToken && method.Module == genericMethod.Module)
            {
                return method;
            }
        }

        return null;
    }

    private static int IndexOfTypeArguments(List<Type[]> typeArgumentGroups, Type[] typeArguments)
    {
        for (var i = 0; i < typeArgumentGroups.Count; i++)
        {
            if (AreSameTypeArguments(typeArgumentGroups[i], typeArguments))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool AreSameTypeArguments(Type[] left, Type[] right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (var i = 0; i < left.Length; i++)
        {
            if (left[i] != right[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// For a generic class without class-level data sources, infers the class's type arguments from the
    /// method-level [Arguments] rows and declared method source row types of each non-generic test method whose parameters use them, and builds
    /// one test per inferred instantiation carrying only the rows that inferred it, mirroring the source
    /// generator (#7106). An instantiation that a [GenerateGenericTest] also lists stands for that attribute's
    /// instantiation too, so it carries every method data source except rows inferring other type arguments:
    /// rows that infer nothing, such as [Arguments(null)], still run on it.
    /// <paramref name="inferredTypeArguments"/> receives, per test method, every type argument combination
    /// its rows inferred, including combinations that violate the class's constraints.
    /// </summary>
    private static List<TestMetadata> BuildTestsFromMethodRows(Type genericTypeDefinition, MethodInfo[] testMethods, GenerateGenericTestAttribute[] generateGenericTestAttributes, out Dictionary<MethodInfo, List<Type[]>>? inferredTypeArguments)
    {
        var tests = new List<TestMetadata>();
        inferredTypeArguments = null;
        var classGenericParameters = genericTypeDefinition.GetGenericArguments();

        // This helper is called only when the class has no data sources, so hasClassTypeSource is false.
        // With no [GenerateGenericTest] instantiation for it to run on, [Arguments(null)] infers object
        // like any other null value, rather than being dropped (#7141)
        var nullValuesArrayInfersObject = GenericClassInferencePolicy.NullMethodRowInfersObject(hasClassTypeSource: false, hasExplicitClassTypes: generateGenericTestAttributes.Length > 0);

        foreach (var genericMethod in testMethods)
        {
            if (genericMethod.IsGenericMethodDefinition)
            {
                continue;
            }

            var parameters = genericMethod.GetParameters();
            // A typed source closes the class even when no parameter uses its type parameters, as in the generator
            // (Run(int value) with ClassDataSource<int>, #7904 review). Decided from attribute metadata, so a method
            // this skips never constructs its data sources: a throwing one would replace a constraint failure (#7671).
            if (!Array.Exists(parameters, static p => p.ParameterType.ContainsGenericParameters)
                && !DeclaresTypedClassSource(genericMethod, classGenericParameters.Length))
            {
                continue;
            }

            var methodDataSources = ReflectionAttributeExtractor.ExtractDataSources(genericMethod);

            var typeArgumentGroups = new List<Type[]>();

            // The group whose type arguments each data source's row inferred, or -1 when it inferred none
            var groupOfSource = new int[methodDataSources.Length];

            // Parameter attributes implementing IInfersType<T> type the method's other sources, as in the generator.
            var parameterInferredTypes = InferClassTypesFromTypeInferringAttributes(parameters, classGenericParameters);

            for (var i = 0; i < methodDataSources.Length; i++)
            {
                groupOfSource[i] = -1;

                // A typed source (ClassDataSource<int>, DataSourceGeneratorAttribute<int>) declares the class types, as the
                // generator's InferTypesFromDataSourceAttribute reads them; reflection used to drop the test (#7390).
                var typeArguments = methodDataSources[i] switch
                {
                    ArgumentsAttribute arguments => InferClassTypeArgumentsFromMethodRow(classGenericParameters, parameters, arguments, nullValuesArrayInfersObject),
                    MethodDataSourceAttribute methodDataSource => InferClassTypesFromMethodDataSource(genericTypeDefinition, methodDataSource, parameters, classGenericParameters),
                    _ => InferClassTypesFromTypedMethodSource(methodDataSources[i], classGenericParameters.Length) ?? parameterInferredTypes
                };
                if (typeArguments == null)
                {
                    continue;
                }

                var groupIndex = IndexOfTypeArguments(typeArgumentGroups, typeArguments);
                if (groupIndex < 0)
                {
                    groupIndex = typeArgumentGroups.Count;
                    typeArgumentGroups.Add(typeArguments);
                }

                groupOfSource[i] = groupIndex;
            }

            if (typeArgumentGroups.Count > 0)
            {
                (inferredTypeArguments ??= new Dictionary<MethodInfo, List<Type[]>>())[genericMethod] = typeArgumentGroups;
            }

            for (var groupIndex = 0; groupIndex < typeArgumentGroups.Count; groupIndex++)
            {
                Type concreteType;
                try
                {
                    concreteType = ReflectionGenericTypeResolver.CreateConcreteType(genericTypeDefinition, typeArgumentGroups[groupIndex]);
                }
                catch (ArgumentException)
                {
                    // The inferred types violate the class's generic constraints. Those rows are reported
                    // as failed tests by ReflectionGenericConstraintViolations, as in the source generator (#7107).
                    continue;
                }
                catch (Exception ex)
                {
                    tests.Add(CreateFailedTestMetadata(genericTypeDefinition, genericMethod, ex));
                    continue;
                }

                try
                {
                    var concreteMethod = FindConcreteMethod(concreteType, genericMethod);
                    if (concreteMethod == null)
                    {
                        continue;
                    }

                    var isListedByGenerateGenericTest = IsListedByGenerateGenericTest(generateGenericTestAttributes, typeArgumentGroups[groupIndex]);

                    // Same attribute order as the generic definition's method, so the indices line up
                    var concreteDataSources = ReflectionAttributeExtractor.ExtractMethodDataSources(concreteMethod, concreteType);
                    var rows = new List<IDataSourceAttribute>(concreteDataSources.Length);
                    for (var i = 0; i < concreteDataSources.Length; i++)
                    {
                        // A [MethodDataSource] whose declared rows infer no class types (IEnumerable<object>) joins each
                        // instantiation the method's other rows infer, as in the generator, rather than running on none (#7362).
                        if (GenericClassInferencePolicy.IncludesRow(groupOfSource[i] < 0 ? null : groupOfSource[i] == groupIndex,
                                isListedByGenerateGenericTest || methodDataSources[i] is MethodDataSourceAttribute))
                        {
                            rows.Add(concreteDataSources[i]);
                        }
                    }

                    tests.Add(BuildTestMetadata(concreteType, concreteMethod, classDataSources: [], methodDataSources: rows.ToArray()));
                }
                catch (Exception ex)
                {
                    tests.Add(CreateFailedTestMetadata(genericTypeDefinition, genericMethod, ex));
                }
            }
        }

        return tests;
    }

    /// <summary>
    /// The failure of a method-level [Arguments] row whose inferred class type arguments no class-level data
    /// row infers. Keep in step with <c>NoClassRowForMethodRowMessage</c> in the source generator's
    /// <c>TestMetadataGenerator</c>, so both modes report the same message (#7118).
    /// </summary>
    private const string NoClassRowForMethodRowMessage =
        "This method-level [Arguments] row infers class type arguments that none of the class-level data rows infer, " +
        "so no class row supplies the constructor arguments for this instantiation. " +
        "Add a class-level row with matching types, or change the method row to match an existing class row.";

    /// <summary>
    /// For each test method of a generic class with class-level data sources, the class type arguments
    /// each of its method data sources' [Arguments] rows infers (also declared method-source row types when
    /// every constructor row is type-free), indexed like the method's data sources (null
    /// for a source that infers none). A method's entry is null when none of its rows infers any, for example
    /// when it is a generic method or its parameters do not use the class's type parameters. Null when the
    /// class has no class-level data source. The source generator infers an instantiation from each such row
    /// whatever the class data sources are, since it cannot know the types a [MethodDataSource] or other
    /// run-time source yields (#7161).
    /// </summary>
    private static Type[]?[]?[]? InferClassTypeArgumentsOfMethodRows(Type genericTypeDefinition, MethodInfo[] testMethods, int classDataSourceCount, bool nullValuesArrayInfersObject, bool inferMethodSources)
    {
        if (classDataSourceCount == 0)
        {
            return null;
        }

        var result = new Type[]?[]?[testMethods.Length];
        Type[]? classGenericParameters = null;

        for (var methodIndex = 0; methodIndex < testMethods.Length; methodIndex++)
        {
            var testMethod = testMethods[methodIndex];
            // A generic method's class types come only from typed sources covering the class and the method (#7390).
            if (testMethod.IsGenericMethodDefinition && !inferMethodSources)
            {
                continue;
            }

            var parameters = testMethod.GetParameters();
            classGenericParameters ??= genericTypeDefinition.GetGenericArguments();
            if (!Array.Exists(parameters, static p => p.ParameterType.ContainsGenericParameters)
                && !(inferMethodSources && DeclaresTypedClassSource(testMethod, classGenericParameters.Length)))
            {
                continue;
            }

            var methodDataSources = ReflectionAttributeExtractor.ExtractDataSources(testMethod);

            // Beside type-free class rows, a parameter attribute implementing IInfersType<T> supplies the class types for
            // every other source of the method, as the generator's InferTypesFromTypedDataSourceForClass (#7390).
            var parameterInferredTypes = inferMethodSources ? InferClassTypesFromTypeInferringAttributes(parameters, classGenericParameters) : null;
            Type[]?[]? rowTypeArguments = null;

            for (var i = 0; i < methodDataSources.Length; i++)
            {
                // Class rows supply the instantiations, so [Arguments(null)] infers none and runs on each (#7141),
                // unless every class row goes to no type parameter (#7209)
                // A type-free constructor row supplies values, but leaves class types to method rows.
                var typeArguments = methodDataSources[i] switch
                {
                    ArgumentsAttribute arguments => InferClassTypeArgumentsFromMethodRow(classGenericParameters, parameters, arguments, nullValuesArrayInfersObject),
                    MethodDataSourceAttribute source when inferMethodSources => InferClassTypesFromMethodDataSource(genericTypeDefinition, source, parameters, classGenericParameters),
                    _ when inferMethodSources && testMethod.IsGenericMethodDefinition
                        => InferClassTypesFromCombinedTypedSource(methodDataSources[i], classGenericParameters.Length, testMethod.GetGenericArguments().Length),
                    _ when inferMethodSources => InferClassTypesFromTypedMethodSource(methodDataSources[i], classGenericParameters.Length) ?? parameterInferredTypes,
                    _ => null
                };
                if (testMethod.IsGenericMethodDefinition && methodDataSources[i] is ArgumentsAttribute or MethodDataSourceAttribute)
                {
                    typeArguments = null;
                }
                if (typeArguments != null)
                {
                    // A plain local, not `(rowTypeArguments ??= ...)[i] = ...`: the .NET 8 trim analyzer
                    // crashes (AD0001) on an array element write through a null-coalescing assignment.
                    rowTypeArguments ??= new Type[]?[methodDataSources.Length];
                    rowTypeArguments[i] = typeArguments;
                }
            }

            result[methodIndex] = rowTypeArguments;
        }

        return result;
    }

    /// <summary>
    /// The class type arguments a typed method data source (a <c>DataSourceGeneratorAttribute&lt;T...&gt;</c> or
    /// <c>AsyncDataSourceGeneratorAttribute&lt;T...&gt;</c>, such as <c>[ClassDataSource&lt;int&gt;]</c>) on a non-generic test
    /// method of a generic class declares: the first type argument for one class type parameter, otherwise a single
    /// tuple's elements or one type argument per class type parameter. Mirrors the generator's
    /// <c>InferTypesFromDataSourceAttribute</c> for class inference (#7390).
    /// </summary>
    internal static Type[]? InferClassTypesFromTypedMethodSource(IDataSourceAttribute dataSource, int classTypeParameterCount)
        => InferClassTypesFromTypedMethodSourceType(dataSource.GetType(), classTypeParameterCount);

    /// <summary>
    /// Whether a data source the method declares is typed and closes the class (see
    /// <see cref="InferClassTypesFromTypedMethodSource"/>). Reads attribute types from metadata, with the same
    /// <c>inherit: false</c> as <see cref="ReflectionAttributeExtractor.ExtractDataSources"/> for methods, so no
    /// attribute is constructed (#7671).
    /// </summary>
    private static bool DeclaresTypedClassSource(MethodInfo method, int classTypeParameterCount)
    {
        foreach (var attributeData in method.GetCustomAttributesData())
        {
            if (typeof(IDataSourceAttribute).IsAssignableFrom(attributeData.AttributeType)
                && InferClassTypesFromTypedMethodSourceType(attributeData.AttributeType, classTypeParameterCount) is not null)
            {
                return true;
            }
        }

        return false;
    }

    private static Type[]? InferClassTypesFromTypedMethodSourceType(Type dataSourceType, int classTypeParameterCount)
    {
        for (var baseType = dataSourceType.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (!baseType.IsGenericType)
            {
                continue;
            }

            var definition = baseType.GetGenericTypeDefinition();
            if (definition.Namespace != "TUnit.Core"
                || !(definition.Name.StartsWith("DataSourceGeneratorAttribute`", StringComparison.Ordinal)
                     || definition.Name.StartsWith("AsyncDataSourceGeneratorAttribute`", StringComparison.Ordinal)))
            {
                continue;
            }

            var typeArguments = baseType.GetGenericArguments();
            if (classTypeParameterCount == 1 && typeArguments.Length >= 1)
            {
                return [typeArguments[0]];
            }

            if (typeArguments is [{ } tuple] && GetValueTupleElementTypes(tuple) is { } elements && elements.Length == classTypeParameterCount)
            {
                return elements;
            }

            return typeArguments.Length == classTypeParameterCount ? typeArguments : null;
        }

        return null;
    }

    /// <summary>
    /// The class type arguments a class-level typed data source (<c>DataSourceGeneratorAttribute&lt;T...&gt;</c>, declared
    /// or inherited) infers through the constructor its declared types bind to, as the shared constructor rule selects it:
    /// its type arguments, or a single tuple type argument's elements, are the constructor parameters' values.
    /// <c>DataSourceGeneratorAttribute&lt;string, int&gt;</c> on <c>C&lt;T&gt;(object first, T second)</c> infers int.
    /// Mirrors the generator's <c>InferClassTypesFromTypedClassDataSource</c> (#7543).
    /// </summary>
    private static Type[]? InferClassTypesFromTypedClassSource(Type genericTypeDefinition, IDataSourceAttribute dataSource)
    {
        Type[]? valueTypes = null;
        for (var baseType = dataSource.GetType().BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (baseType.IsGenericType
                && baseType.GetGenericTypeDefinition() is { Namespace: "TUnit.Core" } definition
                && (definition.Name.StartsWith("DataSourceGeneratorAttribute`", StringComparison.Ordinal)
                    || definition.Name.StartsWith("AsyncDataSourceGeneratorAttribute`", StringComparison.Ordinal)))
            {
                valueTypes = baseType.GetGenericArguments();
                break;
            }
        }

        if (valueTypes is null)
        {
            return null;
        }

        var constructors = ReflectionGenericTypeResolver.GetRowConstructors(genericTypeDefinition);
        var result = ConstructorRowInference.Select(ReflectionTypeModel.Instance, constructors.Shapes, index =>
        {
            var parameterCount = constructors.Shapes[index].ParameterTypes.Count;
            if (parameterCount == 0)
            {
                return null;
            }

            var types = valueTypes.Length != parameterCount && valueTypes is [{ } tuple]
                        && GetValueTupleElementTypes(tuple) is { } elements && elements.Length == parameterCount
                ? elements
                : valueTypes;
            if (types.Length != parameterCount)
            {
                return null;
            }

            var row = new ConstructorRowInference.Value<Type>[types.Length];
            for (var i = 0; i < types.Length; i++)
            {
                row[i] = new ConstructorRowInference.Value<Type>(types[i], types[i].IsArray);
            }

            return row;
        }, genericTypeDefinition.GetGenericArguments(), objectType: null);

        return result.IsComplete ? (Type[]) result.TypeArguments! : null;
    }

    /// <summary>
    /// The class type arguments of a typed source on a generic method whose type arguments cover the class and the method
    /// (<c>ClassDataSource&lt;int, long&gt;</c> on <c>C&lt;T&gt;.Run&lt;U&gt;</c>): its leading type arguments. Mirrors the
    /// generator's combined class and method pairing (#7390).
    /// </summary>
    private static Type[]? InferClassTypesFromCombinedTypedSource(IDataSourceAttribute dataSource, int classTypeParameterCount, int methodTypeParameterCount)
    {
        var combinedCount = classTypeParameterCount + methodTypeParameterCount;
        for (var baseType = dataSource.GetType().BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (!baseType.IsGenericType)
            {
                continue;
            }

            var definition = baseType.GetGenericTypeDefinition();
            if (definition.Namespace != "TUnit.Core"
                || !(definition.Name.StartsWith("DataSourceGeneratorAttribute`", StringComparison.Ordinal)
                     || definition.Name.StartsWith("AsyncDataSourceGeneratorAttribute`", StringComparison.Ordinal)))
            {
                continue;
            }

            var typeArguments = baseType.GetGenericArguments();
            var combined = typeArguments.Length == combinedCount ? typeArguments
                : typeArguments is [{ } tuple] && GetValueTupleElementTypes(tuple) is { } elements && elements.Length == combinedCount ? elements
                : null;
            return combined is null ? null : Slice(combined, 0, classTypeParameterCount);
        }

        return null;
    }

    private static Type[] Slice(Type[] types, int start, int count)
    {
        var slice = new Type[count];
        Array.Copy(types, start, slice, 0, count);
        return slice;
    }

    /// <summary>
    /// The class type arguments that parameter attributes implementing <c>IInfersType&lt;T&gt;</c> supply for parameters
    /// typed by a class type parameter, or null unless every class type parameter is supplied. Mirrors the generator's
    /// <c>InferTypesFromTypedDataSourceForClass</c>.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Reflection mode requires dynamic access; attribute interfaces are only read, not invoked")]
    private static Type[]? InferClassTypesFromTypeInferringAttributes(ParameterInfo[] parameters, Type[] classGenericParameters)
    {
        Type[]? typeArguments = null;
        foreach (var parameter in parameters)
        {
            var parameterType = parameter.ParameterType;
            if (!parameterType.IsGenericParameter || parameterType.DeclaringMethod is not null)
            {
                continue;
            }

            foreach (var attribute in parameter.GetCustomAttributes(inherit: false))
            {
                foreach (var implemented in attribute.GetType().GetInterfaces())
                {
                    if (implemented.IsGenericType && implemented.GetGenericTypeDefinition() == typeof(TUnit.Core.Interfaces.IInfersType<>))
                    {
                        typeArguments ??= new Type[classGenericParameters.Length];
                        typeArguments[parameterType.GenericParameterPosition] = implemented.GetGenericArguments()[0];
                        goto NextParameter;
                    }
                }
            }

            NextParameter: ;
        }

        if (typeArguments is null || Array.Exists(typeArguments, static t => t is null))
        {
            return null;
        }

        return typeArguments;
    }

    /// <summary>
    /// The method data sources that run on the class instantiation <paramref name="classTypeArguments"/>: the
    /// [Arguments] rows that infer those type arguments and, unless <paramref name="onlyInferringRows"/>, every
    /// source that infers none. Rows inferring other type arguments belong to another instantiation, as in the
    /// source generator (#7118). Returns null, meaning every source, when none of the method's rows infers
    /// class type arguments.
    /// </summary>
    private static IDataSourceAttribute[]? ScopeMethodRowsToClassTypeArguments(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties)]
        Type concreteType,
        MethodInfo concreteMethod,
        Type[]?[]? rowTypeArguments,
        Type[] classTypeArguments,
        bool onlyInferringRows = false)
    {
        if (rowTypeArguments == null)
        {
            return null;
        }

        // Same attribute order as the generic definition's method, so the indices line up: both lists come
        // from the same GetCustomAttributes call, and ExtractMethodDataSources only substitutes entries in
        // place. Should the two ever differ, keep every source rather than pair rows with the wrong inferred
        // types, and fail Debug builds so that the mismatch is noticed.
        var dataSources = ReflectionAttributeExtractor.ExtractMethodDataSources(concreteMethod, concreteType);
        Debug.Assert(dataSources.Length == rowTypeArguments.Length,
            "ExtractMethodDataSources and ExtractDataSources returned a different number of data sources, so method rows cannot be scoped to their class instantiation (#7118).");
        if (dataSources.Length != rowTypeArguments.Length)
        {
            return null;
        }

        List<IDataSourceAttribute>? rows = null;
        for (var i = 0; i < dataSources.Length; i++)
        {
            var inferred = rowTypeArguments[i];
            var keep = GenericClassInferencePolicy.IncludesRow(inferred is null ? null : AreSameTypeArguments(inferred, classTypeArguments),
                includeUninferred: !onlyInferringRows);

            if (keep)
            {
                rows?.Add(dataSources[i]);
            }
            else if (rows == null)
            {
                // First dropped source: copy the ones kept so far. Until then the original array is kept as is.
                rows = new List<IDataSourceAttribute>(dataSources.Length);
                for (var j = 0; j < i; j++)
                {
                    rows.Add(dataSources[j]);
                }
            }
        }

        return rows == null ? dataSources : rows.ToArray();
    }

    /// <summary>
    /// For a generic class with class-level data sources, builds the tests of method-level [Arguments] rows
    /// whose inferred class type arguments no class row infers. They run on the instantiation they infer. When
    /// the class has class-level [Arguments] rows, no class row supplies their constructor arguments, so they
    /// fail with <see cref="NoClassRowForMethodRowMessage"/>, as in the source generator (#7118). Otherwise the
    /// class data sources are known only at run time, and the source generator builds the instance from all
    /// of them, so this does too, from <paramref name="allClassRows"/>: the rows discovery already read, so a
    /// source is never read twice (#7161). <paramref name="allClassRows"/> is null when the class has
    /// class-level [Arguments] rows. Class rows whose values go to no type parameter
    /// (<paramref name="typeFreeClassRows"/>) supply the constructor arguments of every such instantiation, as in
    /// the source generator (#7209). A class-level [GenerateGenericTest] listing those type arguments runs
    /// the rows instead. Rows whose type arguments break the class's constraints are skipped, as the source
    /// generator skips them.
    /// </summary>
    private static List<TestMetadata> BuildTestsForMethodRowsWithoutClassRow(
        Type genericTypeDefinition,
        MethodInfo[] testMethods,
        Type[]?[]?[] methodRowClassTypeArguments,
        List<ClassRowGroup> classRowGroups,
        List<IDataSourceAttribute>? allClassRows,
        IDataSourceAttribute[]? typeFreeClassRows,
        GenerateGenericTestAttribute[] generateGenericTestAttributes)
    {
        List<TestMetadata>? tests = null;
        // Discovery has already selected these rows. A null allClassRows means literal class
        // arguments exist; only type-free rows can then supply this unmatched instantiation.
        var allClassRowSources = allClassRows?.ToArray() ?? typeFreeClassRows;

        for (var methodIndex = 0; methodIndex < testMethods.Length; methodIndex++)
        {
            if (methodRowClassTypeArguments[methodIndex] is not { } rowTypeArguments)
            {
                continue;
            }

            // Distinct type arguments, in row order, that no class row infers
            List<Type[]>? unmatchedGroups = null;
            foreach (var typeArguments in rowTypeArguments)
            {
                if (typeArguments == null
                    || IsInferredByClassRows(classRowGroups, typeArguments)
                    || IsListedByGenerateGenericTest(generateGenericTestAttributes, typeArguments)
                    || (unmatchedGroups != null && IndexOfTypeArguments(unmatchedGroups, typeArguments) >= 0))
                {
                    continue;
                }

                (unmatchedGroups ??= []).Add(typeArguments);
            }

            if (unmatchedGroups == null)
            {
                continue;
            }

            var genericMethod = testMethods[methodIndex];
            foreach (var typeArguments in unmatchedGroups)
            {
                Type concreteType;
                try
                {
                    concreteType = ReflectionGenericTypeResolver.CreateConcreteType(genericTypeDefinition, typeArguments);
                }
                catch (ArgumentException)
                {
                    continue;
                }
                catch (Exception ex)
                {
                    (tests ??= []).Add(CreateFailedTestMetadata(genericTypeDefinition, genericMethod, ex));
                    continue;
                }

                try
                {
                    var concreteMethod = FindConcreteMethod(concreteType, genericMethod);
                    if (concreteMethod == null)
                    {
                        continue;
                    }

                    // Type-free class rows make this a class row instantiation, so the method sources that
                    // infer no type run on it too, as in the source generator (#7209)
                    // An instantiation that parameter attributes implementing IInfersType<T> infer runs every method source,
                    // as the generator and the policy table do (#7390). Null means every source.
                    var methodRows = typeFreeClassRows != null
                        && InferClassTypesFromTypeInferringAttributes(genericMethod.GetParameters(), genericTypeDefinition.GetGenericArguments()) is { } parameterTypes
                        && AreSameTypeArguments(parameterTypes, typeArguments)
                        ? null
                        : ScopeMethodRowsToClassTypeArguments(concreteType, concreteMethod, rowTypeArguments, typeArguments, onlyInferringRows: typeFreeClassRows == null);
                    (tests ??= []).Add(allClassRowSources == null
                        ? BuildTestMetadata(
                            concreteType,
                            concreteMethod,
                            classDataSources: [],
                            methodDataSources: methodRows,
                            instanceFactory: static (_, _) => throw new InvalidOperationException(NoClassRowForMethodRowMessage))
                        : BuildTestMetadata(concreteType, concreteMethod, classDataSources: allClassRowSources, methodDataSources: methodRows));
                }
                catch (Exception ex)
                {
                    (tests ??= []).Add(CreateFailedTestMetadata(genericTypeDefinition, genericMethod, ex));
                }
            }
        }

        return tests ?? [];
    }

    /// <summary>
    /// Removes from <paramref name="classDataSources"/> the class-level [Arguments] rows whose values all bind to
    /// constructor parameters that do not use the class's type parameters, as <c>[Arguments(42)]</c> on
    /// <c>C&lt;T&gt;(int number)</c>, or that have no values, and returns them, or null when there are none. Such a row supplies no class
    /// type argument (#7209). Rows that mention only some class type parameters are also split off:
    /// unless the existing row-value fallback can close them, they need method rows to infer their types. Mirrors
    /// <c>TestMetadataGenerator.ClassRowSuppliesNoTypeArguments</c> with partial rows enabled.
    /// </summary>
    private static IDataSourceAttribute[]? SplitTypeFreeClassRows(Type genericTypeDefinition, ref IDataSourceAttribute[] classDataSources)
    {
        // Only beside other class [Arguments] rows and other type-free sources. Beside a class data source whose rows
        // can supply the types, the rows keep being grouped with it as before; matching the source generator there is
        // #7390's scope.
        foreach (var source in classDataSources)
        {
            if (!IsClassArgumentsRow(source) && !ClassRowSuppliesNoTypeArguments(genericTypeDefinition, source))
            {
                return null;
            }
        }

        List<IDataSourceAttribute>? typeFree = null;
        List<IDataSourceAttribute>? rest = null;
        for (var i = 0; i < classDataSources.Length; i++)
        {
            var source = classDataSources[i];
            if (ClassRowSuppliesNoTypeArguments(genericTypeDefinition, source, includePartialRows: true))
            {
                if (rest == null)
                {
                    // First type-free row: copy the sources kept so far
                    rest = new List<IDataSourceAttribute>(classDataSources.Length);
                    for (var j = 0; j < i; j++)
                    {
                        rest.Add(classDataSources[j]);
                    }
                }

                (typeFree ??= []).Add(source);
            }
            else
            {
                rest?.Add(source);
            }
        }

        if (typeFree == null)
        {
            return null;
        }

        classDataSources = rest!.ToArray();
        return typeFree.ToArray();
    }

    private static bool ClassRowSuppliesNoTypeArguments(Type genericTypeDefinition, IDataSourceAttribute dataSource, bool includePartialRows = false)
    {
        int valueCount;
        if (dataSource is ArgumentsAttribute arguments)
        {
            valueCount = arguments.Values.Length;
        }
        else if (dataSource.GetType() is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(ArgumentsAttribute<>))
        {
            valueCount = 1;
        }
        else
        {
            // Any other class source's rows bind a public constructor chosen by their value count. When no public
            // constructor parameter mentions a class type parameter, none of its rows can supply one, so the source only
            // supplies constructor values, like a type-free [Arguments] row (#7358). Mirrors the generator.
            return NoPublicConstructorMentionsClassTypeParameter(genericTypeDefinition);
        }

        if (ReflectionGenericTypeResolver.FindRowConstructor(genericTypeDefinition, (dataSource as ArgumentsAttribute)?.Values) is not { } constructor)
        {
            return false;
        }

        var parameters = constructor.GetParameters();
        var boundCount = Math.Min(valueCount, parameters.Length);
        var hasClassTypeParameter = false;
        for (var i = 0; i < boundCount; i++)
        {
            hasClassTypeParameter |= parameters[i].ParameterType.ContainsGenericParameters;
        }

        // Partial constructor rows cannot create a closed class, but still supply its constructor
        // values when method rows infer all the types, matching source generation.
        if (includePartialRows)
        {
            foreach (var typeParameter in genericTypeDefinition.GetGenericArguments())
            {
                var supplied = false;
                for (var i = 0; i < boundCount; i++)
                {
                    supplied |= ContainsTypeParameter(parameters[i].ParameterType, typeParameter);
                }

                if (!supplied)
                {
                    // Preserve the row-value fallback used by DetermineGenericTypeArguments before
                    // treating a partial constructor row as needing method inference.
                    return !hasClassTypeParameter || dataSource is not ArgumentsAttribute row
                        || !ClassRowHasValidValueTypeFallback(genericTypeDefinition, row.Values);
                }
            }
        }

        return GenericClassInferencePolicy.ClassRowSuppliesNoTypeArguments(
            valueCount: valueCount, boundCount: boundCount, hasClassTypeParameter: hasClassTypeParameter);
    }

    private static bool NoPublicConstructorMentionsClassTypeParameter(Type genericTypeDefinition)
    {
        var constructors = ReflectionGenericTypeResolver.GetRowConstructors(genericTypeDefinition).Infos;
        if (constructors.Length == 0)
        {
            return false;
        }

        foreach (var constructor in constructors)
        {
            foreach (var parameter in constructor.GetParameters())
            {
                if (parameter.ParameterType.ContainsGenericParameters)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool ClassRowHasValidValueTypeFallback(Type genericTypeDefinition, object?[] values)
    {
        var types = GenericClassRowPartition.InferClassTypeArguments(values, genericTypeDefinition.GetGenericArguments().Length);
        if (types is null)
        {
            return false;
        }

        try
        {
            _ = genericTypeDefinition.MakeGenericType(types);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool ContainsTypeParameter(Type type, Type parameter)
    {
        if (type == parameter)
        {
            return true;
        }

        if (type.HasElementType)
        {
            return ContainsTypeParameter(type.GetElementType()!, parameter);
        }

        if (type.IsGenericType)
        {
            foreach (var argument in type.GetGenericArguments())
            {
                if (ContainsTypeParameter(argument, parameter))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the class has class-level [Arguments] rows, in either the <see cref="ArgumentsAttribute"/> or
    /// the <see cref="ArgumentsAttribute{T}"/> form. The source generator treats both forms as class rows.
    /// </summary>
    private static bool HasClassArgumentsRows(IDataSourceAttribute[] classDataSources)
    {
        foreach (var source in classDataSources)
        {
            if (IsClassArgumentsRow(source))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsClassArgumentsRow(IDataSourceAttribute source) =>
        source is ArgumentsAttribute
        || (source.GetType() is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(ArgumentsAttribute<>));

    private static List<Type[]> GetValidGenerateGenericTestTypeArguments(GenerateGenericTestAttribute[] generateGenericTestAttributes, ReflectionGenericConstraintViolations constraintViolations)
    {
        var result = new List<Type[]>(generateGenericTestAttributes.Length);
        foreach (var attribute in generateGenericTestAttributes)
        {
            var typeArguments = attribute.TypeArguments;
            if (typeArguments.Length > 0 && !constraintViolations.TryAddClassViolation(typeArguments))
            {
                result.Add(typeArguments);
            }
        }

        return result;
    }

    private static bool InfersTypeArguments(Type[]?[]? rowTypeArguments, Type[] typeArguments)
    {
        if (rowTypeArguments == null)
        {
            return false;
        }

        foreach (var inferred in rowTypeArguments)
        {
            if (inferred != null && AreSameTypeArguments(inferred, typeArguments))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Adds the own-class sources that only [GenerateGenericTest] types (<paramref name="deferredOwnSources"/>) to
    /// the class-row group of <paramref name="typeArguments"/>, when that group stands for the [GenerateGenericTest]
    /// instantiation of the same types (#7208).
    /// </summary>
    private static void AddDeferredOwnSources(List<ClassRowGroup> classRowGroups, Type[] typeArguments, List<IDataSourceAttribute>? deferredOwnSources)
    {
        if (deferredOwnSources is not { Count: > 0 })
        {
            return;
        }

        for (var i = 0; i < classRowGroups.Count; i++)
        {
            var group = classRowGroups[i];
            if (AreSameTypeArguments(group.TypeArguments, typeArguments))
            {
                // Repeated [GenerateGenericTest] attributes for the same types read the sources once. The sources
                // are only ever added together, here, so the first one marks the whole set as present.
                if (Array.IndexOf(group.ClassDataSources, deferredOwnSources[0]) < 0
                    && !Array.Exists(group.ClassDataSources, static source => source is GenericClassRowPartitionDataSource))
                {
                    // The deferred sources' declared rows infer no complete types, so each row joins only the
                    // instantiation its values fit, as the generated GenericClassRowPartition reads them (#7597).
                    var sources = new IDataSourceAttribute[group.ClassDataSources.Length + deferredOwnSources.Count];
                    group.ClassDataSources.CopyTo(sources, 0);
                    deferredOwnSources.CopyTo(sources, group.ClassDataSources.Length);
                    var partitioned = new int[deferredOwnSources.Count];
                    for (var j = 0; j < partitioned.Length; j++)
                    {
                        partitioned[j] = group.ClassDataSources.Length + j;
                    }

                    classRowGroups[i] = group with { ClassDataSources = GenericClassRowPartition.Create(typeArguments, GenericClassRowFallback.None, sources, partitioned) };
                }

                return;
            }
        }
    }

    private static bool IsInferredByClassRows(List<ClassRowGroup> classRowGroups, Type[] typeArguments)
    {
        foreach (var group in classRowGroups)
        {
            if (AreSameTypeArguments(group.TypeArguments, typeArguments))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when a method's [Arguments] rows already infer the type arguments a [GenerateGenericTest]
    /// lists. The rows' instantiation, scoped to those rows, then stands for both, as in the source
    /// generator, which keeps the first instantiation of a type combination.
    /// </summary>
    private static bool IsListedByGenerateGenericTest(GenerateGenericTestAttribute[] generateGenericTestAttributes, Type[] typeArguments)
    {
        foreach (var attribute in generateGenericTestAttributes)
        {
            if (AreSameTypeArguments(attribute.TypeArguments, typeArguments))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInferredFromMethodRows(Dictionary<MethodInfo, List<Type[]>>? methodRowTypeArguments, MethodInfo genericMethod, Type[] typeArguments) =>
        methodRowTypeArguments != null
        && methodRowTypeArguments.TryGetValue(genericMethod, out var groups)
        && IndexOfTypeArguments(groups, typeArguments) >= 0;

    internal static Type[]? InferClassTypeArgumentsFromMethodRow(Type[] classGenericParameters, ParameterInfo[] parameters, ArgumentsAttribute arguments, bool nullValuesArrayInfersObject)
    {
        // [Arguments(null)] (a null params array) infers no type when [GenerateGenericTest] supplies the
        // instantiations it runs on. Otherwise its one null value infers object, as in the source generator.
        if (arguments.IsNullValuesArray && !nullValuesArrayInfersObject)
        {
            return null;
        }

        var values = arguments.Values;
        var typeMapping = new Dictionary<Type, Type>();
        Dictionary<Type, Type>? parameterMapping = null;

        // The engine supplies CancellationToken parameters, so the row's values bind to the others.
        var valueIndex = 0;
        for (var i = 0; i < parameters.Length && valueIndex < values.Length; i++)
        {
            var parameterType = parameters[i].ParameterType;
            if (parameterType == typeof(CancellationToken))
            {
                continue;
            }

            var rowValue = values[valueIndex++];
            if (!parameterType.ContainsGenericParameters)
            {
                continue;
            }

            // Match the source generator: Roslyn types a null element of the params object?[]
            // argument as object
            var argumentType = rowValue is { } value ? GetArgumentInferenceType(value) : typeof(object);

            // Also match its first-wins rule across parameters: the first parameter that uses a type
            // parameter fixes it, so Run(T first, T second) with [Arguments(null, 1)] infers T = object
            if (parameterType.IsGenericParameter)
            {
                if (!typeMapping.ContainsKey(parameterType))
                {
                    typeMapping[parameterType] = argumentType;
                }

                continue;
            }

            parameterMapping ??= new Dictionary<Type, Type>();
            parameterMapping.Clear();
            InferGenericTypeMapping(parameterType, argumentType, parameterMapping);

            foreach (var mapping in parameterMapping)
            {
                if (!typeMapping.ContainsKey(mapping.Key))
                {
                    typeMapping[mapping.Key] = mapping.Value;
                }
            }
        }

        var typeArguments = new Type[classGenericParameters.Length];
        for (var i = 0; i < classGenericParameters.Length; i++)
        {
            if (!typeMapping.TryGetValue(classGenericParameters[i], out var typeArgument))
            {
                return null;
            }

            typeArguments[i] = typeArgument;
        }

        return typeArguments;
    }

    private static async Task<List<object?[]>> GetDataFromSourceAsync(IDataSourceAttribute dataSource, MethodMetadata methodMetadata, ParameterMetadata[]? membersToGenerate = null, List<Func<Task<object?[]?>>>? rowFactories = null)
    {
        var data = new List<object?[]>(16);

        try
        {
            // Use the centralized factory for generic type discovery
            // Provide an instance factory for reflection mode that can handle property injection
            var metadata = DataGeneratorMetadataCreator.CreateForGenericTypeDiscovery(
                dataSource,
                methodMetadata,
                ReflectionInstanceFactory.CreateInstanceWithPropertyInjectionAsync);

            // Rows read for a known constructor unwrap a tuple into one value per parameter, rather than keeping
            // only the value for the single placeholder parameter that discovery uses otherwise
            if (membersToGenerate is { Length: > 0 })
            {
                metadata = metadata with { MembersToGenerate = membersToGenerate };
            }

            try
            {
                // Every test of the inferred partition reuses these values.
                await foreach (var rowFactory in dataSource.GetDataRowsAsync(metadata))
                {
                    var dataArray = await rowFactory().ConfigureAwait(false);
                    if (dataArray != null)
                    {
                        data.Add(dataArray);
                        rowFactories?.Add(rowFactory);
                    }
                }
            }
            finally
            {
                TestOnDisposeRaiser.DeferToSessionEnd(metadata.TestBuilderContext.Current);
            }
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Failed to get data from source: {ex.Message}", ex);
        }

        return await Task.FromResult(data).ConfigureAwait(false);
    }

    private static int CalculateInheritanceDepth(Type testClass, MethodInfo testMethod)
    {
        // If the method is declared directly in the test class, depth is 0
        if (testMethod.DeclaringType == testClass)
        {
            return 0;
        }

        // Count how many levels up the inheritance chain the method is declared
        var depth = 0;
        var currentType = testClass.BaseType;

        while (currentType != null && currentType != typeof(object))
        {
            depth++;
            if (testMethod.DeclaringType == currentType)
            {
                return depth;
            }
            currentType = currentType.BaseType;
        }

        // This shouldn't happen in normal cases, but return the depth anyway
        return depth;
    }

    private static TestMetadata BuildTestMetadata(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicFields | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods)]
        Type testClass,
        MethodInfo testMethod,
        IDataSourceAttribute[]? classDataSources = null,
        IDataSourceAttribute[]? methodDataSources = null,
        Func<Type[], object?[], object>? instanceFactory = null)
    {
        var testName = GenerateTestName(testClass, testMethod);

        var inheritanceDepth = CalculateInheritanceDepth(testClass, testMethod);

        // Determine the actual class type for generic type resolution
        // If the method is declared in a generic base class, use the constructed version from the inheritance hierarchy
        var typeForGenericResolution = testClass;
        if (testMethod.DeclaringType != null &&
            testMethod.DeclaringType != testClass &&
            testMethod.DeclaringType.IsGenericTypeDefinition)
        {
            // Find the constructed generic type in the inheritance chain
            var baseType = testClass.BaseType;
            while (baseType != null)
            {
                if (baseType.IsGenericType &&
                    baseType.GetGenericTypeDefinition() == testMethod.DeclaringType)
                {
                    typeForGenericResolution = baseType;
                    break;
                }
                baseType = baseType.BaseType;
            }
        }

        try
        {
            return new ReflectionTestMetadata(testClass, testMethod)
            {
                TestName = testName,
                TestClassType = typeForGenericResolution, // Use resolved type for generic resolution (may be constructed generic base)
                TestMethodName = testMethod.Name,
                Dependencies = ReflectionAttributeExtractor.ExtractDependencies(testClass, testMethod),
                DataSources = methodDataSources ?? ReflectionAttributeExtractor.ExtractMethodDataSources(testMethod, testClass),
                ClassDataSources = classDataSources ?? ReflectionAttributeExtractor.ExtractDataSources(testClass),
                PropertyDataSources = ReflectionAttributeExtractor.ExtractPropertyDataSources(testClass),
                InstanceFactory = instanceFactory ?? CreateInstanceFactory(testClass)!,
                TestInvoker = CreateTestInvoker(testClass, testMethod),
                FilePath = ExtractFilePath(testMethod) ?? "Unknown",
                LineNumber = ExtractLineNumber(testMethod) ?? 0,
                MethodMetadata = ReflectionMetadataBuilder.CreateMethodMetadata(testClass, testMethod),
                GenericTypeInfo = ReflectionGenericTypeResolver.ExtractGenericTypeInfo(typeForGenericResolution),
                GenericMethodInfo = ReflectionGenericTypeResolver.ExtractGenericMethodInfo(testMethod),
                GenericMethodTypeArguments = testMethod.IsGenericMethodDefinition ? null : testMethod.GetGenericArguments(),
                AttributeFactory = () => ReflectionAttributeExtractor.GetAllAttributes(testClass, testMethod),
                RepeatCount = testMethod.GetCustomAttribute<RepeatAttribute>()?.Times
                    ?? testClass.GetCustomAttribute<RepeatAttribute>()?.Times
                    ?? testClass.Assembly.GetCustomAttribute<RepeatAttribute>()?.Times,
                PropertyInjections = PropertySourceRegistry.DiscoverInjectableProperties(testClass),
                InheritanceDepth = inheritanceDepth
            };
        }
        catch (Exception ex)
        {
            return CreateFailedTestMetadata(testClass, testMethod, ex);
        }
    }


    private static string GenerateTestName(Type testClass, MethodInfo testMethod)
    {
        // Check for DisplayNameAttribute and extract the template
        var displayNameAttr = testMethod.GetCustomAttribute<DisplayNameAttribute>();
        if (displayNameAttr != null)
        {
            // Extract the display name template from the attribute
            // We can't fully process it here because we don't have parameter values yet
            // But we can at least show the template for tests without parameters
            var displayNameField = typeof(DisplayNameAttribute).GetField("displayName",
                BindingFlags.NonPublic | BindingFlags.Instance);
            if (displayNameField != null)
            {
                var displayNameValue = displayNameField.GetValue(displayNameAttr) as string;
                if (!string.IsNullOrEmpty(displayNameValue) && !displayNameValue!.Contains("$"))
                {
                    // If the display name doesn't have parameter placeholders, use it directly
                    return displayNameValue;
                }
            }
        }

        // For constructed generic methods (e.g., from MakeGenericMethod), include type arguments
        // formatted as source-gen formats them, like "MethodName<int>" (#7105)
        if (testMethod.IsGenericMethod && !testMethod.IsGenericMethodDefinition)
        {
            return TypeNameFormatter.AppendGenericArguments(testMethod.Name, testMethod.GetGenericArguments());
        }

        // Default format - just method name
        return testMethod.Name;
    }

    private static Func<Type[], object?[], object> CreateInstanceFactory([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type testClass)
    {
        // For generic types, we need to handle MakeGenericType
        if (testClass.IsGenericTypeDefinition)
        {
            return (typeArgs, args) =>
            {
                if (typeArgs == null || typeArgs.Length == 0)
                {
                    throw new InvalidOperationException(
                        $"Cannot create instance of generic type definition {testClass.FullName} without type arguments.");
                }

                if (typeArgs.Length != testClass.GetGenericArguments().Length)
                {
                    throw new InvalidOperationException(
                        $"Type argument count mismatch for {testClass.FullName}: expected {testClass.GetGenericArguments().Length}, got {typeArgs.Length}");
                }

                var closedType = testClass.MakeGenericType(typeArgs);
                if (args.Length == 0)
                {
                    return Activator.CreateInstance(closedType)!;
                }
                return Activator.CreateInstance(closedType, args)!;
            };
        }

        // Constructed generic types (e.g., from DiscoverGenericTests) are already closed, so type arguments are ignored
        var constructors = ReflectionGenericTypeResolver.GetRowConstructors(testClass);
        if (constructors.Infos.Length == 0)
        {
            return (_, _) => Activator.CreateInstance(testClass)!;
        }

        var fixedIndex = SelectInstanceConstructorWithoutRow(constructors);
        if (fixedIndex >= 0)
        {
            var factory = CreateReflectionInstanceFactory(constructors.Infos[fixedIndex]);
            var shape = constructors.Shapes[fixedIndex];
            // A row that leaves a required parameter without a value, such as the fallback row of an empty class data
            // source, fails as in source-generated mode instead of receiving null (#7442).
            var minimum = shape.CollectsTrailingArguments
                ? Math.Min(shape.RequiredCount, shape.ParameterTypes.Count - 1)
                : shape.RequiredCount;
            if (minimum == 0)
            {
                return (_, args) => factory(args);
            }

            var className = testClass.Name.IndexOf('`') is var tick and > 0 ? testClass.Name.Substring(0, tick) : testClass.Name;
            return (_, args) => args.Length < minimum
                ? throw new InvalidOperationException(
                    $"{className} needs at least {minimum} constructor value(s), but the class data row has {args.Length}. If its data source returned no rows, set SkipIfEmpty = true to skip the test instead.")
                : factory(args);
        }

        // Several public constructors: each row builds the instance with the first one whose parameters suit its value
        // count, the rule class-row inference and generated factories share (ConstructorRowInference, #7365). A row no
        // constructor takes fails instead of losing values.
        var factories = new Func<object?[], object>?[constructors.Infos.Length];
        return (_, args) =>
        {
            var index = -1;
            for (var i = 0; i < constructors.Shapes.Length && index < 0; i++)
            {
                if (constructors.Shapes[i].IsPublic && ConstructorRowInference.FitsCount(constructors.Shapes[i], args.Length))
                {
                    index = i;
                }
            }

            if (index < 0)
            {
                throw new InvalidOperationException(
                    $"The class data row with {args.Length} value(s) fits no public constructor of {testClass.Name}. Mark the intended constructor with [TestConstructor] or change the row to match one.");
            }

            var selected = factories[index] ??= CreateReflectionInstanceFactory(constructors.Infos[index]);
            return selected(args);
        };
    }

    /// <summary>
    /// The constructor every row uses when the choice does not depend on the row: the one marked
    /// <c>[TestConstructor]</c>, or the only public one. -1 when rows choose among several.
    /// </summary>
    private static int SelectInstanceConstructorWithoutRow(ReflectionGenericTypeResolver.RowConstructors constructors)
    {
        var publicCount = 0;
        var lastPublic = -1;
        for (var i = 0; i < constructors.Shapes.Length; i++)
        {
            if (!constructors.Shapes[i].IsPublic)
            {
                continue;
            }

            if (constructors.Shapes[i].IsTestConstructor)
            {
                return i;
            }

            publicCount++;
            lastPublic = i;
        }

        return publicCount == 1 ? lastPublic : -1;
    }

    private static Func<object, object?[], Task> CreateTestInvoker(Type testClass, MethodInfo testMethod)
    {
        return CreateReflectionTestInvoker(testClass, testMethod);
    }

    private static bool IsCompilerGenerated([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods)] Type type)
    {
        // If the type is not marked as compiler-generated, it's not compiler-generated
        if (!type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
        {
            return false;
        }

        // If the type is compiler-generated but contains test methods, allow it
        // This handles cases like Reqnroll-generated test classes that should be executed
        return !HasTestMethods(type);
    }

    private static bool HasTestMethods([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods)] Type type)
    {
        try
        {
            var methods = type.GetMethods(TestMethodBindingFlags);
            foreach (var method in methods)
            {
                if (method.IsDefined(typeof(TestAttribute), inherit: false) && HasSupportedTestMethodAccessibility(method, type))
                {
                    return true;
                }
            }
            return false;
        }
        catch
        {
            // If we can't access the methods, treat it as not having test methods
            return false;
        }
    }

    /// <summary>
    /// Resolves method-level generic instantiations from [GenerateGenericTest] attributes.
    /// For non-generic methods, yields the method as-is.
    /// For generic methods with [GenerateGenericTest], yields concrete method instantiations the way the
    /// source generator does. First, each data source that infers the type arguments closes the method over
    /// them (<c>[Arguments(1)]</c> becomes <c>Test&lt;int&gt;(1)</c>; see
    /// <see cref="InferMethodInstantiationsFromDataSources"/>). Then each [GenerateGenericTest] type set that
    /// no data source inferred runs with every data source.
    /// <c>MethodArguments</c> restricts the data sources for that instantiation; null means all of them.
    /// </summary>
    internal static IEnumerable<(MethodInfo Method, TestMetadata? FailedMetadata, IDataSourceAttribute[]? MethodArguments)> ResolveMethodInstantiations(
        Type concreteClassType,
        MethodInfo method)
    {
        // If method is not generic, yield it directly
        if (!method.IsGenericMethodDefinition)
        {
            yield return (method, null, null);
            yield break;
        }

        // Check for [GenerateGenericTest] attributes on the method
        var generateGenericTestAttributes = method.GetCustomAttributes<GenerateGenericTestAttribute>(inherit: false).ToArray();

        if (generateGenericTestAttributes.Length == 0)
        {
            // Typed data sources close the method over their declared type arguments, as the source
            // generator does (#7206). The generic method definition runs every other source, and TestBuilder
            // infers its type arguments from their values later.
            foreach (var instantiation in ResolveDeclaredTypedSourceInstantiations(concreteClassType, method))
            {
                yield return instantiation;
            }

            yield break;
        }

        var methodGenericParams = method.GetGenericArguments();
        var processedTypeArguments = new HashSet<Type[]>(TypeArrayComparer.Instance);

        // [Arguments] rows and [GenerateGenericTest] types that break the method's constraints. They are
        // reported together as one failed test per row or type, with the same message and in the same order
        // as source-generated mode (#7107, #7153).
        var (inferredInstantiations, constraintViolations) = InferMethodInstantiationsFromDataSources(concreteClassType, method, methodGenericParams.Length, generateGenericTestAttributes);

        foreach (var (inferredMethod, typeArguments, rows) in inferredInstantiations)
        {
            processedTypeArguments.Add(typeArguments);
            yield return (inferredMethod, null, rows);
        }

        // Process each [GenerateGenericTest] attribute
        foreach (var genAttr in generateGenericTestAttributes)
        {
            var typeArguments = genAttr.TypeArguments;

            // A wrongly sized or empty [GenerateGenericTest] fails like a constraint violation, in declaration
            // order and with the same message as source-generated mode, so both modes report the same test (#7222).
            if (GetGenerateGenericTestArityError(method.Name, typeArguments, methodGenericParams.Length) is { } arityError)
            {
                (constraintViolations ??= []).Add(GenericConstraintViolationDataSource.Create(arityError));
                continue;
            }

            // A data source already produced this instantiation
            if (!processedTypeArguments.Add(typeArguments))
            {
                continue;
            }

            if (ReflectionGenericTypeResolver.FindConstraintViolation(method, typeArguments) is { } constraintViolation)
            {
                (constraintViolations ??= []).Add(GenericConstraintViolationDataSource.Create(constraintViolation));
                continue;
            }

            // Try to create concrete method - capture result outside try-catch for yield
            MethodInfo? resolvedMethod = null;
            TestMetadata? errorMetadata = null;

            try
            {
                // Create concrete method
                resolvedMethod = method.MakeGenericMethod(typeArguments);
            }
            catch (ArgumentException ex)
            {
                // Constraint violation
                errorMetadata = CreateFailedMethodGenericMetadata(
                    concreteClassType,
                    method,
                    $"[GenerateGenericTest] constraint violation on method '{method.Name}': {ex.Message}. " +
                    $"Type arguments: [{string.Join(", ", typeArguments.Select(static t => t.Name))}]");
            }
            catch (Exception ex)
            {
                errorMetadata = CreateFailedMethodGenericMetadata(
                    concreteClassType,
                    method,
                    $"Failed to create concrete method for '{method.Name}': {ex.Message}");
            }

            // Yield result outside of try-catch
            if (errorMetadata != null)
            {
                yield return (method, errorMetadata, null);
            }
            else if (resolvedMethod != null)
            {
                yield return (resolvedMethod, null, null);
            }
        }

        if (constraintViolations != null)
        {
            var testAttribute = method.GetCustomAttribute<TestAttribute>();
            yield return (method, GenericConstraintViolationTestMetadata.Create(
                concreteClassType,
                method.Name,
                ReflectionMetadataBuilder.CreateMethodMetadata(concreteClassType, method),
                testAttribute?.File ?? "Unknown",
                testAttribute?.Line ?? 0,
                constraintViolations.ToArray(),
                () => GetFailedTestAttributes(method)), null);
        }
    }

    /// <summary>
    /// For a generic method without [GenerateGenericTest]: closes the method over the declared type arguments of
    /// each typed data source (<c>DataSourceGeneratorAttribute&lt;T...&gt;</c>), as the generator's
    /// <c>InferTypesFromDataSourceAttribute</c> does, so both modes run the same closed method (#7206). Typed
    /// sources declaring the same types share one instantiation, as the generator joins them (#7163). The
    /// generic method definition runs the other sources and infers its type arguments from their values, as
    /// before. A source whose declared types break the method's constraints stays there too, so reflection mode
    /// still runs it on its values' types (#7116).
    /// </summary>
    private static IEnumerable<(MethodInfo Method, TestMetadata? FailedMetadata, IDataSourceAttribute[]? MethodArguments)> ResolveDeclaredTypedSourceInstantiations(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicFields)]
        Type concreteClassType,
        MethodInfo method)
    {
        // The same extraction BuildTestMetadata uses when it is given no sources, so the remaining sources are
        // unchanged
        IDataSourceAttribute[] dataSources;
        try
        {
            dataSources = ReflectionAttributeExtractor.ExtractMethodDataSources(method, concreteClassType);
        }
        catch (Exception)
        {
            // An attribute that throws (for example from its constructor) must fail only this method, not the
            // whole assembly: callers enumerate this outside their per-method try. Yielding the open method with
            // no sources lets BuildTestMetadata repeat the extraction inside its own handler and report the
            // failure as a failed test, as it did before #7206.
            dataSources = [];
        }

        List<(MethodInfo Method, List<IDataSourceAttribute> Rows)>? instantiations = null;
        List<IDataSourceAttribute>? remaining = null;

        foreach (var dataSource in dataSources)
        {
            if (CloseOverDeclaredTypedSourceTypes(method, dataSource) is not { } closedMethod)
            {
                (remaining ??= []).Add(dataSource);
                continue;
            }

            var typeArguments = closedMethod.GetGenericArguments();
            var index = instantiations?.FindIndex(x => TypeArrayComparer.Instance.Equals(x.Method.GetGenericArguments(), typeArguments)) ?? -1;
            if (index >= 0)
            {
                // The class is already closed here. This is declared method-source selection, not
                // inference of class type arguments (which has a separate policy).
                instantiations![index].Rows.Add(dataSource);
            }
            else
            {
                (instantiations ??= []).Add((closedMethod, [dataSource]));
            }
        }

        if (instantiations is null)
        {
            yield return (method, null, null);
            yield break;
        }

        foreach (var (closedMethod, rows) in instantiations)
        {
            yield return (closedMethod, null, rows.ToArray());
        }

        if (remaining is not null)
        {
            yield return (method, null, remaining.ToArray());
        }
    }

    /// <summary>
    /// <paramref name="dataSources"/> without the typed sources whose declared types close
    /// <paramref name="method"/>: those run on their own instantiation (#7206).
    /// </summary>
    private static IDataSourceAttribute[] ExcludeDeclaredTypedSources(MethodInfo method, IDataSourceAttribute[] dataSources)
        => Array.FindAll(dataSources, dataSource => CloseOverDeclaredTypedSourceTypes(method, dataSource) is null);

    /// <summary>
    /// The generic method <paramref name="method"/> closed over the declared type arguments of the typed data
    /// source <paramref name="dataSource"/>, or null when the source declares none for it or they break the
    /// method's constraints.
    /// </summary>
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Reflection mode is not used in AOT; MakeGenericMethod over a data source's declared type arguments")]
    private static MethodInfo? CloseOverDeclaredTypedSourceTypes(MethodInfo method, IDataSourceAttribute dataSource)
    {
        if (dataSource is ArgumentsAttribute)
        {
            return null;
        }

        var classGenericParameterCount = method.DeclaringType is { IsGenericType: true } declaringType
            ? declaringType.GetGenericArguments().Length
            : 0;
        if (InferTypesFromTypedDataSource(dataSource, method, method.GetGenericArguments().Length, classGenericParameterCount) is not { } typeArguments)
        {
            return null;
        }

        try
        {
            return method.MakeGenericMethod(typeArguments);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// The failure message for a method-level [GenerateGenericTest] whose type arguments do not match the
    /// method's type parameters or that names a null or pointer type, or null when it is valid. Source-generated mode
    /// (<c>DescribeGenerateGenericTestArityError</c> in TUnit.Core.SourceGenerator) builds the text from the same
    /// <see cref="GenerateGenericTestArityMessages"/>.
    /// </summary>
    private static string? GetGenerateGenericTestArityError(string methodName, Type[] typeArguments, int methodTypeParameterCount)
    {
        // [GenerateGenericTest((Type)null!)] stores a null element; pointers cannot be type arguments either.
        var described = new (string Name, bool IsInvalid)[typeArguments.Length];
        for (var i = 0; i < typeArguments.Length; i++)
        {
            var typeArgument = typeArguments[i];
            described[i] = typeArgument is null
                ? (GenerateGenericTestArityMessages.NullTypeName, true)
                : (typeArgument.Name, typeArgument.IsPointer
#if NET8_0_OR_GREATER
                    || typeArgument.IsFunctionPointer
#endif
                );
        }

        return GenerateGenericTestArityMessages.Validate(methodName, described, methodTypeParameterCount);
    }

    /// <summary>
    /// Closes <paramref name="method"/> over the types inferred from its data sources, in the order the source
    /// generator uses:
    /// <list type="number">
    /// <item>Each [Arguments] row (<c>InferTypesFromArgumentsAttribute</c>): a type parameter is inferred only
    /// from a value passed directly to a parameter of that type (a null value infers <c>object</c>), and every
    /// type parameter must be inferred. The instantiation runs only those rows.</item>
    /// <item>Each typed data source deriving from <c>DataSourceGeneratorAttribute&lt;T...&gt;</c> or
    /// <c>AsyncDataSourceGeneratorAttribute&lt;T...&gt;</c> (<c>InferTypesFromDataSourceAttribute</c>). The
    /// instantiation runs only that source.</item>
    /// <item>Parameter attributes implementing <see cref="TUnit.Core.Interfaces.IInfersType{T}"/>
    /// (<c>InferTypesFromTypeInferringAttributes</c>). That instantiation runs every data source, so its
    /// <c>Rows</c> is null.</item>
    /// <item>[MethodDataSource] members of the test class returning <c>IEnumerable&lt;Func&lt;(...)&gt;&gt;</c>
    /// (<c>InferTypesFromMethodDataSource</c>). The instantiation runs only that source.</item>
    /// </list>
    /// Sources whose types violate the constraints are skipped, except [Arguments] rows: a literal row cannot
    /// run on the [GenerateGenericTest] types instead, so each one is returned in <c>RowViolations</c>
    /// and fails with the constraint message, as in the source generator (#7153). Sources inferring types that
    /// are already instantiated are dropped, except further [Arguments] rows, which join the instantiation an
    /// earlier [Arguments] row created, and [Arguments&lt;T&gt;] rows, which join any data source's instantiation.
    /// A skipped source other than an [Arguments] row runs on the
    /// [GenerateGenericTest] types instead; when a data source already instantiated those types, the skipped
    /// source joins that instantiation, as the generator's <c>JoinDeferredDataSources</c> does (#7116).
    /// </summary>
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Reflection mode is not used in AOT; MakeGenericMethod over types inferred from attribute values")]
    private static (List<(MethodInfo Method, Type[] TypeArguments, IDataSourceAttribute[]? Rows)> Instantiations, List<IDataSourceAttribute>? RowViolations) InferMethodInstantiationsFromDataSources(
        Type testClass,
        MethodInfo method,
        int genericParameterCount,
        GenerateGenericTestAttribute[] generateGenericTestAttributes)
    {
        var instantiations = new List<(MethodInfo Method, Type[] TypeArguments, List<IDataSourceAttribute>? Rows)>();
        List<IDataSourceAttribute>? skippedSources = null;
        List<IDataSourceAttribute>? rowViolations = null;
        var parameters = method.GetParameters();
        var dataSources = ReflectionAttributeExtractor.ExtractDataSources(method);

        // Further [Arguments] rows inferring types that an earlier [Arguments] row instantiated join that
        // instantiation, as the generator does: on a non-generic class through isMethodArgumentsRow, and on a
        // generic class because an instantiation built from class and method rows runs every method [Arguments]
        // row. Any other source inferring types that are already instantiated is dropped, as the generator's
        // processedTypeCombinations does.
        // Row values bind to the data parameters only; the engine supplies any CancellationToken, wherever it
        // is declared. The source generator skips tokens the same way when it infers from [Arguments] rows
        // and from [MethodDataSource] tuple elements.
        ParameterInfo[]? dataParameters = null;
        var classGenericParameterCount = method.DeclaringType is { IsGenericType: true } declaringType
            ? declaringType.GetGenericArguments().Length
            : 0;
        foreach (var rule in GenericMethodInferencePolicy.Rules)
        {
            if (rule.Source == GenericMethodInferencePolicy.Source.ParameterAttribute)
            {
                AddInstantiation(InferTypesFromTypeInferringAttributes(parameters, genericParameterCount), null, source: rule.Source);
                continue;
            }

            foreach (var dataSource in dataSources)
            {
                switch (rule.Source)
                {
                    case GenericMethodInferencePolicy.Source.Arguments when dataSource is ArgumentsAttribute arguments:
                        dataParameters ??= Array.FindAll(parameters, static parameter => parameter.ParameterType != typeof(CancellationToken));
                        AddInstantiation(InferMethodTypeArguments(arguments.Values, dataParameters, genericParameterCount), arguments, isMethodArgumentsRow: true, source: rule.Source);
                        break;
                    case GenericMethodInferencePolicy.Source.TypedDataSource when dataSource is not ArgumentsAttribute:
                        AddInstantiation(InferTypesFromTypedDataSource(dataSource, method, genericParameterCount, classGenericParameterCount), dataSource, source: rule.Source);
                        break;
                    // Instance and derived static sources use the explicit method types, even when
                    // another source already inferred that instantiation. Join them below in declaration order.
                    case GenericMethodInferencePolicy.Source.MethodDataSource when dataSource is MethodDataSourceAttribute skippedMethodSource
                        && skippedMethodSource.GetType() != typeof(MethodDataSourceAttribute)
                        && !(skippedMethodSource.GetType().IsGenericType
                            && skippedMethodSource.GetType().GetGenericTypeDefinition() == typeof(MethodDataSourceAttribute<>)):
                        (skippedSources ??= []).Add(dataSource);
                        break;
                    case GenericMethodInferencePolicy.Source.MethodDataSource when dataSource is MethodDataSourceAttribute methodDataSource:
                        dataParameters ??= Array.FindAll(parameters, static parameter => parameter.ParameterType != typeof(CancellationToken));
                        AddInstantiation(InferTypesFromMethodDataSource(testClass, methodDataSource, dataParameters, genericParameterCount), methodDataSource, source: rule.Source);
                        break;
                }
            }
        }

        if (skippedSources is not null)
        {
            foreach (var generateGenericTest in generateGenericTestAttributes)
            {
                var index = instantiations.FindIndex(x => TypeArrayComparer.Instance.Equals(x.TypeArguments, generateGenericTest.TypeArguments));
                if (index < 0 || instantiations[index].Rows is not { } rows)
                {
                    continue;
                }

                foreach (var skipped in skippedSources)
                {
                    if (!rows.Exists(row => ReferenceEquals(row, skipped)))
                    {
                        rows.Add(skipped);
                    }
                }

                // Declaration order, as the generator emits the rows, so both modes number them alike
                rows.Sort((x, y) => DeclarationIndex(x).CompareTo(DeclarationIndex(y)));
            }
        }

        var result = new List<(MethodInfo Method, Type[] TypeArguments, IDataSourceAttribute[]? Rows)>(instantiations.Count);
        foreach (var (closedMethod, typeArguments, rows) in instantiations)
        {
            result.Add((closedMethod, typeArguments, rows?.ToArray()));
        }

        return (result, rowViolations);

        int DeclarationIndex(IDataSourceAttribute row)
        {
            for (var i = 0; i < dataSources.Length; i++)
            {
                if (ReferenceEquals(dataSources[i], row))
                {
                    return i;
                }
            }

            return dataSources.Length;
        }

        // This collector is called only when explicit method types exist. Without them, reflection
        // uses ResolveDeclaredTypedSourceInstantiations and runtime inference instead.
        void AddInstantiation(Type[]? typeArguments, IDataSourceAttribute? row, GenericMethodInferencePolicy.Source source,
            bool isMethodArgumentsRow = false)
        {
            if (typeArguments is null)
            {
                return;
            }

            var index = instantiations.FindIndex(x => TypeArrayComparer.Instance.Equals(x.TypeArguments, typeArguments));
            if (index >= 0)
            {
                // [Arguments] rows are processed first, so an instantiation whose rows are [Arguments] rows was
                // created by one
                if (isMethodArgumentsRow
                    && row is not null
                    && instantiations[index].Rows is [ArgumentsAttribute, ..] rows)
                {
                    rows.Add(row);
                }
                // An [Arguments<T>] row is a literal row too: it joins any data source's instantiation of its
                // types rather than being dropped, as the generator joins it (#7214). Rows keep declaration
                // order, as the generator emits them.
                else if (row is not null
                    && GenericMethodInferencePolicy.JoinsDuplicate(
                        isLiteralRow: IsTypedArgumentsRow(row), joinsInferredSources: false)
                    && instantiations[index].Rows is { } existingRows
                    && !existingRows.Exists(existing => ReferenceEquals(existing, row)))
                {
                    existingRows.Add(row);
                    existingRows.Sort((x, y) => DeclarationIndex(x).CompareTo(DeclarationIndex(y)));
                }

                return;
            }

            MethodInfo closedMethod;
            try
            {
                closedMethod = method.MakeGenericMethod(typeArguments);
            }
            catch (ArgumentException ex)
            {
                // Constraint violation. A literal [Arguments] row cannot run on the [GenerateGenericTest] types,
                // so it fails with the constraint message, wrapped so that its own values are still produced
                // first (#7153). Any other source is skipped and runs on those types instead (#7116), as the
                // source generator skips it.
                if (GenericMethodInferencePolicy.ReportsConstraintViolation(source, hasExplicitTypes: true) && isMethodArgumentsRow && row is not null)
                {
                    // FindConstraintViolation produces the generator's message. It returns null only for a type-argument
                    // count mismatch or when MakeGenericMethod succeeds, and neither can happen once MakeGenericMethod
                    // has thrown. The runtime message is an intentional defensive fallback, so the row is still
                    // reported rather than dropped, even if its wording would then differ from source-gen.
                    var message = ReflectionGenericTypeResolver.FindConstraintViolation(method, typeArguments) ?? ex.Message;
                    (rowViolations ??= []).Add(GenericConstraintViolationDataSource.Create(message, row));
                }
                else if (row is not null and not ArgumentsAttribute)
                {
                    (skippedSources ??= []).Add(row);
                }

                return;
            }

            instantiations.Add((closedMethod, typeArguments, row is null || !GenericMethodInferencePolicy.GetRule(source).ScopesRows ? null : [row]));
        }
    }

    private static bool IsTypedArgumentsRow(IDataSourceAttribute dataSource)
        => dataSource.GetType() is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(ArgumentsAttribute<>);

    /// <summary>
    /// Mirrors the generator's <c>InferTypesFromDataSourceAttribute</c> for generic methods: reads the type
    /// arguments of the <c>DataSourceGeneratorAttribute</c> / <c>AsyncDataSourceGeneratorAttribute</c> base.
    /// One type parameter takes the first type argument — matched against the data parameters first
    /// (<see cref="InferTypesFromTypedRow"/>, #8070), binding the row type whole when no parameter shape
    /// explains it; otherwise a single tuple argument with one element per type parameter, or one type
    /// argument per type parameter. On a generic class, a source whose type
    /// arguments cover the class type parameters as well infers none: the generator closes the class and the
    /// method over them together, so the class was already closed over them here. A source deriving from
    /// <c>TypedDataSourceAttribute&lt;T&gt;</c> without a generator base, such as [Arguments&lt;T&gt;], matches
    /// its row type against the data parameters instead (<see cref="InferTypesFromTypedRow"/>).
    /// </summary>
    private static Type[]? InferTypesFromTypedDataSource(IDataSourceAttribute dataSource, MethodInfo method, int genericParameterCount, int classGenericParameterCount)
    {
        for (var baseType = dataSource.GetType().BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (!baseType.IsGenericType)
            {
                continue;
            }

            // The generator bases derive from TypedDataSourceAttribute<T> too, and are reached first
            var definition = baseType.GetGenericTypeDefinition();
            if (definition == typeof(TypedDataSourceAttribute<>))
            {
                return InferTypesFromTypedRow(method, baseType.GetGenericArguments()[0], genericParameterCount);
            }

            if (definition.Namespace != "TUnit.Core"
                || !(definition.Name.StartsWith("DataSourceGeneratorAttribute`", StringComparison.Ordinal)
                     || definition.Name.StartsWith("AsyncDataSourceGeneratorAttribute`", StringComparison.Ordinal)))
            {
                continue;
            }

            var typeArguments = baseType.GetGenericArguments();

            if (classGenericParameterCount > 0)
            {
                var combinedCount = classGenericParameterCount + genericParameterCount;
                var combined = typeArguments.Length == combinedCount ? typeArguments
                    : typeArguments is [{ } combinedTuple] && GetValueTupleElementTypes(combinedTuple) is { } combinedElements
                        && combinedElements.Length == combinedCount ? combinedElements
                    : null;
                if (combined is not null)
                {
                    // The source closes the class and the method together, as the generator pairs them: on the closed
                    // class its leading types name, the method takes the rest (#7390). Elsewhere it infers none.
                    if (method.DeclaringType is { IsConstructedGenericType: true } closedClass
                        && AreSameTypeArguments(closedClass.GetGenericArguments(), Slice(combined, 0, classGenericParameterCount)))
                    {
                        return Slice(combined, classGenericParameterCount, genericParameterCount);
                    }

                    return null;
                }
            }

            if (genericParameterCount == 1 && typeArguments.Length >= 1)
            {
                // A single-column source's row may bind through the parameter's own shape (#8070): an
                // IEnumerable<U> parameter takes a List<int> row as U = int. Match the row against the
                // data parameters first, and fall back to binding the row type whole when no parameter
                // shape explains it. With more columns, typeArguments[0] is the first column's type, not
                // the row, so it keeps binding whole to the lone type parameter without shape matching.
                if (typeArguments.Length == 1)
                {
                    return InferTypesFromTypedRow(method, typeArguments[0], genericParameterCount) ?? [typeArguments[0]];
                }

                return [typeArguments[0]];
            }

            if (typeArguments is [{ } tuple]
                && GetValueTupleElementTypes(tuple) is { } tupleElements
                && tupleElements.Length == genericParameterCount)
            {
                return tupleElements;
            }

            return typeArguments.Length == genericParameterCount ? typeArguments : null;
        }

        return null;
    }

    /// <summary>
    /// Mirrors the generator's <c>TypedDataSourceInference.InferMethodTypeArgumentsFromRowType</c> (#7214): a
    /// typed row of type <paramref name="rowType"/> binds to the data parameters (any CancellationToken
    /// excluded): a tuple row spreads one element per leading data parameter, as ToObjectArray spreads it, an
    /// object[], System.Tuple, other ITuple or nullable tuple row infers nothing, and any other row binds whole to a single data parameter, or
    /// to the first of several, with omitted trailing parameters optional (params arrays and
    /// params collections included). A Func&lt;T&gt; row, a TestDataRow&lt;T&gt; row and a TestDataRow&lt;Func&lt;T&gt;&gt; row bind as their
    /// T, since they are invoked and unwrapped before invocation, and a reference-type array T there spreads, so its element binds. A T? parameter takes a value of its underlying type. Each parameter type is matched against its value type, including
    /// type arguments nested in generic parameter types. Every type parameter must be inferred, each to one type.
    /// </summary>
    private static Type[]? InferTypesFromTypedRow(MethodInfo method, Type rowType, int genericParameterCount)
    {
        // The row reaches the method as ToObjectArray and TestDataRowUnwrapper.UnwrapArray produce it: a
        // Func<T> row is invoked once, a TestDataRow<T> row is unwrapped, and a Func<T> inside it is invoked
        // once, so the value binds as that T.
        rowType = UnwrapFunc(rowType);
        if (IsNullableTuple(rowType))
        {
            return null;
        }

        var spreadsReferenceArray = false;
        var testDataRowType = FindTestDataRowType(rowType);
        var isTestDataRow = testDataRowType is not null;
        if (testDataRowType is not null)
        {
            rowType = UnwrapFunc(testDataRowType.GetGenericArguments()[0]);
            if (IsNullableTuple(rowType))
            {
                return null;
            }

            // UnwrapArray spreads a TestDataRow value that is an object?[], which a reference-type array
            // is through array covariance (ToObjectArray keeps a bare one whole). The elements bind as
            // their declared type; an object element type declares nothing, so leave it to runtime inference.
            if (IsSingleDimensionalZeroBasedArray(rowType) && rowType.GetElementType() is { IsValueType: false, IsPointer: false } elementType)
            {
                if (elementType == typeof(object))
                {
                    return null;
                }

                rowType = elementType;
                spreadsReferenceArray = true;
            }
        }

        var dataParameters = Array.FindAll(method.GetParameters(), static parameter => parameter.ParameterType != typeof(CancellationToken));
        var requiredCount = 0;
        foreach (var parameter in dataParameters)
        {
            if (!parameter.IsOptional
                && !parameter.HasDefaultValue
                && !parameter.IsDefined(typeof(ParamArrayAttribute), false)
                && !IsParamCollection(parameter))
            {
                requiredCount++;
            }
        }

        var typeArguments = new Type?[genericParameterCount];

        if (!spreadsReferenceArray && GetValueTupleElementTypes(rowType) is { } tupleElements)
        {
            // ToObjectArray always spreads a tuple row, a one-element tuple included, so the tuple spreads
            // over the leading data parameters; omitted trailing ones take their defaults.
            // UnwrapArray runs after ToObjectArray, so the TestDataRow<T> element of a one-element tuple
            // row that is not itself a TestDataRow is unwrapped (and its Func invoked, its tuple or
            // reference array spread) like a whole TestDataRow<T> row.
            if (!isTestDataRow && tupleElements.Length == 1 && FindTestDataRowType(tupleElements[0]) is not null)
            {
                return InferTypesFromTypedRow(method, tupleElements[0], genericParameterCount);
            }

            // Values past the last data parameter are loose values a trailing array or params collection collects,
            // each binding to its element type, as the binder packs them (#7463). Any other signature rejects them.
            var collector = dataParameters.Length > 0 ? dataParameters[^1] : null;
            var trailingElement = collector is not null && tupleElements.Length > dataParameters.Length
                && (collector.IsDefined(typeof(ParamArrayAttribute), false) || IsParamCollection(collector) || IsSingleDimensionalZeroBasedArray(collector.ParameterType))
                ? ConstructorSelector.GetTrailingElementType(collector.ParameterType)
                : null;
            if (tupleElements.Length < requiredCount || tupleElements.Length > dataParameters.Length && trailingElement is null)
            {
                return null;
            }

            for (var i = 0; i < tupleElements.Length; i++)
            {
                var parameterType = trailingElement is not null && i >= dataParameters.Length - 1
                    ? trailingElement
                    : dataParameters[i].ParameterType;
                if (!MapTypedRowParameters(parameterType, tupleElements[i], typeArguments))
                {
                    return null;
                }
            }
        }
        else if (!spreadsReferenceArray
            && (rowType == typeof(object[])
                || rowType is { IsGenericType: true, Namespace: "System" } && rowType.Name.StartsWith("Tuple`", StringComparison.Ordinal)
                || IsITuple(rowType)))
        {
            // ToObjectArray also spreads an object[] row, whose value types the row type does not declare,
            // and a System.Tuple or other ITuple row (DataSourceHelpers.IsTuple spreads any runtime ITuple);
            // leave them to runtime inference.
            return null;
        }
        else if (dataParameters.Length == 1)
        {
            if (!MapTypedRowParameters(dataParameters[0].ParameterType, rowType, typeArguments))
            {
                return null;
            }
        }
        else if (dataParameters.Length > 1 && requiredCount <= 1)
        {
            // A scalar row binds to the first data parameter; the rest are optional.
            if (!MapTypedRowParameters(dataParameters[0].ParameterType, rowType, typeArguments))
            {
                return null;
            }
        }
        else
        {
            return null;
        }

        foreach (var typeArgument in typeArguments)
        {
            if (typeArgument is null)
            {
                return null;
            }
        }

        return typeArguments!;
    }

    private static Type UnwrapFunc(Type type)
        => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Func<>) ? type.GetGenericArguments()[0] : type;

    // A non-null ValueTuple<...>? value boxes to its underlying tuple, which ToObjectArray and UnwrapArray then
    // spread, but a null value binds whole as null, so the row's shape depends on its value and is left to
    // runtime inference.
    private static bool IsNullableTuple(Type type)
        => Nullable.GetUnderlyingType(type) is { } underlyingType && GetValueTupleElementTypes(underlyingType) is not null;

    /// <summary>
    /// The constructed <see cref="TestDataRow{T}"/> that <paramref name="type"/> is or derives from, or null.
    /// TestDataRowUnwrapper unwraps any row through ITestDataRow, so a record deriving from TestDataRow&lt;T&gt;
    /// binds as its T as well.
    /// </summary>
    private static Type? FindTestDataRowType(Type type)
    {
        for (Type? current = type; current is not null; current = current.BaseType)
        {
            if (TestDataRowUnwrapper.IsTestDataRowType(current))
            {
                return current;
            }
        }

        return null;
    }

    /// <summary>
    /// Matches <paramref name="parameterType"/> against <paramref name="valueType"/> for
    /// <see cref="InferTypesFromTypedRow"/>, recording each method type parameter it binds. Returns false when
    /// one type parameter binds two different types.
    /// </summary>
    private static bool MapTypedRowParameters(Type parameterType, Type valueType, Type?[] typeArguments)
    {
        if (parameterType.IsGenericParameter)
        {
            if (parameterType.DeclaringMethod is null)
            {
                return true;
            }

            var position = parameterType.GenericParameterPosition;
            if (typeArguments[position] is { } existing && existing != valueType)
            {
                return false;
            }

            typeArguments[position] = valueType;
            return true;
        }

        if (parameterType.IsArray && valueType.IsArray
            && parameterType.GetArrayRank() == valueType.GetArrayRank()
            && IsSingleDimensionalZeroBasedArray(parameterType) == IsSingleDimensionalZeroBasedArray(valueType))
        {
            return MapTypedRowParameters(parameterType.GetElementType()!, valueType.GetElementType()!, typeArguments);
        }

        // A T? parameter (Nullable<T>) takes a non-nullable value of its underlying type.
        if (parameterType.IsGenericType
            && parameterType.GetGenericTypeDefinition() == typeof(Nullable<>)
            && Nullable.GetUnderlyingType(valueType) is null)
        {
            return MapTypedRowParameters(parameterType.GetGenericArguments()[0], valueType, typeArguments);
        }

        if (parameterType.IsGenericType)
        {
            var definition = parameterType.GetGenericTypeDefinition();
            var parameterArguments = parameterType.GetGenericArguments();
            for (var current = valueType; current is not null; current = current.BaseType)
            {
                if (!MapMatchingType(current))
                {
                    return false;
                }
            }

            foreach (var implemented in AssemblyReferenceCache.GetInterfaces(valueType))
            {
                if (!MapMatchingType(implemented))
                {
                    return false;
                }
            }

            // As in source discovery, all matching constructions must agree, not just the first.
            bool MapMatchingType(Type candidate)
            {
                if (!candidate.IsGenericType || candidate.GetGenericTypeDefinition() != definition)
                {
                    return true;
                }

                var valueArguments = candidate.GetGenericArguments();
                for (var i = 0; i < parameterArguments.Length; i++)
                {
                    if (!MapTypedRowParameters(parameterArguments[i], valueArguments[i], typeArguments))
                    {
                        return false;
                    }
                }

                return true;
            }
        }

        return true;
    }

    // A row type that is or implements ITuple can yield a tuple that ToObjectArray spreads, so the generator's
    // IsITuple leaves it to runtime inference. netstandard2.0 has no ITuple type to reference, but .NET Framework
    // 4.7.1 and later define it at runtime, so match it by name there.
    private static bool IsITuple(Type type)
    {
#if NET
        return typeof(System.Runtime.CompilerServices.ITuple).IsAssignableFrom(type);
#else
        const string ITupleFullName = "System.Runtime.CompilerServices.ITuple";
        return type.FullName == ITupleFullName
            || Array.Exists(type.GetInterfaces(), static i => i.FullName == ITupleFullName);
#endif
    }

    private static bool IsSingleDimensionalZeroBasedArray(Type type)
    {
#if NET
        return type.IsSZArray;
#else
        return type.IsArray && type.Name.EndsWith("[]", StringComparison.Ordinal);
#endif
    }

    /// <summary>
    /// The class type arguments a method-level [MethodDataSource] infers from its member's declared rows, read against the
    /// test method's data parameters by the shared <see cref="DeclaredRowInference"/>. Mirrors the generator's
    /// <c>InferClassTypesFromMethodDataSource</c>: the member is the one invocation reads (on the test class, a
    /// <c>typeof(Provider)</c> or <c>[MethodDataSource&lt;Provider&gt;]</c>, by overload for its <c>Arguments</c>) and
    /// may be a method, property or field in any of the row shapes invocation enumerates (#7224, #7597).
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Reflection mode requires dynamic access to data source methods")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Reflection mode requires dynamic access to data source methods")]
    internal static Type[]? InferClassTypesFromMethodDataSource(Type testClass, MethodDataSourceAttribute source, ParameterInfo[] parameters, Type[] classParameters)
    {
        if (source is InstanceMethodDataSourceAttribute)
        {
            return null;
        }

        var memberType = source.GetDeclaredMemberType(source.ClassProvidingDataSource ?? testClass);
        if (memberType is null
            || MethodDataSourceAttribute.GetDeclaredRowType(memberType, out var spreadsReferenceArray, out var wrapperRemoved) is not { } rowType)
        {
            return null;
        }

        var inferred = DeclaredRowInference.Infer(ReflectionTypeModel.Instance, ReflectionGenericTypeResolver.DescribeDataParameters(parameters),
            new DeclaredRowInference.DeclaredRow<Type>(rowType, wrapperRemoved, spreadsReferenceArray), classParameters,
            IsUnknownDeclaredType);
        if (!DeclaredRowInference.IsComplete(inferred))
        {
            return null;
        }

        var result = new Type[inferred!.Length];
        for (var i = 0; i < result.Length; i++)
        {
            // Generated code must be able to name the type, as the generator's FindInaccessibleType requires.
            if (inferred[i]!.ContainsGenericParameters || !IsNameableFromTestAssembly(inferred[i]!, testClass.Assembly))
            {
                return null;
            }

            result[i] = inferred[i]!;
        }

        return result;
    }

    private static bool ContainsMethodTypeParameter(Type type, MethodInfo method)
    {
        if (type.IsGenericParameter)
        {
            return type.DeclaringMethod == method;
        }

        if (type.HasElementType)
        {
            return ContainsMethodTypeParameter(type.GetElementType()!, method);
        }

        if (type.IsGenericType)
        {
            foreach (var argument in type.GetGenericArguments())
            {
                if (ContainsMethodTypeParameter(argument, method))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>A declared row column that says nothing about its run-time type. Mirrors the generator's <c>IsUnknownDeclaredType</c>.</summary>
    private static bool IsUnknownDeclaredType(Type type) => type == typeof(object) || type.ContainsGenericParameters;

    /// <summary>
    /// Mirrors the generator's <c>InferTypesFromMethodDataSource</c>. It only reads attributes whose first
    /// constructor argument is the member name (<c>[MethodDataSource("Rows")]</c> and
    /// <c>[MethodDataSource&lt;T&gt;("Rows")]</c>), resolves the member using the same lookup as source invocation
    /// on the test class (or on <c>T</c>), and requires its declared type to be
    /// a supported row source, including asynchronous wrappers. Each tuple element is matched against the data parameter
    /// at the same position, including type arguments nested in generic parameter types. The caller passes
    /// the parameters without any CancellationToken, as the generator's <c>GetDataParameters</c> does.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Reflection mode requires dynamic access to data source members")]
    private static Type[]? InferTypesFromMethodDataSource(
        Type testClass,
        MethodDataSourceAttribute methodDataSource,
        ParameterInfo[] parameters,
        int genericParameterCount)
    {
        var attributeType = methodDataSource.GetType();
        // The built-in attribute, naming a member of the test class or of a typeof(Provider), or MethodDataSource<Provider>,
        // as the generator reads them; custom subclasses may remap their constructor arguments.
        var namedByString = attributeType == typeof(MethodDataSourceAttribute)
            || attributeType.IsGenericType && attributeType.GetGenericTypeDefinition() == typeof(MethodDataSourceAttribute<>);
        if (!namedByString)
        {
            return null;
        }

        // [MethodDataSource<T>("Rows")] reads Rows from T, not from the test class
        var providerType = methodDataSource.ClassProvidingDataSource ?? testClass;
        Type? memberType;
        try
        {
            memberType = methodDataSource.GetDeclaredMemberType(providerType);
        }
        catch (AmbiguousMatchException)
        {
            // Invocation reports the invalid source later; inference must not abort assembly discovery.
            return null;
        }

        // The shared declared-row reading first (#7597), as the generator does: when it infers every method type,
        // both modes agree by construction. The shapes it leaves open fall through to the matching below.
        if (memberType is not null && parameters.Length > 0 && parameters[0].Member is MethodInfo { IsGenericMethodDefinition: true } genericMethod
            && MethodDataSourceAttribute.GetDeclaredRowType(memberType, out var spreadsReferenceArray, out var wrapperRemoved) is { } declaredRowType
            && DeclaredRowInference.IsReshapedByRowReader(ReflectionTypeModel.Instance,
                new DeclaredRowInference.DeclaredRow<Type>(declaredRowType, wrapperRemoved, spreadsReferenceArray)))
        {
            var methodTypeParameters = genericMethod.GetGenericArguments();
            var shared = DeclaredRowInference.Infer(ReflectionTypeModel.Instance, ReflectionGenericTypeResolver.DescribeDataParameters(parameters),
                new DeclaredRowInference.DeclaredRow<Type>(declaredRowType, wrapperRemoved, spreadsReferenceArray), methodTypeParameters,
                type => type == typeof(object) || ContainsMethodTypeParameter(type, genericMethod));
            if (DeclaredRowInference.IsComplete(shared) && shared!.Length == genericParameterCount)
            {
                return shared!;
            }
        }

        // Normalize the same asynchronous and sequence wrappers as runtime row reading before
        // supplementing explicit method types. Retain the bounded outer/inner Func unwrapping.
        if (memberType is null || MethodDataSourceAttribute.GetDeclaredRowType(memberType) is not { } rowType
            || GetTupleElementTypes(rowType) is not { } tupleElements)
        {
            return null;
        }

        var typeArguments = new Type?[genericParameterCount];
        var receivesWholeTuple = parameters.Length > 0
            && ((GetTupleElementTypes(parameters[0].ParameterType) is not null
                    && parameters.Skip(1).All(parameter => parameter.IsOptional
                        || parameter.IsDefined(typeof(ParamArrayAttribute), false)
                        || IsParamCollection(parameter)
                        || (parameter == parameters[^1] && IsSingleDimensionalZeroBasedArray(parameter.ParameterType)))
                    && (parameters.Length == 1 || TupleHelper.MatchesOpenTuple(parameters[0].ParameterType, rowType)))
                || (parameters.Length == 1 && parameters[0].ParameterType.IsGenericParameter && !rowType.IsValueType));
        if (parameters.Length == 1 && GetTupleElementTypes(parameters[0].ParameterType) is not null)
        {
            // Explicit method types supplement, rather than replace, declared-row inference.
            // Reconstruct sole tuples using the same policy as generated discovery and runtime
            // inference; optional/params tails retain strict whole-tuple mapping below.
            var bindings = new Dictionary<Type, Type>();
            if (!SoleTupleInference.TryInfer(parameters[0].ParameterType, rowType, bindings)) return null;
            foreach (var binding in bindings)
                if (binding.Key.IsGenericParameter && binding.Key.DeclaringMethod is not null)
                    typeArguments[binding.Key.GenericParameterPosition] = binding.Value;
        }
        else if (receivesWholeTuple)
        {
            MapGenericParameters(parameters[0].ParameterType, rowType, typeArguments);
        }
        else
        {
            for (var i = 0; i < parameters.Length && i < tupleElements.Length; i++)
                MapGenericParameters(parameters[i].ParameterType, tupleElements[i], typeArguments);
        }

        foreach (var typeArgument in typeArguments)
        {
            if (typeArgument is null)
            {
                return null;
            }
        }

        return typeArguments!;
    }

    /// <summary>
    /// Whether <paramref name="dataSource"/> is a [MethodDataSource] naming a member of the generic test class
    /// itself (no class given), which can only be read on a closed instantiation of it (#7208).
    /// </summary>
    private static bool ReadsMemberOfOpenClass(IDataSourceAttribute dataSource) =>
        dataSource is MethodDataSourceAttribute { ClassProvidingDataSource: null };

    /// <summary>
    /// The class type arguments that the declared row type of a class-level [MethodDataSource] member of the
    /// generic class itself infers, by matching the row's elements against a public constructor's parameters:
    /// <c>IEnumerable&lt;string&gt; Rows()</c> on <c>C&lt;T&gt;(T value)</c> infers <c>string</c>. The member is
    /// the one invocation reads, so overloads resolve by the attribute's <c>Arguments</c>. It may return its rows
    /// directly, through <c>Task</c> or <c>ValueTask</c>, as a sequence of rows or <c>Func</c>s of rows, or as a
    /// single row. The rows are matched against the constructor that instance creation binds them to (see
    /// <see cref="CreateInstanceFactory"/>), so a constructor the instance is never built with cannot change or
    /// veto the types. A constructor marked <c>[TestConstructor]</c> is the one the rows are for. Otherwise, only
    /// when instance creation uses a parameterless constructor, which ignores the rows, is the first public
    /// constructor that infers the types used. A tuple row fills a constructor's single tuple parameter whole.
    /// Null when a type argument stays unknown, such as
    /// for rows declared as <c>object</c>, <c>object[]</c> or with the class's own type parameters.
    /// <paramref name="constructor"/> receives the constructor of the generic type definition that inferred the
    /// types, whose parameters the rows are read against.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Reflection mode requires dynamic access to data source members")]
    private static Type[]? InferClassTypeArgumentsFromOwnMemberRowType(Type genericTypeDefinition, MethodDataSourceAttribute methodDataSource, out ConstructorInfo? constructor)
    {
        constructor = null;
        Type? memberType;
        try
        {
            memberType = methodDataSource.GetDeclaredMemberType(genericTypeDefinition);
        }
        catch (AmbiguousMatchException)
        {
            // Leave the invalid source to invocation instead of failing discovery for the assembly.
            return null;
        }

        if (memberType is null
            || MethodDataSourceAttribute.GetDeclaredRowType(memberType, out var spreadsReferenceArray, out var wrapperRemoved) is not { } rowType)
        {
            return null;
        }

        var typeParameters = genericTypeDefinition.GetGenericArguments();
        var constructors = ReflectionGenericTypeResolver.GetRowConstructors(genericTypeDefinition);

        // The rows bind to the constructor the shared rule selects (DeclaredRowInference, #7365, #7597): a [TestConstructor],
        // else the first public constructor the declared row fits. A tuple row fills a single tuple parameter whole, as
        // DataSourceHelpers.ToObjectArrayWithTypes passes it, and otherwise spreads one element per parameter; a reference
        // array in a TestDataRow spreads into its elements. A declared object element, or one naming the class's own type
        // parameters, says nothing about its run-time type, so it neither infers nor rules out a type.
        var result = DeclaredRowInference.Select(ReflectionTypeModel.Instance, constructors.Shapes,
            new DeclaredRowInference.DeclaredRow<Type>(rowType, wrapperRemoved, spreadsReferenceArray), typeParameters, IsUnknownDeclaredType);

        if (result.ConstructorIndex < 0)
        {
            return null;
        }

        constructor = constructors.Infos[result.ConstructorIndex];
        if (!result.IsComplete)
        {
            return null;
        }

        var typeArguments = (Type[]) result.TypeArguments!;
        foreach (var typeArgument in typeArguments)
        {
            // A type generated code in the test assembly cannot name closes no instantiation, as the generator's
            // IsNameableFromTestAssembly rule (#7543).
            if (typeArgument == typeof(object) || typeArgument.ContainsGenericParameters
                || !IsNameableFromTestAssembly(typeArgument, genericTypeDefinition.Assembly))
            {
                return null;
            }
        }

        return typeArguments;
    }

    internal static bool IsNameableFromTestAssembly(Type type, Assembly testAssembly)
    {
        if (type.HasElementType)
        {
            return IsNameableFromTestAssembly(type.GetElementType()!, testAssembly);
        }

        if (type.IsGenericType)
        {
            foreach (var argument in type.GetGenericArguments())
            {
                if (!IsNameableFromTestAssembly(argument, testAssembly))
                {
                    return false;
                }
            }
        }

        // Internal types count when generated code in the test assembly may use them: the same assembly or a friend
        // that InternalsVisibleTo names, as the generator's IsSymbolAccessibleWithin decides (#7904 review).
        for (var current = type; current is not null; current = current.IsNested ? current.DeclaringType : null)
        {
            var seesInternals = FriendAssemblyAccess.GrantsInternalsTo(current.Assembly, testAssembly);
            var accessible = current.IsNested
                ? current.IsNestedPublic || seesInternals && (current.IsNestedAssembly || current.IsNestedFamORAssem)
                : current.IsPublic || seesInternals;
            if (!accessible)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The parameters of <paramref name="openConstructor"/> on the closed <paramref name="closedType"/>, as the
    /// members an own-class data source generates. Reading the member's rows against them unwraps a tuple row
    /// into one value per constructor parameter, as reading the rows for an instance does (#7208).
    /// </summary>
    private static ParameterMetadata[] GetClosedConstructorParameters(Type closedType, ConstructorInfo openConstructor)
    {
        foreach (var closedConstructor in closedType.GetConstructors())
        {
            if (closedConstructor.MetadataToken != openConstructor.MetadataToken)
            {
                continue;
            }

            var parameters = closedConstructor.GetParameters();
            var result = new ParameterMetadata[parameters.Length];
            for (var i = 0; i < parameters.Length; i++)
            {
                result[i] = new ParameterMetadata(parameters[i].ParameterType)
                {
                    Name = parameters[i].Name ?? $"param{i}",
                    TypeInfo = new ConcreteType(parameters[i].ParameterType),
                    ReflectionInfo = parameters[i]
                };
            }

            return result;
        }

        return [];
    }

    /// <summary>Mirrors the generator's <c>ProcessTypeForGenerics</c>.</summary>
    // Type arguments bound from an exact position (an array element or a non-tuple type argument) in a binding
    // array; a bare value never widens them, as in the shared unifier and the generator (#7883 review).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type?[], bool[]> ExactTypeArguments = new();

    private static void MapGenericParameters(Type parameterType, Type actualType, Type?[] typeArguments, bool exact = false)
    {
        if (parameterType.IsGenericParameter)
        {
            if (parameterType.DeclaringMethod is not null)
            {
                var position = parameterType.GenericParameterPosition;
                var exactPositions = ExactTypeArguments.GetValue(typeArguments, static array => new bool[array.Length]);
                // A repeated bare type parameter keeps the candidate the other converts to, as the generator's
                // ProcessTypeForGenerics does (#7481); an exact binding stays; otherwise the last column wins.
                if (exact)
                {
                    exactPositions[position] = true;
                    typeArguments[position] = actualType;
                }
                else if (!(typeArguments[position] is { } existing && existing != actualType
                           && (exactPositions[position] || ReflectionTypeModel.Instance.HasImplicitConversion(actualType, existing))))
                {
                    typeArguments[position] = actualType;
                }
            }

            return;
        }

        // Ordinary spread columns retain last-column inference through nullable values and arrays.
        if (Nullable.GetUnderlyingType(parameterType) is { } nullableParameter
            && actualType.IsValueType && Nullable.GetUnderlyingType(actualType) is null)
        {
            MapGenericParameters(nullableParameter, actualType, typeArguments, exact);
            return;
        }
        if (parameterType.IsArray && actualType.IsArray && parameterType.GetArrayRank() == actualType.GetArrayRank())
        {
            MapGenericParameters(parameterType.GetElementType()!, actualType.GetElementType()!, typeArguments, exact: true);
            return;
        }

        if (parameterType.IsGenericType
            && actualType.IsGenericType
            && parameterType.GetGenericTypeDefinition() == actualType.GetGenericTypeDefinition())
        {
            var elementExact = !TupleHelper.IsTupleType(parameterType) || exact;
            var parameterArguments = parameterType.GetGenericArguments();
            var actualArguments = actualType.GetGenericArguments();
            for (var i = 0; i < parameterArguments.Length && i < actualArguments.Length; i++)
            {
                MapGenericParameters(parameterArguments[i], actualArguments[i], typeArguments, elementExact);
            }
        }
    }

    /// <summary>
    /// Returns the logical element types of a <see cref="ValueTuple"/> or <see cref="Tuple"/> type, or null for any
    /// other type. Both nest elements past the seventh in a <c>TRest</c> tuple of their own kind.
    /// </summary>
    private static Type[]? GetTupleElementTypes(Type type)
    {
        if (GetValueTupleElementTypes(type) is { } valueTupleElements)
        {
            return valueTupleElements;
        }

        if (!type.IsGenericType || type.Namespace != "System" || !type.Name.StartsWith("Tuple`", StringComparison.Ordinal))
        {
            return null;
        }

        var arguments = type.GetGenericArguments();
        if (arguments.Length < 8)
        {
            return arguments;
        }

        if (GetTupleElementTypes(arguments[7]) is not { } rest)
        {
            return null;
        }

        var elements = new Type[7 + rest.Length];
        Array.Copy(arguments, elements, 7);
        Array.Copy(rest, 0, elements, 7, rest.Length);
        return elements;
    }

    /// <summary>
    /// Returns the logical element types of a <see cref="ValueTuple"/> type, or null for any other type.
    /// The runtime nests elements past the seventh in a <c>TRest</c> tuple, so <c>(int, ..., int)</c> with
    /// eight elements is <c>ValueTuple&lt;int, ..., int, ValueTuple&lt;int&gt;&gt;</c>. This flattens that
    /// nesting, as Roslyn's <c>TupleElements</c> does for the generator.
    /// </summary>
    private static Type[]? GetValueTupleElementTypes(Type type)
    {
        if (!type.IsGenericType || type.Namespace != "System" || !type.Name.StartsWith("ValueTuple`", StringComparison.Ordinal))
        {
            return null;
        }

        var arguments = type.GetGenericArguments();
        if (arguments.Length < 8)
        {
            return arguments;
        }

        if (GetValueTupleElementTypes(arguments[7]) is not { } rest)
        {
            return null;
        }

        var elements = new Type[7 + rest.Length];
        Array.Copy(arguments, elements, 7);
        Array.Copy(rest, 0, elements, 7, rest.Length);
        return elements;
    }

    /// <summary>
    /// Mirrors the generator's <c>InferTypesFromTypeInferringAttributes</c>: a parameter typed by a method type
    /// parameter that carries an attribute implementing <c>IInfersType&lt;T&gt;</c> infers that type parameter.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Reflection mode requires dynamic access; attribute interfaces are only read, not invoked")]
    private static Type[]? InferTypesFromTypeInferringAttributes(ParameterInfo[] parameters, int genericParameterCount)
    {
        Type[]? typeArguments = null;

        foreach (var parameter in parameters)
        {
            var parameterType = parameter.ParameterType;
            if (!parameterType.IsGenericParameter || parameterType.DeclaringMethod is null)
            {
                continue;
            }

            foreach (var attribute in parameter.GetCustomAttributes(inherit: false))
            {
                Type? inferred = null;
                foreach (var implemented in attribute.GetType().GetInterfaces())
                {
                    if (implemented.IsGenericType && implemented.GetGenericTypeDefinition() == typeof(TUnit.Core.Interfaces.IInfersType<>))
                    {
                        inferred = implemented.GetGenericArguments()[0];
                        break;
                    }
                }

                if (inferred is not null)
                {
                    typeArguments ??= new Type[genericParameterCount];
                    typeArguments[parameterType.GenericParameterPosition] = inferred;
                    break;
                }
            }
        }

        if (typeArguments is null)
        {
            return null;
        }

        foreach (var typeArgument in typeArguments)
        {
            if (typeArgument is null)
            {
                return null;
            }
        }

        return typeArguments;
    }

    private static Type[]? InferMethodTypeArguments(object?[] values, ParameterInfo[] parameters, int genericParameterCount)
    {
        // Row values bind to the data parameters only; the engine supplies any CancellationToken, wherever it is
        // declared. The source generator skips tokens the same way when it infers from [Arguments] rows.
        if (Array.Exists(parameters, static parameter => parameter.ParameterType == typeof(CancellationToken)))
        {
            parameters = Array.FindAll(parameters, static parameter => parameter.ParameterType != typeof(CancellationToken));
        }

        var typeArguments = new Type[genericParameterCount];
        var count = Math.Min(values.Length, parameters.Length);

        var hasNullValue = false;
        for (var i = 0; i < count; i++)
        {
            var parameterType = parameters[i].ParameterType;
            if (!parameterType.IsGenericParameter || parameterType.DeclaringMethod is null)
            {
                continue;
            }

            if (values[i] is { } value)
            {
                typeArguments[parameterType.GenericParameterPosition] = GetArgumentInferenceType(value);
            }
            else
            {
                hasNullValue = true;
            }
        }

        // A null value, typed or not, is an element of the params object?[] argument, which Roslyn types
        // as object, so the generator infers object for it ([Arguments((string?)null)] runs as Test<object>(null)).
        // As in the generator, a non-null value for the same type parameter wins ([Arguments("a", null)] runs as
        // Test<string>), unless it infers a value type, which cannot hold the null (#7155).
        if (hasNullValue)
        {
            for (var i = 0; i < count; i++)
            {
                var parameterType = parameters[i].ParameterType;
                if (values[i] is null
                    && parameterType is { IsGenericParameter: true, DeclaringMethod: not null }
                    && (typeArguments[parameterType.GenericParameterPosition] is not { } inferredType
                        || TestGenericTypeResolver.CannotHoldNull(inferredType)))
                {
                    typeArguments[parameterType.GenericParameterPosition] = typeof(object);
                }
            }
        }

        foreach (var typeArgument in typeArguments)
        {
            if (typeArgument is null)
            {
                return null;
            }
        }

        return typeArguments;
    }

    /// <summary>
    /// The type an [Arguments] value contributes to generic type inference. A <see cref="Type"/> value is a
    /// private RuntimeType instance, but the attribute argument is typed <see cref="Type"/>, which is what the
    /// source generator infers.
    /// </summary>
    internal static Type GetArgumentInferenceType(object value) => value is Type ? typeof(Type) : value is TupleArgument tuple ? tuple.TupleType : value.GetType();

    private sealed class TypeArrayComparer : IEqualityComparer<Type[]>
    {
        public static readonly TypeArrayComparer Instance = new();

        public bool Equals(Type[]? x, Type[]? y)
        {
            if (ReferenceEquals(x, y))
            {
                return true;
            }

            if (x is null || y is null || x.Length != y.Length)
            {
                return false;
            }

            for (var i = 0; i < x.Length; i++)
            {
                if (x[i] != y[i])
                {
                    return false;
                }
            }

            return true;
        }

        public int GetHashCode(Type[] obj)
        {
            var hash = 17;
            foreach (var type in obj)
            {
                hash = unchecked(hash * 31 + type.GetHashCode());
            }

            return hash;
        }
    }

    /// <summary>
    /// Creates a failed test metadata for method-level generic resolution errors.
    /// </summary>
    private static TestMetadata CreateFailedMethodGenericMetadata(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties)]
        Type type,
        MethodInfo method,
        string errorMessage)
    {
        var testName = $"[GENERIC METHOD RESOLUTION FAILED] {type.FullName}.{method.Name}";
        var displayName = $"{testName} - {errorMessage}";
        var exception = new InvalidOperationException(errorMessage);

        return new FailedTestMetadata(exception, displayName)
        {
            TestName = testName,
            TestClassType = type,
            TestMethodName = method.Name,
            FilePath = ExtractFilePath(method) ?? "Unknown",
            LineNumber = ExtractLineNumber(method) ?? 0,
            MethodMetadata = ReflectionMetadataBuilder.CreateMethodMetadata(type, method),
            AttributeFactory = () => GetFailedTestAttributes(method),
            DataSources = [],
            ClassDataSources = [],
            PropertyDataSources = []
        };
    }

    /// <summary>
    /// Attributes for a test whose discovery failed. Such a test has no producing data row, so the
    /// row-scoped data sources (such as <see cref="ArgumentsAttribute"/>) are dropped, the same way
    /// <c>TestBuilder.ScopeRowAttributesToTest</c> drops the rows that did not produce a test.
    /// Otherwise every row's Skip, DisplayName and Categories would be applied to the failed test (#7076).
    /// </summary>
    private static Attribute[] GetFailedTestAttributes(MethodInfo method)
        => TestBuilder.ScopeRowAttributesToTest(
            ReflectionAttributeExtractor.GetAllAttributes(method.ReflectedType ?? method.DeclaringType!, method),
            null, null);

    private static string? ExtractFilePath(MethodInfo method)
    {
        return method.GetCustomAttribute<TestAttribute>()?.File;
    }

    private static int? ExtractLineNumber(MethodInfo method)
    {
        return method.GetCustomAttribute<TestAttribute>()?.Line;
    }

    private static TestMetadata CreateFailedTestMetadataForAssembly(Assembly assembly, Exception ex)
    {
        var testName = $"[ASSEMBLY SCAN FAILED] {assembly.GetName().Name}";
        var testClass = typeof(ReflectionTestDataCollector);
        var displayName = $"{testName} - {ex.Message}";

        // Create a special metadata that will yield a failed data combination
        return new FailedTestMetadata(ex, displayName)
        {
            TestName = testName,
            TestClassType = testClass,
            TestMethodName = "AssemblyScanFailed",
            FilePath = "Unknown",
            LineNumber = 0,
            MethodMetadata = CreateDummyMethodMetadata(testClass,
                "AssemblyScanFailed"),
            AttributeFactory = static () =>
            [
            ],
            DataSources =
            [
            ],
            ClassDataSources =
            [
            ],
            PropertyDataSources =
            [
            ]
        };
    }

    private static TestMetadata CreateFailedTestMetadata(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties)]
        Type type,
        MethodInfo method,
        Exception ex)
    {
        var testName = $"[DISCOVERY FAILED] {type.FullName}.{method.Name}";
        var displayName = $"{testName} - {ex.Message}";

        // Create a special metadata that will yield a failed data combination
        return new FailedTestMetadata(ex, displayName)
        {
            TestName = testName,
            TestClassType = type,
            TestMethodName = method.Name,
            FilePath = ExtractFilePath(method) ?? "Unknown",
            LineNumber = ExtractLineNumber(method) ?? 0,
            MethodMetadata = ReflectionMetadataBuilder.CreateMethodMetadata(type, method),
            AttributeFactory = () => GetFailedTestAttributes(method),
            // An open generic class's test is built only to report its exception. Its single row raises the
            // exception, so the engine reports it instead of failing to infer the class's type arguments.
            DataSources = type.ContainsGenericParameters
                ? [new DiscoveryFailureDataSource(ex)]
                : [],
            ClassDataSources =
            [
            ],
            PropertyDataSources =
            [
            ]
        };
    }


    private static MethodMetadata CreateDummyMethodMetadata(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties)]
        Type type,
        string methodName)
    {
        return new MethodMetadata
        {
            Name = methodName,
            Type = type,
            Class = new ClassMetadata
            {
                Name = TypeNameFormatter.GetNameWithoutGenericArity(type),
                Type = type,
                TypeInfo = new ConcreteType(type),
                Namespace = type.Namespace ?? string.Empty,
                Assembly = new AssemblyMetadata
                {
                    Name = type.Assembly.GetName().Name ?? "Unknown"
                },
                Parameters =
                [
                ],
                Properties =
                [
                ],
                Parent = null
            },
            Parameters =
            [
            ],
            GenericTypeCount = 0,
            ReturnTypeInfo = new ConcreteType(typeof(void)),
            ReturnType = typeof(void),
            TypeInfo = new ConcreteType(type)
        };
    }

    /// <summary>
    /// A data source whose single row raises a discovery failure, so a failed test of an open generic class
    /// reports that failure rather than the type arguments the engine cannot infer for it.
    /// </summary>
    private sealed class DiscoveryFailureDataSource(Exception exception) : IDataSourceAttribute
    {
        public bool SkipIfEmpty { get; set; }

        public bool DeferEnumeration { get; set; }

        public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata dataGeneratorMetadata)
        {
            await Task.CompletedTask.ConfigureAwait(false);
            yield return () => Task.FromException<object?[]?>(exception);
        }
    }

    private sealed class FailedTestMetadata : TestMetadata
    {
        private readonly Exception _exception;
        private readonly string _displayName;

        public FailedTestMetadata(Exception exception, string displayName)
        {
            _exception = exception;
            _displayName = displayName;
        }

        public override Func<ExecutableTestCreationContext, TestMetadata, AbstractExecutableTest> CreateExecutableTestFactory
        {
            get => (context, metadata) => new FailedExecutableTest(_exception)
            {
                TestId = context.TestId,
                Metadata = metadata,
                Arguments = context.Arguments,
                ClassArguments = context.ClassArguments,
                Context = context.Context
            };
        }
    }


    /// <summary>
    /// Creates a reflection-based instance factory with proper AOT attribution
    /// </summary>
    private static Func<object?[], object> CreateReflectionInstanceFactory(ConstructorInfo ctor)
    {
        var isPrepared = false;
        var parameters = ctor.GetParameters();
        var lastParameter = parameters.LastOrDefault();
        var trailingElementType = lastParameter != null
            && (lastParameter.ParameterType is { IsArray: true } arrayType && arrayType.GetArrayRank() == 1
                || IsParamCollection(lastParameter))
            ? GetTrailingElementType(lastParameter)
            : null;
        var regularParameterCount = parameters.Length - (trailingElementType != null ? 1 : 0);

        return args =>
        {
            try
            {
                // Pre-JIT on first actual invocation for better performance
                if (!isPrepared)
                {
                    RuntimeHelpers.PrepareMethod(ctor.MethodHandle);
                    isPrepared = true;
                }

                // Cast arguments to the expected parameter types
                var castedArgs = new object?[parameters.Length];

                for (var i = 0; i < regularParameterCount && i < args.Length; i++)
                {
                    var paramType = parameters[i].ParameterType;
                    var arg = args[i];

                    if (arg == null)
                    {
                        castedArgs[i] = null;
                        continue;
                    }

                    var argType = arg.GetType();

                    // If the argument is already assignable to the parameter type, use it directly
                    // This handles delegates and other non-convertible types
                    if (paramType.IsAssignableFrom(argType))
                    {
                        castedArgs[i] = arg;
                    }
                    // Special handling for covariant interfaces like IEnumerable<T>
                    else if (IsCovariantCompatible(paramType, argType))
                    {
                        castedArgs[i] = arg;
                    }
                    else
                    {
                        // Otherwise use CastHelper for conversions
                        castedArgs[i] = CastHelper.Cast(paramType, arg);
                    }
                }

                // A class row may omit optional parameters; they keep their declared defaults, as the generated
                // factory and the method invokers supply them (#7883 review).
                for (var i = args.Length; i < regularParameterCount; i++)
                {
                    if (parameters[i].IsOptional)
                    {
                        castedArgs[i] = Type.Missing;
                    }
                }

                if (trailingElementType != null)
                {
                    var trailingCount = Math.Max(0, args.Length - regularParameterCount);
                    if (trailingCount == 0
                        && lastParameter!.HasDefaultValue
                        && !lastParameter.IsDefined(typeof(ParamArrayAttribute), false)
                        && !IsParamCollection(lastParameter))
                    {
                        // Omitted optional arrays retain their declared default; params arrays stay empty.
                        castedArgs[regularParameterCount] = Type.Missing;
                    }
                    else if (trailingCount == 1)
                    {
                        // Preserve explicit arrays and null, matching the generated row binder.
                        var value = args[regularParameterCount];
                        if (value == null || lastParameter!.ParameterType.IsInstanceOfType(value))
                        {
                            castedArgs[regularParameterCount] = value;
                        }
                        else if (!trailingElementType.IsInstanceOfType(value) && value is Array { Rank: 1 } source)
                        {
                            var array = Array.CreateInstance(trailingElementType, source.Length);
                            for (var i = 0; i < source.Length; i++)
                            {
                                array.SetValue(CastHelper.CastArrayElement(trailingElementType, source.GetValue(source.GetLowerBound(0) + i)), i);
                            }
                            castedArgs[regularParameterCount] = array;
                        }
                        else if (!trailingElementType.IsInstanceOfType(value)
                            && CastHelper.TryConvertTrailingArray(lastParameter!.ParameterType, value, out var converted))
                        {
                            castedArgs[regularParameterCount] = converted;
                        }
                        else
                        {
                            var array = Array.CreateInstance(trailingElementType, 1);
                            array.SetValue(CastHelper.Cast(trailingElementType, value), 0);
                            castedArgs[regularParameterCount] = array;
                        }
                    }
                    else
                    {
                        var array = Array.CreateInstance(trailingElementType, trailingCount);
                        for (var i = 0; i < trailingCount; i++)
                        {
                            array.SetValue(CastHelper.Cast(trailingElementType, args[regularParameterCount + i]), i);
                        }
                        castedArgs[regularParameterCount] = array;
                    }
                }

                return ctor.Invoke(castedArgs) ?? throw new InvalidOperationException("Failed to create instance");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Failed to create instance of {ctor.DeclaringType?.Name}", ex);
            }
        };
    }

    /// <summary>
    /// Infers generic type mappings from parameter and argument types
    /// </summary>
    private static void InferGenericTypeMapping(Type paramType, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)] Type argType, Dictionary<Type, Type> typeMapping, bool isTopLevel = false, bool tupleElement = false)
    {
        // Tuple reconstruction uses the same strict candidate selection as discovery. Ordinary
        // parameters retain the existing nested/params-array inference policy below.
        if (tupleElement)
        {
            if (!SoleTupleInference.TryInfer(paramType, argType, typeMapping))
            {
                throw new GenericTypeResolutionException(
                    $"Type mismatch: Cannot use argument of type '{argType.Name}' for parameter of type '{paramType.Name}'");
            }
            return;
        }

        // Match discovery inference when a nullable tuple element has been boxed as its value.
        if (Nullable.GetUnderlyingType(paramType) is { } underlyingParameter
            && argType.IsValueType && Nullable.GetUnderlyingType(argType) is null)
        {
            InferGenericTypeMapping(underlyingParameter, argType, typeMapping, isTopLevel, tupleElement);
            return;
        }

        // Direct generic parameter
        if (paramType.IsGenericParameter)
        {
            if (isTopLevel)
            {
                // A repeated type parameter takes the type of its last non-null declared argument,
                // which is what TestGenericTypeResolver and source-generated mode infer. Keeping
                // the first (or most specific) type here made the invoker use a different type
                // argument from the one the test was named with.
                typeMapping[paramType] = argType;
            }
            else if (!typeMapping.TryGetValue(paramType, out var existingType) || existingType.IsAssignableFrom(argType))
            {
                // Nested inference (e.g. the element type of a params T[]) must not replace a more
                // specific type already inferred from a leading T argument.
                typeMapping[paramType] = argType;
            }
            return;
        }

        // Generic types (e.g., IEnumerable<T>, Func<T1,T2>, etc.)
        if (paramType.IsGenericType && argType.IsGenericType)
        {
            var paramGenDef = paramType.GetGenericTypeDefinition();

            // Check if argument type directly matches or implements the parameter generic type
            if (argType.GetGenericTypeDefinition() == paramGenDef)
            {
                var paramGenArgs = paramType.GetGenericArguments();
                var argGenArgs = argType.GetGenericArguments();

                for (var i = 0; i < paramGenArgs.Length && i < argGenArgs.Length; i++)
                {
                    InferGenericTypeMapping(paramGenArgs[i], argGenArgs[i], typeMapping);
                }
            }
            else
            {
                foreach (var iface in AssemblyReferenceCache.GetInterfaces(argType))
                {
                    if (iface.IsGenericType && iface.GetGenericTypeDefinition() == paramGenDef)
                    {
                        var paramGenArgs = paramType.GetGenericArguments();
                        var ifaceGenArgs = iface.GetGenericArguments();

                        for (var i = 0; i < paramGenArgs.Length && i < ifaceGenArgs.Length; i++)
                        {
                            InferGenericTypeMapping(paramGenArgs[i], ifaceGenArgs[i], typeMapping);
                        }
                        break;
                    }
                }
            }
        }
        else if (paramType.IsGenericType && !argType.IsGenericType)
        {
            // Handle non-generic types that implement generic interfaces
            var paramGenDef = paramType.GetGenericTypeDefinition();

            foreach (var iface in AssemblyReferenceCache.GetInterfaces(argType))
            {
                if (iface.IsGenericType && iface.GetGenericTypeDefinition() == paramGenDef)
                {
                    var paramGenArgs = paramType.GetGenericArguments();
                    var ifaceGenArgs = iface.GetGenericArguments();

                    for (var i = 0; i < paramGenArgs.Length && i < ifaceGenArgs.Length; i++)
                    {
                        InferGenericTypeMapping(paramGenArgs[i], ifaceGenArgs[i], typeMapping);
                    }
                    break;
                }
            }
        }

        // Array types
        if (paramType.IsArray && argType.IsArray)
        {
            InferGenericTypeMapping(paramType.GetElementType()!, argType.GetElementType()!, typeMapping);
        }
    }

    /// <summary>
    /// Checks if the argument type is compatible with the parameter type through covariance
    /// </summary>
    // Mirrors the source generator's GetTrailingElementType: the element type for a trailing
    // collecting parameter — a plain array, or a C# 13 params collection whose target is an
    // array-assignable generic interface (a generated T[] satisfies the parameter).
    private static Type? GetTrailingElementType(ParameterInfo parameter)
    {
        var type = parameter.ParameterType;

        if (type.IsArray)
        {
            return type.GetElementType();
        }

        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            if (definition == typeof(IEnumerable<>)
                || definition == typeof(ICollection<>)
                || definition == typeof(IList<>)
                || definition == typeof(IReadOnlyCollection<>)
                || definition == typeof(IReadOnlyList<>))
            {
                return type.GetGenericArguments()[0];
            }
        }

        return null;
    }

    // C# 13 params collections are marked with ParamCollectionAttribute rather than
    // ParamArrayAttribute. Match by name so it works across target frameworks that predate the type.
    private static bool IsParamCollection(ParameterInfo parameter)
        => parameter.GetCustomAttributesData()
            .Any(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.ParamCollectionAttribute");

    // Source-generated invokers omit trailing arguments a row leaves out, so the compiler applies
    // the declared defaults. Mirror that for MethodBase.Invoke: Type.Missing makes the runtime use
    // a parameter's default value, where a null slot would bind default(T) instead. A required parameter the row
    // leaves out, such as in the fallback row of an empty data source, fails as the generated invoker's argument count
    // check does, instead of binding null or default(T) (#7442).
    private static void FillOmittedOptionalArguments(ParameterInfo[] parameters, object?[] castedArgs, int suppliedCount, int endExclusive)
    {
        for (var i = suppliedCount; i < endExclusive; i++)
        {
            if (parameters[i].HasDefaultValue)
            {
                castedArgs[i] = Type.Missing;
            }
            else if (!parameters[i].IsOptional && parameters[i].ParameterType != typeof(CancellationToken))
            {
                throw MissingRequiredArgument(parameters[i]);
            }
        }
    }

    private static ArgumentException MissingRequiredArgument(ParameterInfo parameter)
        => new($"Expected a value for required parameter '{parameter.Name}' of {parameter.Member.Name}, but the data row has none. If its data source returned no rows, set SkipIfEmpty = true to skip the test instead.");

    private static bool IsCovariantCompatible(Type paramType, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)] Type argType)
    {
        // Only check for generic interface covariance
        if (!paramType.IsInterface || !paramType.IsGenericType)
        {
            return false;
        }

        var paramGenericDef = paramType.GetGenericTypeDefinition();

        if (Array.IndexOf(CovariantInterfaces, paramGenericDef) < 0)
        {
            return false;
        }

        // Check the argument type's interfaces, plus the argument type itself when it's an interface,
        // without allocating a combined array (the old Concat([argType]).ToArray() per call).
        var argInterfaces = AssemblyReferenceCache.GetInterfaces(argType);
        foreach (var iface in argInterfaces)
        {
            if (MatchesCovariantInterface(paramType, paramGenericDef, iface, out var compatible))
            {
                return compatible;
            }
        }

        if (argType.IsInterface && MatchesCovariantInterface(paramType, paramGenericDef, argType, out var argCompatible))
        {
            return argCompatible;
        }

        return false;
    }

    /// <summary>
    /// Known covariant generic interface definitions. Hoisted to avoid allocating the array per
    /// <see cref="IsCovariantCompatible"/> call.
    /// </summary>
    private static readonly Type[] CovariantInterfaces =
    [
        typeof(IEnumerable<>),
        typeof(IReadOnlyList<>),
        typeof(IReadOnlyCollection<>),
        typeof(IEnumerator<>)
    ];

    private static bool MatchesCovariantInterface(Type paramType, Type paramGenericDef, Type iface, out bool compatible)
    {
        if (iface.IsGenericType && iface.GetGenericTypeDefinition() == paramGenericDef)
        {
            var paramElementType = paramType.GetGenericArguments()[0];
            var argElementType = iface.GetGenericArguments()[0];

            // For covariance to work, the parameter element type must be assignable from the argument element type
            // This allows IEnumerable<int> to be passed where IEnumerable<object> is expected
            compatible = paramElementType.IsAssignableFrom(argElementType);
            return true;
        }

        compatible = false;
        return false;
    }

    private static bool ReceivesNullArgument(Type genericParameter, ParameterInfo[] methodParams,
        object?[] args, Type[]? flattenedTupleTypes, int tupleOffset)
    {
        var parameterCount = flattenedTupleTypes?.Length ?? methodParams.Length;
        for (var j = 0; j < parameterCount && j + tupleOffset < args.Length; j++)
        {
            var parameterType = flattenedTupleTypes?[j] ?? methodParams[j].ParameterType;
            if (args[j + tupleOffset] is null && parameterType == genericParameter)
            {
                return true;
            }
        }

        return false;
    }

    private static readonly ConcurrentDictionary<Type, (ConstructorInfo Constructor, Type[] Arguments)> TupleConstructors = new();

    // Retained tuple boxes must survive setup, but must not escape through object/interface
    // assignability fast paths at invocation. Tuple targets still use the recursive binder.
    private static object? MaterializeNonTupleArgument(Type parameterType, object? value)
        => value is TupleArgument retained && !TupleHelper.IsTupleType(parameterType)
            ? retained.Materialize()
            : value;

    // Generic inference closes (T, object) to (int, object), but a preserved (int, string)
    // row is still boxed as its original invariant ValueTuple type. Rebind only incompatible
    // tuples; compatible rows must retain their original identity.
    private static object? CastInvocationArgument(Type parameterType, object? value)
    {
        value = MaterializeNonTupleArgument(parameterType, value);

        var targetType = Nullable.GetUnderlyingType(parameterType) ?? parameterType;
        if (value == null || targetType.IsInstanceOfType(value))
        {
            return value;
        }

        if (GetTupleElementTypes(targetType) is { } targetElements
            && DataSourceHelpers.IsTuple(value)
            && DataSourceHelpers.UnwrapTupleAot(value) is { } elements
            && targetElements.Length == elements.Length)
        {
            var index = 0;
            return ConstructInvocationTuple(targetType, elements, ref index);
        }

        return CastHelper.Cast(parameterType, value);
    }

    private static object ConstructInvocationTuple(Type tupleType, object?[] elements, ref int index)
    {
        var shape = TupleConstructors.GetOrAdd(tupleType, static type =>
        {
            var arguments = type.GetGenericArguments();
            return (type.GetConstructor(arguments)!, arguments);
        });
        var arguments = new object?[shape.Arguments.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            // Both Tuple and ValueTuple store elements beyond seven in a nested Rest tuple.
            arguments[i] = i == 7
                ? ConstructInvocationTuple(shape.Arguments[i], elements, ref index)
                : CastInvocationArgument(shape.Arguments[i], elements[index++]);
        }

        return shape.Constructor.Invoke(arguments);
    }

    private static ParameterInfo? GetSingleDataParameter(ParameterInfo[]? parameters)
    {
        ParameterInfo? dataParameter = null;
        if (parameters is null)
        {
            return null;
        }

        foreach (var parameter in parameters)
        {
            if (parameter.ParameterType == typeof(CancellationToken))
            {
                continue;
            }

            if (dataParameter is not null)
            {
                return null;
            }

            dataParameter = parameter;
        }

        return dataParameter;
    }

    private static Type[]? GetResolvedMethodTypeArguments(MethodInfo genericMethodDefinition)
    {
        if (TestContext.Current?.Metadata.TestDetails is not { } details
            || details.MethodName != genericMethodDefinition.Name
            || details.MethodGenericArguments is not { Length: > 0 } typeArguments
            || typeArguments.Length != genericMethodDefinition.GetGenericArguments().Length)
        {
            return null;
        }

        foreach (var typeArgument in typeArguments)
        {
            if (typeArgument is null || typeArgument.ContainsGenericParameters)
            {
                return null;
            }
        }

        return typeArguments;
    }

    /// <summary>
    /// Creates a reflection-based test invoker with proper AOT attribution
    /// </summary>
    private static Func<object, object?[], Task> CreateReflectionTestInvoker(Type testClass, MethodInfo testMethod)
    {
        var isPrepared = false;
        // For non-generic methods, parameter shape is stable across invocations — hoist the
        // GetParameters() call out of the hot lambda. Generic method definitions are resolved
        // to a concrete MethodInfo per invocation, so they must still call GetParameters() inline.
        var definitionParameters = testMethod.GetParameters();
        var definitionParameterTypes = testMethod.IsGenericMethodDefinition
            ? Array.ConvertAll(definitionParameters, static p => p.ParameterType)
            : null;
        var staticParameters = testMethod.IsGenericMethodDefinition ? null : definitionParameters;
        var staticTupleElements = GetSingleDataParameter(staticParameters) is { ParameterType: var tupleType }
            ? GetTupleElementTypes(tupleType)
            : null;

        return (instance, args) =>
        {
            try
            {
                // Get the method to invoke - may need to make it concrete if it's generic
                var methodToInvoke = testMethod;

                // Pre-JIT on first actual invocation for better performance
                if (!isPrepared && !testMethod.IsGenericMethodDefinition)
                {
                    RuntimeHelpers.PrepareMethod(testMethod.MethodHandle);
                    isPrepared = true;
                }

                // If the method is a generic method definition, we need to make it concrete
                if (testMethod.IsGenericMethodDefinition
                    && GetResolvedMethodTypeArguments(testMethod) is { } resolvedTypeArguments)
                {
                    // The test's method type arguments as the generic type resolver resolved them (and its name shows),
                    // so invocation closes the method over the same types rather than inferring them again (#7597).
                    methodToInvoke = Core.AotCompatibility.GenericTestRegistry.GetCompiledMethod(testClass, testMethod.Name, resolvedTypeArguments)
                        ?? testMethod.MakeGenericMethod(resolvedTypeArguments);
                }
                else if (testMethod.IsGenericMethodDefinition)
                {
                    // Try to infer type arguments from the actual arguments
                    var genericParams = testMethod.GetGenericArguments();
                    var typeMapping = new Dictionary<Type, Type>();
                    var methodParams = definitionParameters;

                    var flattenedTupleTypes = TupleParameterTypes.GetFlattenedTypes(definitionParameterTypes!, args, includesInjectedTokens: true);
                    var tupleOffset = flattenedTupleTypes is not null
                        ? Array.FindIndex(methodParams, static p => p.ParameterType != typeof(CancellationToken))
                        : 0;
                    var inferenceCount = flattenedTupleTypes?.Length ?? methodParams.Length;
                    var reconstructTuple = flattenedTupleTypes is not null
                        || GetSingleDataParameter(methodParams) is { ParameterType: var soleType }
                            && TupleHelper.IsTupleType(soleType);

                    // Build type mapping from method parameters (or flattened tuple elements) and actual arguments.
                    for (var j = 0; j < inferenceCount && j + tupleOffset < args.Length; j++)
                    {
                        var arg = args[j + tupleOffset];
                        if (arg != null && arg != Type.Missing)
                        {
                            var paramType = flattenedTupleTypes?[j] ?? methodParams[j].ParameterType;
                            var argType = GetArgumentInferenceType(arg);
                            InferGenericTypeMapping(paramType, argType, typeMapping, isTopLevel: true, tupleElement: reconstructTuple);
                        }
                    }

                    // Create type arguments array from the mapping
                    var typeArguments = new Type[genericParams.Length];
                    for (var i = 0; i < genericParams.Length; i++)
                    {
                        if (typeMapping.TryGetValue(genericParams[i], out var inferredType))
                        {
                            // A value type cannot hold a null passed to the same type parameter, so it
                            // infers object, as in TestGenericTypeResolver and the source generator (#7155).
                            // A Nullable<T> inferred from a nested type, such as List<int?>, holds the null.
                            typeArguments[i] = TestGenericTypeResolver.CannotHoldNull(inferredType)
                                && ReceivesNullArgument(genericParams[i], methodParams, args, flattenedTupleTypes, tupleOffset)
                                ? typeof(object)
                                : inferredType;
                        }
                        else
                        {
                            // If we couldn't infer the type, default to object
                            typeArguments[i] = typeof(object);
                        }
                    }

                    // Check if we have a pre-compiled method for these type arguments (AOT-friendly)
                    var compiledMethod = Core.AotCompatibility.GenericTestRegistry.GetCompiledMethod(
                        testClass, testMethod.Name, typeArguments);

                    if (compiledMethod != null)
                    {
                        methodToInvoke = compiledMethod;
                    }
                    else
                    {
                        methodToInvoke = testMethod.MakeGenericMethod(typeArguments);

                        // Pre-JIT the constructed generic method on first invocation
                        RuntimeHelpers.PrepareMethod(methodToInvoke.MethodHandle);
                    }
                }

                // Cast arguments to the expected parameter types
                var parameters = staticParameters ?? methodToInvoke.GetParameters();
                var castedArgs = new object?[parameters.Length];

                // Check if the last parameter is a params array, or a plain trailing array
                // parameter (e.g. `string[] names`). Both collect remaining loose arguments
                // into the array, letting `[Arguments(["a", "b"])]` map onto a single array
                // parameter (issue #6120).
                // The engine passes trailing CancellationTokens as the last arguments. Exclude them so
                // an array just before them (T[] values, CancellationToken token) collects the row
                // values, as source-gen mode does.
                var dataParameterCount = parameters.Length;
                var dataArgumentCount = args.Length;
                while (dataParameterCount > 1
                    && parameters[dataParameterCount - 1].ParameterType == typeof(CancellationToken)
                    && dataArgumentCount > 0
                    && args[dataArgumentCount - 1] is CancellationToken)
                {
                    dataParameterCount--;
                    dataArgumentCount--;
                }

                var lastParam = dataParameterCount > 0 ? parameters[dataParameterCount - 1] : null;
                var paramsElementType = lastParam != null ? GetTrailingElementType(lastParam) : null;
                // A plain trailing array always collects (matches source-gen). A non-array collection
                // only collects when it is a params collection (C# 13, ParamCollectionAttribute).
                var isParamsArray = lastParam != null && paramsElementType != null
                    && (lastParam.ParameterType.IsArray
                        || lastParam.IsDefined(typeof(ParamArrayAttribute), false)
                        || IsParamCollection(lastParam));

                var tupleElements = staticParameters != null
                    ? staticTupleElements
                    : GetSingleDataParameter(parameters) is { ParameterType: var singleType } ? GetTupleElementTypes(singleType) : null;

                // A row with more values than a signature without a collecting parameter takes is rejected, as the
                // generated invoker rejects it, rather than losing the extra values (#7463).
                if (!testMethod.IsGenericMethod && !isParamsArray && tupleElements is null && dataArgumentCount > dataParameterCount)
                {
                    throw new ArgumentException($"Expected exactly {dataParameterCount} argument{(dataParameterCount == 1 ? "" : "s")}, but got {dataArgumentCount}");
                }

                var singleDataIndex = tupleElements is not null
                    ? Array.FindIndex(parameters, static p => p.ParameterType != typeof(CancellationToken))
                    : -1;
                // Singleton value-tuple rows stay wrapped through DataUnwrapper, including
                // incompatible containers whose elements need conversion. Match the generated
                // invoker instead of treating that container as an already-flattened element.
                // A retained TupleArgument is an inner element of a flattened row, so its
                // singleton shape must not hide the outer tuple boundary.
                if (tupleElements is { Length: > 0 }
                    && args.Length == tupleElements.Length + parameters.Length - 1
                    && (tupleElements.Length > 1
                        || args[singleDataIndex] is TupleArgument
                        || args[singleDataIndex] is { } singleValue
                            && !(DataSourceHelpers.IsTuple(singleValue) && DataSourceHelpers.UnwrapTupleAot(singleValue) is [null])
                            && !parameters[singleDataIndex].ParameterType.IsInstanceOfType(singleValue)
                            && !(DataSourceHelpers.IsTuple(singleValue) && DataSourceHelpers.UnwrapTupleAot(singleValue).Length == 1)))
                {
                    // DataUnwrapper spreads an incompatible tuple so each element can be
                    // converted before constructing the target, as the generated invoker does.
                    var dataIndex = singleDataIndex;
                    var offset = dataIndex;
                    castedArgs[dataIndex] = ConstructInvocationTuple(parameters[dataIndex].ParameterType, args, ref offset);
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        if (i != dataIndex)
                        {
                            castedArgs[i] = args[i < dataIndex ? i : tupleElements.Length + i - 1];
                        }
                    }
                }
                else if (isParamsArray && lastParam != null)
                {
                    // Handle params array / params collection parameter
                    var regularParamsCount = dataParameterCount - 1;

                    if (dataParameterCount < parameters.Length)
                    {
                        for (var i = dataParameterCount; i < parameters.Length; i++)
                        {
                            castedArgs[i] = args[dataArgumentCount + i - dataParameterCount];
                        }

                        // Slots padded with Type.Missing for omitted optional parameters are not row values.
                        while (dataArgumentCount > 0 && args[dataArgumentCount - 1] == Type.Missing)
                        {
                            dataArgumentCount--;
                        }
                    }

                    // Process regular parameters first
                    for (var i = 0; i < regularParamsCount && i < dataArgumentCount; i++)
                    {
                        var paramType = parameters[i].ParameterType;
                        var arg = MaterializeNonTupleArgument(paramType, args[i]);

                        if (arg == null || arg == Type.Missing)
                        {
                            // Type.Missing marks an omitted optional parameter; Invoke applies its default.
                            if (arg == Type.Missing && !parameters[i].IsOptional)
                            {
                                throw MissingRequiredArgument(parameters[i]);
                            }

                            castedArgs[i] = arg;
                            continue;
                        }

                        var argType = arg.GetType();

                        // If the argument is already assignable to the parameter type, use it directly
                        // This handles delegates and other non-convertible types
                        if (paramType.IsAssignableFrom(argType))
                        {
                            castedArgs[i] = arg;
                        }
                        // Special handling for covariant interfaces like IEnumerable<T>
                        else if (IsCovariantCompatible(paramType, argType))
                        {
                            castedArgs[i] = arg;
                        }
                        else
                        {
                            // Otherwise use CastHelper for conversions
                            castedArgs[i] = CastInvocationArgument(paramType, arg);
                        }
                    }

                    FillOmittedOptionalArguments(parameters, castedArgs, dataArgumentCount, regularParamsCount);

                    // Collect remaining arguments into params array
                    var paramsStartIndex = regularParamsCount;
                    var paramsCount = Math.Max(0, dataArgumentCount - paramsStartIndex);

                    if (paramsCount == 0
                        && lastParam.HasDefaultValue
                        && !lastParam.IsDefined(typeof(ParamArrayAttribute), false)
                        && !IsParamCollection(lastParam))
                    {
                        // An omitted optional plain array keeps its declared default, as in source-gen mode.
                        castedArgs[regularParamsCount] = Type.Missing;
                    }
                    else if (paramsElementType != null)
                    {
                        // C# params semantics:
                        // - If single arg is null, pass null (not array with null element)
                        // - If single arg is already the correct array type, pass it directly
                        // - Otherwise, create array from remaining arguments
                        if (paramsCount == 1)
                        {
                            var singleArg = MaterializeNonTupleArgument(lastParam.ParameterType, args[paramsStartIndex]);
                            if (singleArg == null)
                            {
                                // Null should be passed as null, not as array with null element
                                castedArgs[regularParamsCount] = null;
                            }
                            else if (lastParam.ParameterType.IsAssignableFrom(singleArg.GetType()))
                            {
                                // If the argument is already the correct array type, use it directly
                                castedArgs[regularParamsCount] = singleArg;
                            }
                            else
                            {
                                // Mirrors CastHelper.ToTrailingArray used by source-generated invokers.
                                var singleArgType = singleArg.GetType();
                                if (paramsElementType.IsAssignableFrom(singleArgType) || IsCovariantCompatible(paramsElementType, singleArgType))
                                {
                                    // A single element of the array's type - wrap (C# params expansion).
                                    // Checked before the Array branch so `params object[]` still
                                    // receives an int[] as one element, like C#.
                                    var singleElementArray = Array.CreateInstance(paramsElementType, 1);
                                    singleElementArray.SetValue(singleArg, 0);
                                    castedArgs[regularParamsCount] = singleElementArray;
                                }
                                else if (singleArg is Array { Rank: 1 } sourceArray)
                                {
                                    // An array whose runtime type isn't the parameter's (e.g. an object[]
                                    // from a MatrixAttribute subclass for a MyEnum[] parameter, issue #6678):
                                    // convert element-wise rather than forcing it into a single element.
                                    var sourceLowerBound = sourceArray.GetLowerBound(0);
                                    var convertedArray = Array.CreateInstance(paramsElementType, sourceArray.Length);
                                    for (var i = 0; i < sourceArray.Length; i++)
                                    {
                                        convertedArray.SetValue(CastHelper.CastArrayElement(paramsElementType, sourceArray.GetValue(sourceLowerBound + i)), i);
                                    }
                                    castedArgs[regularParamsCount] = convertedArray;
                                }
                                else
                                {
                                    // Single scalar needing conversion - convert, then wrap in array
                                    var singleElementArray = Array.CreateInstance(paramsElementType, 1);
                                    singleElementArray.SetValue(CastHelper.Cast(paramsElementType, singleArg), 0);
                                    castedArgs[regularParamsCount] = singleElementArray;
                                }
                            }
                        }
                        else
                        {
                            // Multiple arguments or no arguments - create array
                            var paramsArray = Array.CreateInstance(paramsElementType, paramsCount);
                            for (var i = 0; i < paramsCount; i++)
                            {
                                var arg = MaterializeNonTupleArgument(paramsElementType, args[paramsStartIndex + i]);
                                if (arg != null)
                                {
                                    var argType = arg.GetType();
                                    if (paramsElementType.IsAssignableFrom(argType))
                                    {
                                        paramsArray.SetValue(arg, i);
                                    }
                                    else if (IsCovariantCompatible(paramsElementType, argType))
                                    {
                                        paramsArray.SetValue(arg, i);
                                    }
                                    else
                                    {
                                        paramsArray.SetValue(CastHelper.Cast(paramsElementType, arg), i);
                                    }
                                }
                                else
                                {
                                    paramsArray.SetValue(null, i);
                                }
                            }
                            castedArgs[regularParamsCount] = paramsArray;
                        }
                    }
                }
                else
                {
                    // Normal parameter handling when no params array
                    for (var i = 0; i < parameters.Length && i < args.Length; i++)
                    {
                        var paramType = parameters[i].ParameterType;
                        var arg = MaterializeNonTupleArgument(paramType, args[i]);

                        if (arg == null || arg == Type.Missing)
                        {
                            // Type.Missing marks an omitted optional parameter; Invoke applies its default.
                            if (arg == Type.Missing && !parameters[i].IsOptional)
                            {
                                throw MissingRequiredArgument(parameters[i]);
                            }

                            castedArgs[i] = arg;
                            continue;
                        }

                        var argType = arg.GetType();

                        // If the argument is already assignable to the parameter type, use it directly
                        // This handles delegates and other non-convertible types
                        if (paramType.IsAssignableFrom(argType))
                        {
                            castedArgs[i] = arg;
                        }
                        // Special handling for covariant interfaces like IEnumerable<T>
                        else if (IsCovariantCompatible(paramType, argType))
                        {
                            castedArgs[i] = arg;
                        }
                        else
                        {
                            // Otherwise use CastHelper for conversions
                            castedArgs[i] = CastInvocationArgument(paramType, arg);
                        }
                    }

                    FillOmittedOptionalArguments(parameters, castedArgs, args.Length, parameters.Length);
                }

                var result = methodToInvoke.Invoke(instance, castedArgs);
                if (result is Task task)
                {
                    return task;
                }
                if (result is ValueTask valueTask)
                {
                    return valueTask.AsTask();
                }
                // F# Async support (reuses existing AsyncConvert logic)
                return AsyncConvert.ConvertObject(result).AsTask();
            }
            catch (TargetInvocationException tie)
            {
                ExceptionDispatchInfo.Capture(tie.InnerException ?? tie).Throw();
                throw;
            }
            catch (Exception ex)
            {
                return Task.FromException(ex);
            }
        };
    }

    internal async Task<List<TestMetadata>> DiscoverDynamicTests(string testSessionId, Assembly[]? candidateAssemblies = null)
    {
        var dynamicTests = new List<TestMetadata>(50);

        // Generated wrappers call the same builders that the reflection scan invokes below.
        // Custom sources have no corresponding builder and must still be collected.
        foreach (var source in Sources.DynamicTestSources)
        {
            if (source.GetType().GetCustomAttribute<System.CodeDom.Compiler.GeneratedCodeAttribute>()?.Tool == "TUnit")
            {
                continue;
            }

            try
            {
                foreach (var dynamicTest in source.CollectDynamicTests(testSessionId))
                {
                    dynamicTests.AddRange(await ConvertDynamicTestToMetadata(dynamicTest).ConfigureAwait(false));
                }
            }
            catch (Exception ex)
            {
                dynamicTests.Add(CreateFailedTestMetadataForDynamicSource(source, ex));
            }
        }

        var allAssemblies = candidateAssemblies ?? Assemblies;
        var assembliesList = new List<Assembly>(allAssemblies.Length);
        foreach (var assembly in allAssemblies)
        {
            if (ShouldScanAssembly(assembly))
            {
                assembliesList.Add(assembly);
            }
        }
        var assemblies = assembliesList;

        foreach (var assembly in assemblies)
        {
            var types = GetAssemblyTypes(assembly);

            foreach (var type in types)
            {
                if (!type.IsClass || IsCompilerGenerated(type))
                    continue;
                MethodInfo[] methods;
                try
                {
                    var declaredMethods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
                    var methodsList = new List<MethodInfo>(4);
                    foreach (var method in declaredMethods)
                    {
#pragma warning disable TUnitWIP0001
                        if (method.IsDefined(typeof(DynamicTestBuilderAttribute), inherit: false) && !method.IsAbstract)
#pragma warning restore TUnitWIP0001
                        {
                            methodsList.Add(method);
                        }
                    }
                    methods = methodsList.ToArray();
                }
                catch (Exception)
                {
                    // A retained type can still have method metadata that cannot be loaded.
                    continue;
                }

                foreach (var method in methods)
                {
                    try
                    {
                        var tests = await ExecuteDynamicTestBuilder(type, method, testSessionId).ConfigureAwait(false);
                        dynamicTests.AddRange(tests);
                    }
                    catch (Exception ex)
                    {
                        // Create a failed test metadata for this dynamic test builder
                        var failedTest = CreateFailedTestMetadataForDynamicBuilder(type, method, ex);
                        dynamicTests.Add(failedTest);
                    }
                }
            }
        }

        return dynamicTests;
    }

    private async Task<List<TestMetadata>> ExecuteDynamicTestBuilder(Type testClass, MethodInfo builderMethod, string testSessionId)
    {
        var dynamicTests = new List<TestMetadata>(50);

        // Extract file path and line number from the DynamicTestBuilderAttribute if possible
#pragma warning disable TUnitWIP0001
        var attribute = builderMethod.GetCustomAttribute<DynamicTestBuilderAttribute>(inherit: false);
#pragma warning restore TUnitWIP0001
        var filePath = attribute?.File ?? "Unknown";
        var lineNumber = attribute?.Line ?? 0;

        // Create context
        var context = new DynamicTestBuilderContext(filePath, lineNumber);

        // Create instance if needed
        object? instance = null;
        if (!builderMethod.IsStatic)
        {
            // Generated wrappers can invoke assembly-accessible constructors.
            instance = Activator.CreateInstance(testClass, nonPublic: true);
        }

        // Execute the builder method
        builderMethod.Invoke(instance, [context]);

        // Convert the dynamic tests to test metadata
        foreach (var dynamicTest in context.Tests)
        {
            var testMetadataList = await ConvertDynamicTestToMetadata(dynamicTest).ConfigureAwait(false);
            dynamicTests.AddRange(testMetadataList);
        }

        return dynamicTests;
    }

    private async Task<List<TestMetadata>> ConvertDynamicTestToMetadata(AbstractDynamicTest abstractDynamicTest)
    {
        var testMetadataList = new List<TestMetadata>();

        foreach (var discoveryResult in abstractDynamicTest.GetTests())
        {
            if (discoveryResult is DynamicDiscoveryResult { TestMethod: not null } dynamicResult)
            {
                var testMetadata = await CreateMetadataFromDynamicDiscoveryResult(dynamicResult).ConfigureAwait(false);
                testMetadataList.Add(testMetadata);
            }
        }

        return testMetadataList;
    }

    private Task<TestMetadata> CreateMetadataFromDynamicDiscoveryResult(DynamicDiscoveryResult result)
    {
        if (result.TestClassType == null || result.TestMethod == null)
        {
            throw new InvalidOperationException("Dynamic test discovery result must have a test class type and method");
        }

        var methodInfo = ExpressionHelper.ExtractMethodInfo(result.TestMethod);

        var testName = GenerateTestName(result.TestClassType, methodInfo);

        var metadata = new DynamicTestMetadata(result)
        {
            TestName = testName,
            TestClassType = result.TestClassType,
            TestMethodName = methodInfo.Name,
            Dependencies = AttributeHelpers.ExtractDependencies(result.Attributes),
            DataSources = [], // Dynamic tests don't use data sources in the same way
            ClassDataSources = [],
            PropertyDataSources = [],
            InstanceFactory = CreateDynamicInstanceFactory(result.TestClassType, result.TestClassArguments)!,
            TestInvoker = CreateDynamicTestInvoker(result),
            FilePath = result.CreatorFilePath ?? "Unknown",
            LineNumber = result.CreatorLineNumber ?? 0,
            MethodMetadata = ReflectionMetadataBuilder.CreateMethodMetadata(result.TestClassType, methodInfo),
            GenericTypeInfo = ReflectionGenericTypeResolver.ExtractGenericTypeInfo(result.TestClassType),
            GenericMethodInfo = ReflectionGenericTypeResolver.ExtractGenericMethodInfo(methodInfo),
            GenericMethodTypeArguments = methodInfo.IsGenericMethodDefinition ? null : methodInfo.GetGenericArguments(),
            AttributeFactory = () => GetDynamicTestAttributes(result),
            PropertyInjections = PropertySourceRegistry.DiscoverInjectableProperties(result.TestClassType)
        };

        return Task.FromResult<TestMetadata>(metadata);
    }


    private static Attribute[] GetDynamicTestAttributes(DynamicDiscoveryResult result)
    {
        if (result.TestClassType == null)
        {
            return result.Attributes.ToArray();
        }

        // Merge explicitly provided attributes with inherited class/assembly attributes
        // Order matches GetAllAttributes: method-level first (explicit), then class, then assembly
        var attributes = new List<Attribute>(result.Attributes);

        attributes.AddRange(result.TestClassType.GetCustomAttributes());
        attributes.AddRange(result.TestClassType.Assembly.GetCustomAttributes());

        return attributes.ToArray();
    }

    private static Func<Type[], object?[], object> CreateDynamicInstanceFactory(Type testClass, object?[]? predefinedClassArgs)
    {
        // For dynamic tests, we always use the predefined args (or empty array if null)
        var classArgs = predefinedClassArgs ?? [];

        return (typeArgs, args) =>
        {
            // Always use the predefined class args, ignoring the args parameter
            if (testClass.IsGenericTypeDefinition && typeArgs.Length > 0)
            {
                var closedType = testClass.MakeGenericType(typeArgs);
                if (classArgs.Length == 0)
                {
                    return Activator.CreateInstance(closedType)!;
                }
                return Activator.CreateInstance(closedType, classArgs)!;
            }

            if (classArgs.Length == 0)
            {
                return Activator.CreateInstance(testClass)!;
            }
            return Activator.CreateInstance(testClass, classArgs)!;
        };
    }

    private static Func<object, object?[], Task> CreateDynamicTestInvoker(DynamicDiscoveryResult result)
    {
        return async (instance, args) =>
        {
            try
            {
                var methodInfo = ExpressionHelper.ExtractMethodInfo(result.TestMethod);

                var testInstance = instance ?? throw new InvalidOperationException("Test instance is null");

                // Use the provided args from TestMethodArguments instead of the expression's placeholder values
                var invokeResult = methodInfo.Invoke(testInstance, args);

                if (invokeResult is Task task)
                {
                    await task.ConfigureAwait(false);
                }
                else if (invokeResult is ValueTask valueTask)
                {
                    await valueTask.ConfigureAwait(false);
                }
            }
            catch (TargetInvocationException tie)
            {
                ExceptionDispatchInfo.Capture(tie.InnerException ?? tie).Throw();
                throw;
            }
        };
    }

    private static TestMetadata CreateFailedTestMetadataForDynamicSource(IDynamicTestSource source, Exception ex)
    {
        var testName = $"[DYNAMIC SOURCE FAILED] {source.GetType().Name}";
        var displayName = $"{testName} - {ex.Message}";

        return new FailedTestMetadata(ex, displayName)
        {
            TestName = testName,
            TestClassType = source.GetType(),
            TestMethodName = "CollectDynamicTests",
            FilePath = "Unknown",
            LineNumber = 0,
            MethodMetadata = CreateDummyMethodMetadata(source.GetType(), "CollectDynamicTests"),
            AttributeFactory = static () => [],
            DataSources = [],
            ClassDataSources = [],
            PropertyDataSources = []
        };
    }

    private static TestMetadata CreateFailedTestMetadataForDynamicBuilder(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties)]
        Type type,
        MethodInfo method,
        Exception ex)
    {
        var testName = $"[DYNAMIC BUILDER FAILED] {type.FullName}.{method.Name}";
        var displayName = $"{testName} - {ex.Message}";

#pragma warning disable TUnitWIP0001
        var attribute = method.GetCustomAttribute<DynamicTestBuilderAttribute>(inherit: false);
#pragma warning restore TUnitWIP0001

        return new FailedTestMetadata(ex, displayName)
        {
            TestName = testName,
            TestClassType = type,
            TestMethodName = method.Name,
            FilePath = attribute?.File ?? "Unknown",
            LineNumber = attribute?.Line ?? 0,
            MethodMetadata = ReflectionMetadataBuilder.CreateMethodMetadata(type, method),
            AttributeFactory = () => GetFailedTestAttributes(method),
            DataSources = [],
            ClassDataSources = [],
            PropertyDataSources = []
        };
    }

}
