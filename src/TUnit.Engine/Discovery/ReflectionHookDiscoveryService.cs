using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Polyfills;
using TUnit.Core;
using TUnit.Core.Helpers;
using TUnit.Core.Hooks;
using TUnit.Core.Interfaces;
using TUnit.Engine.Helpers;

namespace TUnit.Engine.Discovery;

/// <summary>
/// Discovers hooks at runtime using reflection for VB.NET and other languages that don't support source generation.
/// </summary>
[RequiresUnreferencedCode("Uses reflection to access nested members")]
internal sealed class ReflectionHookDiscoveryService
{
    private static readonly ConcurrentDictionary<Assembly, bool> _scannedAssemblies = new();
    private static readonly ConcurrentDictionary<string, bool> _registeredMethods = new();
    private static readonly ConcurrentDictionary<(string Name, Type Type), bool> _registeredAfterTestDiscoveryHooks = new();
    private static readonly ConcurrentDictionary<MethodInfo, string> _methodKeyCache = new();
    // Cache attribute lookups to avoid repeated reflection calls in hot paths
    private static readonly ConcurrentDictionary<MethodInfo, (BeforeAttribute?, AfterAttribute?, BeforeEveryAttribute?, AfterEveryAttribute?)> _attributeCache = new();
    private static int _registrationIndex = 0;

    // Hook discovery is process-wide (populates the shared Sources.* bags). The OneTimeGate
    // makes concurrent first-time callers from multiple MTP sessions block until the single
    // producer has finished populating, rather than racing past empty bags. If the producer
    // throws, every concurrent waiter is re-surfaced the failure so no session silently
    // proceeds with partial state.
    private static readonly OneTimeGate s_discoveryGate = new(
        contextName: nameof(ReflectionHookDiscoveryService),
        waitTimeout: TimeSpan.FromMinutes(5));

    private static string GetMethodKey(MethodInfo method)
    {
        // Cache method keys to avoid repeated string allocations during discovery
        return _methodKeyCache.GetOrAdd(method, m =>
        {
            // Two libraries can declare the same full type name, so the assembly is part of the key.
            var typeKey = m.DeclaringType is { } declaringType ? GetTypeKey(declaringType) : null;
            var parameters = m.GetParameters();
            if (parameters.Length == 0)
            {
                return $"{typeKey}.{m.Name}()";
            }

            var paramTypes = new string[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                paramTypes[i] = parameters[i].ParameterType.FullName ?? "unknown";
            }
            return $"{typeKey}.{m.Name}({string.Join(',', paramTypes)})";
        });
    }

    private static string GetTypeKey(Type type) => $"{type.Assembly.FullName}|{type.FullName}";

    /// <summary>
    /// Get cached hook attributes for a method to avoid repeated GetCustomAttribute calls
    /// </summary>
    private static (BeforeAttribute?, AfterAttribute?, BeforeEveryAttribute?, AfterEveryAttribute?) GetCachedAttributes(MethodInfo method)
    {
        return _attributeCache.GetOrAdd(method, m =>
        {
            var beforeAttr = m.GetCustomAttribute<BeforeAttribute>();
            var afterAttr = m.GetCustomAttribute<AfterAttribute>();
            var beforeEveryAttr = m.GetCustomAttribute<BeforeEveryAttribute>();
            var afterEveryAttr = m.GetCustomAttribute<AfterEveryAttribute>();
            return (beforeAttr, afterAttr, beforeEveryAttr, afterEveryAttr);
        });
    }

    private static void ClearSourceGeneratedHooks()
    {
        // Clear all hook collections to avoid duplicates when both
        // source generation and reflection discovery run
        Sources.BeforeTestSessionHooks.Clear();
        Sources.AfterTestSessionHooks.Clear();
        Sources.BeforeTestDiscoveryHooks.Clear();
        Sources.AfterTestDiscoveryHooks.Clear();
        Sources.BeforeEveryTestHooks.Clear();
        Sources.AfterEveryTestHooks.Clear();
        Sources.BeforeEveryClassHooks.Clear();
        Sources.AfterEveryClassHooks.Clear();
        Sources.BeforeEveryAssemblyHooks.Clear();
        Sources.AfterEveryAssemblyHooks.Clear();
        Sources.BeforeTestHooks.Clear();
        Sources.AfterTestHooks.Clear();
        Sources.BeforeClassHooks.Clear();
        Sources.AfterClassHooks.Clear();
        Sources.BeforeAssemblyHooks.Clear();
        Sources.AfterAssemblyHooks.Clear();
    }

    /// <summary>
    /// Discovers and registers instance hooks for a specific closed generic type.
    /// This is needed because closed generic types are created at runtime and don't appear in assembly.GetTypes().
    /// </summary>
    public static void DiscoverInstanceHooksForType(Type closedGenericType)
    {
        if (SourceRegistrar.IsEnabled)
        {
            throw new InvalidOperationException("Cannot use reflection-based hook discovery when source generation is enabled");
        }

        if (closedGenericType == null || !closedGenericType.IsGenericType || closedGenericType.ContainsGenericParameters)
        {
            return;
        }

        // Check if we've already discovered hooks for this exact closed type
        var methodKey = $"InstanceHooks:{GetTypeKey(closedGenericType)}";
        if (!_registeredMethods.TryAdd(methodKey, true))
        {
            return; // Already discovered
        }

        // Build inheritance chain from base to derived to ensure hooks execute in correct order
        var inheritanceChain = new List<Type>();
        var current = closedGenericType;
        while (current != null && current != typeof(object))
        {
            inheritanceChain.Add(current); // Add to end
            current = current.BaseType;
        }
        inheritanceChain.Reverse(); // Reverse once to get base-to-derived order (O(n) vs O(n²))

        // Discover hooks in each type in the inheritance chain, from base to derived
        foreach (var typeInChain in inheritanceChain)
        {
            var declaredMethods = typeInChain.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

            // Pre-compute the sort keys once (the old OrderBy lambda allocated a List<int> and
            // recomputed attributes on every comparison). Sort by minimum hook order, then by
            // MetadataToken to preserve source-file order. MetadataToken is unique per method
            // within a type, so the (order, token) key is total — Array.Sort needs no extra
            // stability guarantee to reproduce the previous OrderBy/ThenBy result.
            var sortKeys = new HookMethodSortKey[declaredMethods.Length];
            for (var i = 0; i < declaredMethods.Length; i++)
            {
                var m = declaredMethods[i];
                var (beforeAttr, afterAttr, beforeEveryAttr, afterEveryAttr) = GetCachedAttributes(m);

                var hasOrder = false;
                var minOrder = 0;
                if (beforeAttr != null) { minOrder = beforeAttr.Order; hasOrder = true; }
                if (afterAttr != null) { minOrder = hasOrder ? Math.Min(minOrder, afterAttr.Order) : afterAttr.Order; hasOrder = true; }
                if (beforeEveryAttr != null) { minOrder = hasOrder ? Math.Min(minOrder, beforeEveryAttr.Order) : beforeEveryAttr.Order; hasOrder = true; }
                if (afterEveryAttr != null) { minOrder = hasOrder ? Math.Min(minOrder, afterEveryAttr.Order) : afterEveryAttr.Order; }

                sortKeys[i] = new HookMethodSortKey(hasOrder ? minOrder : 0, m.MetadataToken);
            }

            Array.Sort(sortKeys, declaredMethods);

            foreach (var method in declaredMethods)
            {
                // Check for Before attributes
                var beforeAttributes = method.GetCustomAttributes<BeforeAttribute>(false);
                foreach (var attr in beforeAttributes)
                {
                    if (attr.HookType == HookType.Test && !method.IsStatic)
                    {
                        RegisterInstanceBeforeHook(typeInChain, method, attr.Order);
                    }
                }

                // Check for After attributes
                var afterAttributes = method.GetCustomAttributes<AfterAttribute>(false);
                foreach (var attr in afterAttributes)
                {
                    if (attr.HookType == HookType.Test && !method.IsStatic)
                    {
                        RegisterInstanceAfterHook(typeInChain, method, attr.Order);
                    }
                }
            }
        }
    }

    [RequiresUnreferencedCode("Hook discovery scans assemblies and types using reflection")]
    public static void DiscoverHooks() => s_discoveryGate.Run(DiscoverHooksCore);

    [RequiresUnreferencedCode("Hook discovery scans assemblies and types using reflection")]
    private static void DiscoverHooksCore()
    {
#if NET
        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            throw new Exception("Using TUnit Reflection mechanisms isn't supported in AOT mode");
        }
#endif

        // Load hook libraries the test project never touches directly, mirroring the by-name loads
        // the source generator emits for anchor-less assemblies (#7968). Without this, reflection
        // mode only scans already-loaded assemblies and would miss hooks declared in libraries that
        // source-gen mode collects.
        LoadCandidateHookAssemblies();

        // Run the generated registrations of those libraries now, so the clear below removes them. Left
        // alone, they would run on the first use of a library and add its hooks a second time.
        RunHookAssemblyModuleInitializers();

        // Clear source-generated hooks since we're discovering via reflection
        // In reflection mode, source generation may have already populated Sources
        // We need to clear them to avoid duplicates
        ClearSourceGeneratedHooks();

        var assemblies = AppDomain.CurrentDomain.GetAssemblies();

        foreach (var assembly in assemblies)
        {
            if (ShouldScanAssembly(assembly))
            {
                DiscoverHooksInAssembly(assembly);
            }
        }
    }

    /// <summary>
    /// Loads every assembly that could carry global hooks but is not loaded yet, in two passes: a walk
    /// of the transitive reference graph of the loaded non-framework assemblies, like the source
    /// generator walks the compilation's reference graph when it decides which assemblies to initialize
    /// (#7968); then a probe of the application directory for hook libraries no reference graph reaches.
    /// Traversal follows every reference (framework assemblies excluded) so hook libraries reached only
    /// through other libraries are covered too; the later scan still filters to assemblies referencing
    /// TUnit.Core, and loading alone runs no module initializers
    /// (see <see cref="RunHookAssemblyModuleInitializers"/>).
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Assembly.Load by name is reflection-based, but reflection mode is blocked under AOT")]
    private static void LoadCandidateHookAssemblies()
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<Assembly>();

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            var assemblyName = assembly.GetName();
            visited.Add(assemblyName.Name ?? string.Empty);

            if (!assembly.IsDynamic && !IsFrameworkAssembly(assemblyName))
            {
                queue.Enqueue(assembly);
            }
        }

        // A ProjectReference the test project never binds to emits no AssemblyRef anywhere, so its
        // hook library ships in the output folder without appearing in any dependency graph. Probing
        // the application directory picks those up; skipping names already seen avoids reloading.
        try
        {
            foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll"))
            {
                var name = Path.GetFileNameWithoutExtension(file);

                if (name.Length == 0
                    || name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase)
                    || visited.Contains(name))
                {
                    continue;
                }

                try
                {
                    // Reads the identity from the file without loading the assembly. Only names that look
                    // like framework ones need it.
                    if (HasFrameworkNamePrefix(name) && IsFrameworkAssembly(AssemblyName.GetAssemblyName(file)))
                    {
                        continue;
                    }

                    visited.Add(name);
                    queue.Enqueue(Assembly.Load(name));
                }
                catch
                {
                    // Native or unresolvable files fail to load; skip them.
                }
            }
        }
        catch
        {
            // The application directory may be unreadable; the reference walk above still runs.
        }

        while (queue.Count > 0)
        {
            foreach (var referencedName in AssemblyReferenceCache.GetReferencedAssemblies(queue.Dequeue()))
            {
                var name = referencedName.Name;
                if (name is null || !visited.Add(name) || IsFrameworkAssembly(referencedName))
                {
                    continue;
                }

                try
                {
                    queue.Enqueue(Assembly.Load(name));
                }
                catch
                {
                    // Not every reference resolves at runtime; skip the ones that fail to load.
                }
            }
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection mode is blocked under AOT")]
    private static void RunHookAssemblyModuleInitializers()
    {
        var wasSourceGenerationAvailable = SourceRegistrar.IsSourceGenerationAvailable;

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!ShouldScanAssembly(assembly))
            {
                continue;
            }

            try
            {
                RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
            }
            catch
            {
                // A failing module initializer surfaces when a test first uses the library.
            }
        }

        // A library's initializer reports source generation as available. When the test project itself
        // has none, a later session in this process must not select source-generated mode because of it.
        if (!wasSourceGenerationAvailable)
        {
            SourceRegistrar.IsEnabled = false;
        }
    }

    /// <summary>
    /// Tells real framework assemblies from user libraries that share their name prefix, such as an
    /// unsigned "Microsoft.Hooks". The name alone does not decide it: the assembly must also carry one of
    /// Microsoft's public key tokens.
    /// </summary>
    /// <remarks>
    /// Keep the tokens in step with <c>InfrastructureGenerator.ExcludedPublicKeyTokens</c>. The ASP.NET Core
    /// token is extra: the generator already ignores assemblies that do not reference TUnit, but here it
    /// avoids loading all of ASP.NET Core and Microsoft.Extensions only to find that out.
    /// </remarks>
    private static bool IsFrameworkAssembly(AssemblyName assemblyName)
    {
        var name = assemblyName.Name;

        if (name is null or "mscorlib" or "netstandard" or "testhost")
        {
            return true;
        }

        if (!HasFrameworkNamePrefix(name) || assemblyName.GetPublicKeyToken() is not { Length: 8 } tokenBytes)
        {
            return false;
        }

        ulong token = 0;
        foreach (var tokenByte in tokenBytes)
        {
            token = (token << 8) | tokenByte;
        }

        return token is 0xb77a5c561934e089
            or 0xb03f5f7f11d50a3a
            or 0x31bf3856ad364e35
            or 0xcc7b13ffcd2ddd51
            or 0x7cec85d7bea7798e
            or 0xadb9793829ddae60; // ASP.NET Core and Microsoft.Extensions
    }

    private static bool HasFrameworkNamePrefix(string name)
        => name.StartsWith("System.", StringComparison.Ordinal)
            || name.StartsWith("Microsoft.", StringComparison.Ordinal);

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Assembly.GetReferencedAssemblies is reflection-based but safe for checking references")]
    private static bool ShouldScanAssembly(Assembly assembly)
    {
        if (_scannedAssemblies.ContainsKey(assembly))
        {
            return false;
        }

        var assemblyName = assembly.GetName();
        if (IsFrameworkAssembly(assemblyName))
        {
            return false;
        }

        var name = assemblyName.Name;

        // Skip TUnit framework assemblies (but not test projects)
        if (name == "TUnit" ||
            name == "TUnit.Core" ||
            name == "TUnit.Engine" ||
            name == "TUnit.Assertions")
        {
            return false;
        }

        if (assembly.IsDynamic)
        {
            return false;
        }

        var referencedAssemblies = AssemblyReferenceCache.GetReferencedAssemblies(assembly);
        var referencesTUnit = false;
        foreach (var refAssembly in referencedAssemblies)
        {
            if (refAssembly.Name == "TUnit.Core")
            {
                referencesTUnit = true;
                break;
            }
        }

        return referencesTUnit;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Types from Assembly.GetTypes() are used with appropriate annotations")]
    private static void DiscoverHooksInAssembly(Assembly assembly)
    {
        if (!_scannedAssemblies.TryAdd(assembly, true))
        {
            return;
        }

        try
        {
            [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Assembly.GetTypes is reflection-based but required for hook discovery")]
            [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Types from Assembly.GetTypes() are passed to annotated parameters")]
            Type[] GetTypes() => assembly.GetTypes();

            var types = GetTypes();

            foreach (var type in types)
            {
                DiscoverHooksInType(type, assembly);
            }
        }
        catch
        {
            // Ignore assemblies that can't be scanned
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Types in inheritance chain preserve annotations from the annotated parameter")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Types in inheritance chain preserve annotations from the annotated parameter")]
    private static void DiscoverHooksInType([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type type, Assembly assembly)
    {
        // Build inheritance chain from base to derived to ensure hooks execute in correct order
        var inheritanceChain = new List<Type>();
        Type? current = type;
        while (current != null && current != typeof(object))
        {
            inheritanceChain.Add(current); // Add to end
            current = current.BaseType;
        }
        inheritanceChain.Reverse(); // Reverse once to get base-to-derived order (O(n) vs O(n²))

        // Discover hooks in each type in the inheritance chain, from base to derived
        foreach (var typeInChain in inheritanceChain)
        {
            // Static hooks on a constructed generic base (Base<int> reached from Derived : Base<int>) are
            // registered against the open definition, like the source generator does. Registering the
            // constructed copy too would give the same hook two keys, so it would run twice.
            var openGenericDefinition = typeInChain is { IsGenericType: true, IsGenericTypeDefinition: false }
                ? typeInChain.GetGenericTypeDefinition()
                : null;

            // Use DeclaredOnly to get methods defined in this specific type, not inherited ones
            var methods = typeInChain.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .OrderBy(m =>
                {
                    // Get the minimum order from cached hook attributes
                    var (beforeAttr, afterAttr, beforeEveryAttr, afterEveryAttr) = GetCachedAttributes(m);

                    var orders = new List<int>();
                    if (beforeAttr != null) orders.Add(beforeAttr.Order);
                    if (afterAttr != null) orders.Add(afterAttr.Order);
                    if (beforeEveryAttr != null) orders.Add(beforeEveryAttr.Order);
                    if (afterEveryAttr != null) orders.Add(afterEveryAttr.Order);

                    // Use Count instead of Any() to avoid double enumeration
                    return orders.Count > 0 ? orders.Min() : 0;
                })
                .ThenBy(static m => m.MetadataToken) // Then sort by MetadataToken to preserve source file order
                .ToArray();

            foreach (var declaredMethod in methods)
            {
                var registrationType = typeInChain;
                var method = declaredMethod;
                if (openGenericDefinition is not null && declaredMethod.IsStatic)
                {
                    registrationType = openGenericDefinition;
                    method = GetOpenGenericDefinitionMethod(declaredMethod, openGenericDefinition);
                }

                // Check for Before attributes
                var beforeAttributes = method.GetCustomAttributes<BeforeAttribute>(false);
                foreach (var attr in beforeAttributes)
                {
                    RegisterBeforeHook(registrationType, method, attr, assembly);
                }

                // Check for After attributes
                var afterAttributes = method.GetCustomAttributes<AfterAttribute>(false);
                foreach (var attr in afterAttributes)
                {
                    RegisterAfterHook(registrationType, method, attr, assembly);
                }

                // Check for BeforeEvery attributes
                var beforeEveryAttributes = method.GetCustomAttributes<BeforeEveryAttribute>(false);
                foreach (var attr in beforeEveryAttributes)
                {
                    RegisterBeforeEveryHook(registrationType, method, attr, assembly);
                }

                // Check for AfterEvery attributes
                var afterEveryAttributes = method.GetCustomAttributes<AfterEveryAttribute>(false);
                foreach (var attr in afterEveryAttributes)
                {
                    RegisterAfterEveryHook(registrationType, method, attr, assembly);
                }
            }
        }
    }

    private static void RegisterBeforeHook(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
        Type type,
        MethodInfo method,
        BeforeAttribute attr,
        Assembly assembly)
    {
        // Prevent duplicate registrations of the same method
        var methodKey = GetMethodKey(method);
        if (!_registeredMethods.TryAdd(methodKey, true))
        {
            return;
        }

        var hookType = attr.HookType;
        var order = attr.Order;

        switch (hookType)
        {
            case HookType.Test:
                if (method.IsStatic)
                {
                    var hook = new BeforeTestHookMethod
                    {
                        MethodInfo = CreateMethodMetadata(type, method),
                        HookExecutor = GetHookExecutor(method),
                        Order = order,
                        RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
                        FilePath = "Unknown",
                        LineNumber = 0,
                        Body = CreateHookDelegate<TestContext>(type, method)
                    };
                    Sources.BeforeEveryTestHooks.Add(new LazyHookEntry<BeforeTestHookMethod>(hook));
                }
                else
                {
                    RegisterInstanceBeforeHook(type, method, order);
                }
                break;
            case HookType.Class:
                RegisterBeforeClassHook(type, method, order);
                break;
            case HookType.Assembly:
                RegisterBeforeAssemblyHook(assembly, type, method, order);
                break;
            case HookType.TestSession:
                var sessionHook = new BeforeTestSessionHookMethod
                {
                    MethodInfo = CreateMethodMetadata(type, method),
                    HookExecutor = GetHookExecutor(method),
                    Order = order,
                    RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
                    FilePath = "Unknown",
                    LineNumber = 0,
                    Body = CreateHookDelegate<TestSessionContext>(type, method)
                };
                Sources.BeforeTestSessionHooks.Add(new LazyHookEntry<BeforeTestSessionHookMethod>(sessionHook));
                break;
            case HookType.TestDiscovery:
                // BeforeEvery(TestDiscovery) is treated the same as Before(TestDiscovery)
                // The source generator ignores the "Every" suffix for TestDiscovery hooks
                // Register it as a regular Before hook to match source-gen behavior
                var discoveryHook = new BeforeTestDiscoveryHookMethod
                {
                    MethodInfo = CreateMethodMetadata(type, method),
                    HookExecutor = GetHookExecutor(method),
                    Order = order,
                    RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
                    FilePath = "Unknown",
                    LineNumber = 0,
                    Body = CreateHookDelegate<BeforeTestDiscoveryContext>(type, method)
                };
                Sources.BeforeTestDiscoveryHooks.Add(new LazyHookEntry<BeforeTestDiscoveryHookMethod>(discoveryHook));
                break;
        }
    }

    private static void RegisterAfterHook(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
        Type type,
        MethodInfo method,
        AfterAttribute attr,
        Assembly assembly)
    {
        // Prevent duplicate registrations of the same method
        var methodKey = GetMethodKey(method);
        if (!_registeredMethods.TryAdd(methodKey, true))
        {
            return;
        }

        var hookType = attr.HookType;
        var order = attr.Order;

        switch (hookType)
        {
            case HookType.Test:
                if (method.IsStatic)
                {
                    var hook = new AfterTestHookMethod
                    {
                        MethodInfo = CreateMethodMetadata(type, method),
                        HookExecutor = GetHookExecutor(method),
                        Order = order,
                        RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
                        FilePath = "Unknown",
                        LineNumber = 0,
                        Body = CreateHookDelegate<TestContext>(type, method)
                    };
                    Sources.AfterEveryTestHooks.Add(new LazyHookEntry<AfterTestHookMethod>(hook));
                }
                else
                {
                    RegisterInstanceAfterHook(type, method, order);
                }
                break;
            case HookType.Class:
                RegisterAfterClassHook(type, method, order);
                break;
            case HookType.Assembly:
                RegisterAfterAssemblyHook(assembly, type, method, order);
                break;
            case HookType.TestSession:
                var sessionHook = new AfterTestSessionHookMethod
                {
                    MethodInfo = CreateMethodMetadata(type, method),
                    HookExecutor = GetHookExecutor(method),
                    Order = order,
                    RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
                    FilePath = "Unknown",
                    LineNumber = 0,
                    Body = CreateHookDelegate<TestSessionContext>(type, method)
                };
                Sources.AfterTestSessionHooks.Add(new LazyHookEntry<AfterTestSessionHookMethod>(sessionHook));
                break;
            case HookType.TestDiscovery:
                var discoveryMetadata = CreateMethodMetadata(type, method);
                // Defence in depth: _registeredMethods.TryAdd above would normally short-circuit
                // before we reach here, but this guard protects against future refactors that
                // might bypass the upstream dedup (e.g. a separate registration path).
                if (_registeredAfterTestDiscoveryHooks.TryAdd((discoveryMetadata.Name, discoveryMetadata.Type), true))
                {
                    var discoveryHook = new AfterTestDiscoveryHookMethod
                    {
                        MethodInfo = discoveryMetadata,
                        HookExecutor = GetHookExecutor(method),
                        Order = order,
                        RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
                        FilePath = "Unknown",
                        LineNumber = 0,
                        Body = CreateHookDelegate<TestDiscoveryContext>(type, method)
                    };
                    Sources.AfterTestDiscoveryHooks.Add(new LazyHookEntry<AfterTestDiscoveryHookMethod>(discoveryHook));
                }
                break;
        }
    }

    private static void RegisterBeforeEveryHook(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
        Type type,
        MethodInfo method,
        BeforeEveryAttribute attr,
        Assembly assembly)
    {
        // Prevent duplicate registrations of the same method
        var methodKey = GetMethodKey(method);
        if (!_registeredMethods.TryAdd(methodKey, true))
        {
            return;
        }

        var hookType = attr.HookType;
        var order = attr.Order;

        switch (hookType)
        {
            case HookType.Test:
                var testHook = new BeforeTestHookMethod
                {
                    MethodInfo = CreateMethodMetadata(type, method),
                    HookExecutor = GetHookExecutor(method),
                    Order = order,
                    RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
                    FilePath = "Unknown",
                    LineNumber = 0,
                    Body = CreateHookDelegate<TestContext>(type, method)
                };
                Sources.BeforeEveryTestHooks.Add(new LazyHookEntry<BeforeTestHookMethod>(testHook));
                break;
            case HookType.Class:
                var classHook = new BeforeClassHookMethod
                {
                    MethodInfo = CreateMethodMetadata(type, method),
                    HookExecutor = GetHookExecutor(method),
                    Order = order,
                    RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
                    FilePath = "Unknown",
                    LineNumber = 0,
                    Body = CreateHookDelegate<ClassHookContext>(type, method)
                };
                Sources.BeforeEveryClassHooks.Add(new LazyHookEntry<BeforeClassHookMethod>(classHook));
                break;
            case HookType.Assembly:
                var assemblyHook = new BeforeAssemblyHookMethod
                {
                    MethodInfo = CreateMethodMetadata(type, method),
                    HookExecutor = GetHookExecutor(method),
                    Order = order,
                    RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
                    FilePath = "Unknown",
                    LineNumber = 0,
                    Body = CreateHookDelegate<AssemblyHookContext>(type, method)
                };
                Sources.BeforeEveryAssemblyHooks.Add(new LazyHookEntry<BeforeAssemblyHookMethod>(assemblyHook));
                break;
            case HookType.TestSession:
                var sessionHook = new BeforeTestSessionHookMethod
                {
                    MethodInfo = CreateMethodMetadata(type, method),
                    HookExecutor = GetHookExecutor(method),
                    Order = order,
                    RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
                    FilePath = "Unknown",
                    LineNumber = 0,
                    Body = CreateHookDelegate<TestSessionContext>(type, method)
                };
                Sources.BeforeTestSessionHooks.Add(new LazyHookEntry<BeforeTestSessionHookMethod>(sessionHook));
                break;
            case HookType.TestDiscovery:
                var discoveryHook = new BeforeTestDiscoveryHookMethod
                {
                    MethodInfo = CreateMethodMetadata(type, method),
                    HookExecutor = GetHookExecutor(method),
                    Order = order,
                    RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
                    FilePath = "Unknown",
                    LineNumber = 0,
                    Body = CreateHookDelegate<BeforeTestDiscoveryContext>(type, method)
                };
                Sources.BeforeTestDiscoveryHooks.Add(new LazyHookEntry<BeforeTestDiscoveryHookMethod>(discoveryHook));
                break;
        }
    }

    private static void RegisterAfterEveryHook(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
        Type type,
        MethodInfo method,
        AfterEveryAttribute attr,
        Assembly assembly)
    {
        // Prevent duplicate registrations of the same method
        var methodKey = GetMethodKey(method);
        if (!_registeredMethods.TryAdd(methodKey, true))
        {
            return;
        }

        var hookType = attr.HookType;
        var order = attr.Order;

        switch (hookType)
        {
            case HookType.Test:
                var testHook = new AfterTestHookMethod
                {
                    MethodInfo = CreateMethodMetadata(type, method),
                    HookExecutor = GetHookExecutor(method),
                    Order = order,
                    RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
                    FilePath = "Unknown",
                    LineNumber = 0,
                    Body = CreateHookDelegate<TestContext>(type, method)
                };
                Sources.AfterEveryTestHooks.Add(new LazyHookEntry<AfterTestHookMethod>(testHook));
                break;
            case HookType.Class:
                var classHook = new AfterClassHookMethod
                {
                    MethodInfo = CreateMethodMetadata(type, method),
                    HookExecutor = GetHookExecutor(method),
                    Order = order,
                    RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
                    FilePath = "Unknown",
                    LineNumber = 0,
                    Body = CreateHookDelegate<ClassHookContext>(type, method)
                };
                Sources.AfterEveryClassHooks.Add(new LazyHookEntry<AfterClassHookMethod>(classHook));
                break;
            case HookType.Assembly:
                var assemblyHook = new AfterAssemblyHookMethod
                {
                    MethodInfo = CreateMethodMetadata(type, method),
                    HookExecutor = GetHookExecutor(method),
                    Order = order,
                    RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
                    FilePath = "Unknown",
                    LineNumber = 0,
                    Body = CreateHookDelegate<AssemblyHookContext>(type, method)
                };
                Sources.AfterEveryAssemblyHooks.Add(new LazyHookEntry<AfterAssemblyHookMethod>(assemblyHook));
                break;
            case HookType.TestSession:
                var sessionHook = new AfterTestSessionHookMethod
                {
                    MethodInfo = CreateMethodMetadata(type, method),
                    HookExecutor = GetHookExecutor(method),
                    Order = order,
                    RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
                    FilePath = "Unknown",
                    LineNumber = 0,
                    Body = CreateHookDelegate<TestSessionContext>(type, method)
                };
                Sources.AfterTestSessionHooks.Add(new LazyHookEntry<AfterTestSessionHookMethod>(sessionHook));
                break;
            case HookType.TestDiscovery:
                // AfterEvery(TestDiscovery) is treated the same as After(TestDiscovery)
                // The source generator ignores the "Every" suffix for TestDiscovery hooks
                // Register it as a regular After hook to match source-gen behavior
                var discoveryEveryMetadata = CreateMethodMetadata(type, method);
                // Defence in depth: _registeredMethods.TryAdd above would normally short-circuit
                // before we reach here, but this guard protects against future refactors that
                // might bypass the upstream dedup (e.g. a separate registration path).
                if (_registeredAfterTestDiscoveryHooks.TryAdd((discoveryEveryMetadata.Name, discoveryEveryMetadata.Type), true))
                {
                    var discoveryHook = new AfterTestDiscoveryHookMethod
                    {
                        MethodInfo = discoveryEveryMetadata,
                        HookExecutor = GetHookExecutor(method),
                        Order = order,
                        RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
                        FilePath = "Unknown",
                        LineNumber = 0,
                        Body = CreateHookDelegate<TestDiscoveryContext>(type, method)
                    };
                    Sources.AfterTestDiscoveryHooks.Add(new LazyHookEntry<AfterTestDiscoveryHookMethod>(discoveryHook));
                }
                break;
        }
    }

    private static void RegisterInstanceBeforeHook(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties)]
        Type type,
        MethodInfo method,
        int order)
    {
        // Instance hooks on open generic types will be registered when closed types are discovered
        if (type.ContainsGenericParameters)
        {
            return;
        }

        var bag = Sources.BeforeTestHooks.GetOrAdd(type, static _ => []);
        var hook = new InstanceHookMethod
        {
            InitClassType = type,
            MethodInfo = CreateMethodMetadata(type, method),
            HookExecutor = GetHookExecutor(method),
            Order = order,
            RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
            Body = CreateInstanceHookDelegate(type, method)
        };
        bag.Add(new LazyHookEntry<InstanceHookMethod>(hook));
    }

    private static void RegisterInstanceAfterHook(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties)]
        Type type,
        MethodInfo method,
        int order)
    {
        // Instance hooks on open generic types will be registered when closed types are discovered
        if (type.ContainsGenericParameters)
        {
            return;
        }

        var bag = Sources.AfterTestHooks.GetOrAdd(type, static _ => []);
        var hook = new InstanceHookMethod
        {
            InitClassType = type,
            MethodInfo = CreateMethodMetadata(type, method),
            HookExecutor = GetHookExecutor(method),
            Order = order,
            RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
            Body = CreateInstanceHookDelegate(type, method)
        };
        bag.Add(new LazyHookEntry<InstanceHookMethod>(hook));
    }

    private static void RegisterBeforeClassHook(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
        Type type,
        MethodInfo method,
        int order)
    {
        var bag = Sources.BeforeClassHooks.GetOrAdd(type, static _ => []);
        var hook = new BeforeClassHookMethod
        {
            MethodInfo = CreateMethodMetadata(type, method),
            HookExecutor = GetHookExecutor(method),
            Order = order,
            RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
            FilePath = "Unknown",
            LineNumber = 0,
            Body = CreateHookDelegate<ClassHookContext>(type, method)
        };
        bag.Add(new LazyHookEntry<BeforeClassHookMethod>(hook));
    }

    private static void RegisterAfterClassHook(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
        Type type,
        MethodInfo method,
        int order)
    {
        var bag = Sources.AfterClassHooks.GetOrAdd(type, static _ => []);
        var hook = new AfterClassHookMethod
        {
            MethodInfo = CreateMethodMetadata(type, method),
            HookExecutor = GetHookExecutor(method),
            Order = order,
            RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
            FilePath = "Unknown",
            LineNumber = 0,
            Body = CreateHookDelegate<ClassHookContext>(type, method)
        };
        bag.Add(new LazyHookEntry<AfterClassHookMethod>(hook));
    }

    private static void RegisterBeforeAssemblyHook(
        Assembly assembly,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
        Type type,
        MethodInfo method,
        int order)
    {
        var bag = Sources.BeforeAssemblyHooks.GetOrAdd(assembly, static _ => []);
        var hook = new BeforeAssemblyHookMethod
        {
            MethodInfo = CreateMethodMetadata(type, method),
            HookExecutor = GetHookExecutor(method),
            Order = order,
            RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
            FilePath = "Unknown",
            LineNumber = 0,
            Body = CreateHookDelegate<AssemblyHookContext>(type, method)
        };
        bag.Add(new LazyHookEntry<BeforeAssemblyHookMethod>(hook));
    }

    private static void RegisterAfterAssemblyHook(
        Assembly assembly,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
        Type type,
        MethodInfo method,
        int order)
    {
        var bag = Sources.AfterAssemblyHooks.GetOrAdd(assembly, static _ => []);
        var hook = new AfterAssemblyHookMethod
        {
            MethodInfo = CreateMethodMetadata(type, method),
            HookExecutor = GetHookExecutor(method),
            Order = order,
            RegistrationIndex = Interlocked.Increment(ref _registrationIndex),
            FilePath = "Unknown",
            LineNumber = 0,
            Body = CreateHookDelegate<AssemblyHookContext>(type, method)
        };
        bag.Add(new LazyHookEntry<AfterAssemblyHookMethod>(hook));
    }

    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Parameter types in hooks are determined at runtime and cannot be statically analyzed")]
    private static MethodMetadata CreateMethodMetadata(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties)]
        Type type,
        MethodInfo method)
    {
        return new MethodMetadata
        {
            Name = method.Name,
            Type = type,
            Class = CreateClassMetadata(type),
            // Hook params: string.Empty name fallback and no IsNullable computation, matching the
            // original inline projection. Shared with ReflectionMetadataBuilder via the factory.
            Parameters = Building.ParameterMetadataFactory.Build(method.GetParameters(), nameFallback: string.Empty, computeIsNullable: false),
            GenericTypeCount = 0,
            ReturnTypeInfo = new ConcreteType(method.ReturnType),
            ReturnType = method.ReturnType,
            TypeInfo = new ConcreteType(type)
        };
    }

    private readonly struct HookMethodSortKey(int order, int metadataToken) : IComparable<HookMethodSortKey>
    {
        private readonly int _order = order;
        private readonly int _metadataToken = metadataToken;

        public int CompareTo(HookMethodSortKey other)
        {
            var orderComparison = _order.CompareTo(other._order);
            return orderComparison != 0 ? orderComparison : _metadataToken.CompareTo(other._metadataToken);
        }
    }


    private static ClassMetadata CreateClassMetadata(Type type)
    {
        return ClassMetadata.GetOrAdd(type.FullName ?? type.Name, () => TUnit.Core.PropertyInjection.ClassMetadataHelper.WithProperties(new ClassMetadata
        {
            Name = TypeNameFormatter.GetNameWithoutGenericArity(type),
            Type = type,
            TypeInfo = new ConcreteType(type),
            Namespace = type.Namespace ?? string.Empty,
            Assembly = AssemblyMetadata.GetOrAdd(type.Assembly.GetName().Name ?? "Unknown", () => new AssemblyMetadata
            {
                Name = type.Assembly.GetName().Name ?? "Unknown"
            }),
            Parameters = [],
            Properties = [],
            Parent = type.DeclaringType != null ? CreateClassMetadata(type.DeclaringType) : null
        }));
    }

    private static Func<object, TestContext, CancellationToken, ValueTask> CreateInstanceHookDelegate(Type type, MethodInfo method)
    {
        var parameters = method.GetParameters();
        var declaredOnOpenGeneric = method.DeclaringType?.ContainsGenericParameters == true;
        return async (instance, context, cancellationToken) =>
        {
            object?[] args;
            var targetMethod = declaredOnOpenGeneric
                ? CloseOpenGenericHookMethod(method, instance.GetType())
                : method;

            if (parameters.Length == 0)
            {
                args = [];
            }
            else if (parameters.Length == 1)
            {
                if (parameters[0].ParameterType == typeof(CancellationToken))
                {
                    args = [cancellationToken];
                }
                else
                {
                    args = [context];
                }
            }
            else if (parameters.Length == 2)
            {
                args = [context, cancellationToken];
            }
            else
            {
                throw new InvalidOperationException($"Hook method {method.Name} has invalid parameters");
            }

            var result = targetMethod.Invoke(instance, args);

            if (result is Task task)
            {
                await task;
            }
            else if (result is ValueTask valueTask)
            {
                await valueTask;
            }
        };
    }

    private static readonly ConcurrentDictionary<(MethodInfo Method, Type ClassType), MethodInfo> _closedGenericHookMethodCache = new();
    private static readonly ConcurrentDictionary<MethodInfo, MethodInfo> _openGenericHookMethodCache = new();

    /// <summary>
    /// Maps a method found on a constructed generic type (<c>Base&lt;int&gt;.Hook</c>) back to the same
    /// method on its open definition (<c>Base&lt;T&gt;.Hook</c>), so every closed copy shares one registration.
    /// </summary>
    internal static MethodInfo GetOpenGenericDefinitionMethod(MethodInfo method, Type openGenericDefinition)
    {
        if (_openGenericHookMethodCache.TryGetValue(method, out var openMethod))
        {
            return openMethod;
        }

        openMethod = (MethodInfo)MethodBase.GetMethodFromHandle(method.MethodHandle, openGenericDefinition.TypeHandle)!;
        return _openGenericHookMethodCache.GetOrAdd(method, openMethod);
    }

    private static Type? GetHookContextClassType<T>(T context) => context switch
    {
        ClassHookContext classContext => classContext.ClassType,
        TestContext testContext => testContext.TestDetails?.ClassType,
        _ => null,
    };

    /// <summary>
    /// Maps a hook method declared on an open generic type definition onto the closed generic type
    /// found in <paramref name="classType"/>'s inheritance chain. Returns the method unchanged when no
    /// closed match exists, so the invocation surfaces the original error.
    /// </summary>
    internal static MethodInfo CloseOpenGenericHookMethod(MethodInfo method, Type? classType)
    {
        if (classType is null || method.DeclaringType is not { IsGenericType: true })
        {
            return method;
        }

        return _closedGenericHookMethodCache.GetOrAdd((method, classType), static key =>
        {
            var definition = key.Method.DeclaringType!.GetGenericTypeDefinition();
            for (var current = key.ClassType; current is not null; current = current.BaseType)
            {
                if (current is { IsGenericType: true, ContainsGenericParameters: false }
                    && current.GetGenericTypeDefinition() == definition)
                {
                    return (MethodInfo)MethodBase.GetMethodFromHandle(key.Method.MethodHandle, current.TypeHandle)!;
                }
            }

            return key.Method;
        });
    }

    private static Func<T, CancellationToken, ValueTask> CreateHookDelegate<T>([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type type, MethodInfo method)
    {
        var parameters = method.GetParameters();
        var declaredOnOpenGeneric = method.DeclaringType?.ContainsGenericParameters == true;
        return async (context, cancellationToken) =>
        {
            object?[] args;
            object? instance = method.IsStatic ? null : Activator.CreateInstance(type);

            // A hook declared on an open generic class (e.g. [Before(Class)] on Base<T>) cannot be
            // invoked as-is; bind it to the closed type of the class being run, as the source
            // generator does.
            var targetMethod = declaredOnOpenGeneric
                ? CloseOpenGenericHookMethod(method, GetHookContextClassType(context))
                : method;

            if (parameters.Length == 0)
            {
                args = [];
            }
            else if (parameters.Length == 1)
            {
                if (parameters[0].ParameterType == typeof(CancellationToken))
                {
                    args = [cancellationToken];
                }
                else
                {
                    args = [context];
                }
            }
            else if (parameters.Length == 2)
            {
                args = [context, cancellationToken];
            }
            else
            {
                throw new InvalidOperationException($"Hook method {method.Name} has invalid parameters");
            }

            var result = targetMethod.Invoke(instance, args);

            if (result is Task task)
            {
                await task;
            }
            else if (result is ValueTask valueTask)
            {
                await valueTask;
            }
        };
    }

    /// <summary>
    /// Extracts the HookExecutor from method attributes, or returns DefaultHookExecutor if not found
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Attribute type reflection is required for hook executor discovery")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Hook executor types are determined at runtime from attributes")]
    private static IHookExecutor GetHookExecutor(MethodInfo method)
    {
        // Look for HookExecutorAttribute on the method
        var hookExecutorAttr = method.GetCustomAttributes(true)
            .FirstOrDefault(a => a.GetType().Name == "HookExecutorAttribute" ||
                                a.GetType().BaseType?.Name == "HookExecutorAttribute");

        if (hookExecutorAttr != null)
        {
            // Get the HookExecutorType property
            var hookExecutorTypeProperty = hookExecutorAttr.GetType().GetProperty("HookExecutorType");
            if (hookExecutorTypeProperty != null)
            {
                var executorType = hookExecutorTypeProperty.GetValue(hookExecutorAttr) as Type;
                if (executorType != null)
                {
                    try
                    {
                        // Instantiate the executor
                        var executor = Activator.CreateInstance(executorType) as IHookExecutor;
                        if (executor != null)
                        {
                            return executor;
                        }
                    }
                    catch
                    {
                        // Fall back to default if instantiation fails
                    }
                }
            }
        }

        // Share the same sentinel singleton as source-gen so the precedence check in
        // HookMethod.ResolveEffectiveExecutor (ReferenceEquals DefaultExecutor.Instance)
        // recognizes this as "no explicit executor" and lets TestContext.CustomHookExecutor
        // fill in via SetHookExecutor (#2666).
        return DefaultExecutor.Instance;
    }
}
