using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using TUnit.Core.Helpers;

namespace TUnit.Core;

/// <summary>
/// Provides test data from a method, property, or field on the specified type <typeparamref name="T"/>.
/// </summary>
/// <typeparam name="T">The type containing the data source member.</typeparam>
/// <param name="methodNameProvidingDataSource">The name of the method, property, or field that provides the test data.</param>
/// <example>
/// <code>
/// [Test]
/// [MethodDataSource&lt;TestDataProvider&gt;(nameof(TestDataProvider.GetTestCases))]
/// public void MyTest(int input, string expected) { }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class | AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = true)]
public class MethodDataSourceAttribute<
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods)]
T>(string methodNameProvidingDataSource)
    : MethodDataSourceAttribute(typeof(T), methodNameProvidingDataSource);

/// <summary>
/// Provides test data from a method, property, or field in the test class or a specified type.
/// </summary>
/// <remarks>
/// <para>
/// The data source can be a method, property, or field that returns test data.
/// Supported return types include single values, <see cref="IEnumerable{T}"/>, <see cref="IAsyncEnumerable{T}"/>,
/// <see cref="Task{T}"/>, tuples, and arrays.
/// </para>
/// <para>
/// When no class type is specified, the data source is looked up in the test class itself.
/// Both static and instance members are supported.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// // Using a method in the same class
/// [Test]
/// [MethodDataSource(nameof(GetTestData))]
/// public void MyTest(int value, string name) { }
///
/// public static IEnumerable&lt;(int, string)&gt; GetTestData()
/// {
///     yield return (1, "one");
///     yield return (2, "two");
/// }
///
/// // Using a method in another class
/// [Test]
/// [MethodDataSource(typeof(SharedData), nameof(SharedData.GetValues))]
/// public void MyTest(string value) { }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class | AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = true)]
public class MethodDataSourceAttribute : Attribute, IDataSourceAttribute
{
    internal const BindingFlags BindingFlags = System.Reflection.BindingFlags.Public
        | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Static
        | System.Reflection.BindingFlags.Instance
        | System.Reflection.BindingFlags.FlattenHierarchy;

    /// <summary>
    /// Gets the type containing the data source member, or <c>null</c> if the data source is in the test class itself.
    /// </summary>
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods)]
    public Type? ClassProvidingDataSource { get; }

    /// <summary>
    /// Gets the name of the method, property, or field that provides the test data.
    /// </summary>
    public string MethodNameProvidingDataSource { get; }

    /// <summary>
    /// Gets or sets an AOT-safe factory function that provides test data without reflection.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This property is <strong>automatically populated by the TUnit source generator</strong> at compile time
    /// and is not intended to be set manually in attribute syntax. Because C# attributes only support
    /// literal values as arguments, a <see cref="Func{T,TResult}"/> cannot be assigned in an attribute
    /// declaration.
    /// </para>
    /// <para>
    /// When the source generator processes a <c>[MethodDataSource]</c> attribute, it emits code that
    /// sets this property to a generated delegate that invokes the named method directly — bypassing
    /// reflection and enabling compatibility with Native AOT and IL trimming.
    /// </para>
    /// </remarks>
    public Func<DataGeneratorMetadata, IAsyncEnumerable<Func<Task<object?[]?>>>>? Factory { get; set; }

    // Configured only by GenericClassRowPartition.ConfigureInferredSource for generated code.
    internal bool FilterClassRows { get; set; }

    internal Type[]? InferredClassTypeArguments { get; set; }

    /// <summary>
    /// Gets or sets the arguments to pass to the data source method.
    /// Use this when the data source method requires parameters.
    /// </summary>
    public object?[] Arguments { get; set; } = [];

    /// <inheritdoc />
    public bool SkipIfEmpty { get; set; }

    /// <inheritdoc />
    public bool DeferEnumeration { get; set; }

    public MethodDataSourceAttribute(string methodNameProvidingDataSource)
    {
        if (methodNameProvidingDataSource is null or { Length: < 1 })
        {
            throw new ArgumentException("No method name was provided");
        }

        MethodNameProvidingDataSource = methodNameProvidingDataSource;
    }

    public MethodDataSourceAttribute(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods)]
        Type classProvidingDataSource,
        string methodNameProvidingDataSource)
    {
        if (methodNameProvidingDataSource is null or { Length: < 1 })
        {
            throw new ArgumentException("No method name was provided");
        }

        ClassProvidingDataSource = classProvidingDataSource ?? throw new ArgumentNullException(nameof(classProvidingDataSource), "No class type was provided");
        MethodNameProvidingDataSource = methodNameProvidingDataSource;
    }

    /// <summary>
    /// Creates an <see cref="InstanceMethodDataSourceAttribute"/> copy of this attribute, preserving all
    /// user-settable state. Used by reflection-mode discovery to mirror the conversion the source generator
    /// performs at compile time for data sources that target instance members.
    /// <see cref="Factory"/> is intentionally not copied: it is only populated by the source generator,
    /// so it is always null on attributes discovered via reflection.
    /// </summary>
    internal InstanceMethodDataSourceAttribute ToInstanceVariant()
    {
        var converted = ClassProvidingDataSource is { } classProvidingDataSource
            ? new InstanceMethodDataSourceAttribute(classProvidingDataSource, MethodNameProvidingDataSource)
            : new InstanceMethodDataSourceAttribute(MethodNameProvidingDataSource);

        converted.Arguments = Arguments;
        converted.SkipIfEmpty = SkipIfEmpty;
        converted.DeferEnumeration = DeferEnumeration;
        converted.FilterClassRows = FilterClassRows;
        converted.InferredClassTypeArguments = InferredClassTypeArguments;

        return converted;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Method data sources require runtime discovery. AOT users should use Factory property.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Method data sources require runtime discovery. AOT users should use Factory property.")]
    public async IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata dataGeneratorMetadata)
    {
        if (Factory != null)
        {
            var factoryYieldedAny = false;
            await foreach (var func in Factory(dataGeneratorMetadata))
            {
                factoryYieldedAny = true;
                if (FilterClassRows)
                {
                    var row = await func().ConfigureAwait(false);
                    if (row is null)
                    {
                        continue;
                    }

                    row = GenericClassRowPartition.EvaluateWrappedFactory(row);
                    if (ClassProvidingDataSource is null || GenericClassRowPartition.HasNonNullValues(row))
                    {
                        // Reuse the value evaluated for filtering only once. Later method rows and
                        // repetitions must call the source factory for fresh constructor data.
                        yield return new EvaluatedDataRow(row, func).FetchAsync;
                    }
                }
                else
                {
                    yield return func;
                }
            }

            // An empty source runs the test once with no arguments, like NoDataSource (#2862), unless
            // SkipIfEmpty is set. Same rule as the reflection path below, so both modes agree (#7092).
            if (!factoryYieldedAny && !SkipIfEmpty && !FilterClassRows)
            {
                yield return static () => Task.FromResult<object?[]?>([]);
            }

            yield break;
        }

        // A parameterless test method has no members to generate. That is valid, so don't throw:
        // the source-generated Factory above never needs them either.
        var membersToGenerate = dataGeneratorMetadata.MembersToGenerate;
        var item1 = membersToGenerate.Length > 0 ? membersToGenerate[0] : null;

        var targetType = ClassProvidingDataSource
            ?? (item1 as PropertyMetadata)?.ClassMetadata.Type
            ?? TestClassTypeHelper.GetTestClassType(dataGeneratorMetadata);

        // If we have a test class instance and no explicit class was provided,
        // use the instance's actual type (which will be the constructed generic type)
        // Skip PlaceholderInstance as it's used during discovery when the actual instance isn't created yet
        if (ClassProvidingDataSource == null
            && dataGeneratorMetadata.TestClassInstance != null
            && dataGeneratorMetadata.TestClassInstance is not PlaceholderInstance)
        {
            targetType = dataGeneratorMetadata.TestClassInstance.GetType();
        }

        // If the target type is abstract or interface, we can't create an instance of it.
        // Fall back to the test class type which should be concrete.
        // BUT: Don't override if ClassProvidingDataSource was explicitly provided, even if it's a static class
        // (static classes are abstract in IL but contain static members we can invoke)
        if (ClassProvidingDataSource == null && targetType != null && (targetType.IsAbstract || targetType.IsInterface))
        {
            var testClassType = TestClassTypeHelper.GetTestClassType(dataGeneratorMetadata);
            if (testClassType != null && !testClassType.IsAbstract && !testClassType.IsInterface)
            {
                targetType = testClassType;
            }
        }
        
        if (targetType == null)
        {
            throw new InvalidOperationException($"Could not determine target type for method '{MethodNameProvidingDataSource}'. This may occur during static property initialization without a test context.");
        }

        // Try to find a method first.
        var methodInfo = ResolveDataSourceMethod(targetType)
            ?? targetType.GetMethod(MethodNameProvidingDataSource, BindingFlags);

        object? methodResult;

        if (methodInfo != null)
        {
            // Determine if it's an instance method
            object? instance = null;
            if (!methodInfo.IsStatic)
            {
                instance = await GetOrCreateInstanceAsync(dataGeneratorMetadata, targetType);
            }

            methodResult = methodInfo.Invoke(instance, BuildInvokeArgs(methodInfo, Arguments));
        }
        else
        {
            // Try to find a property or field
            var propertyInfo = targetType.GetProperty(MethodNameProvidingDataSource, BindingFlags);
            var fieldInfo = targetType.GetField(MethodNameProvidingDataSource, BindingFlags);

            if (propertyInfo != null)
            {
                // Determine if it's an instance property
                object? instance = null;
                if (propertyInfo.GetMethod?.IsStatic != true)
                {
                    instance = await GetOrCreateInstanceAsync(dataGeneratorMetadata, targetType);
                }

                methodResult = propertyInfo.GetValue(instance);
            }
            else if (fieldInfo != null)
            {
                // Determine if it's an instance field
                object? instance = null;
                if (!fieldInfo.IsStatic)
                {
                    instance = await GetOrCreateInstanceAsync(dataGeneratorMetadata, targetType);
                }

                methodResult = fieldInfo.GetValue(instance);
            }
            else
            {
                throw new InvalidOperationException(
                    $"Method, property, or field '{MethodNameProvidingDataSource}' not found in class '{targetType.Name}' with the specified arguments.");
            }
        }

        var hasAnyItems = false;
        if (methodResult is not null)
        {
            await foreach (var row in GetRowsFromRuntimeValueAsync(methodResult, dataGeneratorMetadata))
            {
                hasAnyItems = true;
                yield return row;
            }
        }

        // If the source was null or empty, yield one empty result like NoDataSource does
        // unless SkipIfEmpty is true, in which case we yield nothing (test will be skipped)
        if (!hasAnyItems && !SkipIfEmpty && !FilterClassRows)
        {
            yield return () => Task.FromResult<object?[]?>([]);
        }
    }

    /// <summary>
    /// Turns a data source's value into rows by its runtime type: an <see cref="IAsyncEnumerable{T}"/>, a
    /// <see cref="Task{TResult}"/> or <see cref="ValueTask{TResult}"/> (awaited, then treated like its result), an
    /// <see cref="System.Collections.IEnumerable"/> other than a string or tuple (one row per item), or a single row.
    /// Used by the reflection fallback above and by the source-generated factory for a field, or a private or protected
    /// property, whose declared type does not say which of these it holds, so both read such a member the same way.
    /// Resultless Task and ValueTask sources are awaited and yield one row containing null.
    /// An empty source or a generic task with a null result yields nothing; the caller decides whether that becomes an empty row.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Method data sources require runtime discovery. AOT users should use Factory property.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Method data sources require runtime discovery. AOT users should use Factory property.")]
    internal static async IAsyncEnumerable<Func<Task<object?[]?>>> GetRowsFromRuntimeValueAsync(object methodResult, DataGeneratorMetadata dataGeneratorMetadata)
    {
        // A resultless source still supplies one null-valued row, after completion.
        if (methodResult is ValueTask valueTask)
        {
            await valueTask.ConfigureAwait(false);
            yield return static () => Task.FromResult<object?[]?>([null]);
            yield break;
        }

        // ValueTask<T> is neither a Task nor an IEnumerable, so normalise it to Task<T> and let
        // the Task branch below await it, as the source-generated Factory does.
        if (TryConvertValueTaskToTask(methodResult) is { } valueTaskAsTask)
        {
            methodResult = valueTaskAsTask;
        }

        // Compute paramTypes once to avoid repeated LINQ allocations
        // Use MembersToGenerate which contains the correct parameters for this data generator type
        // (constructor params for class-level, method params for method-level)
        var paramTypes = GetMemberTypes(dataGeneratorMetadata.MembersToGenerate);
        var genericTupleParameter = GetSingleErasedGenericTupleParameter(dataGeneratorMetadata.MembersToGenerate);

        object?[] ToRow(object? item)
        {
            // Property injection consumes a value, not the invoker's flattened argument boxes.
            if (dataGeneratorMetadata.MembersToGenerate is [PropertyMetadata property]
                && TupleHelper.IsTupleType(property.Type))
            {
                item = DataSourceHelpers.InvokeIfFunc(item);
                if (DataSourceHelpers.IsTuple(item))
                {
                    return [item];
                }
            }

            // Retain nested value tuples, or all reference-tuple elements, until binding.
            if (genericTupleParameter is not null)
            {
                item = DataSourceHelpers.InvokeIfFunc(item);
                if (DataSourceHelpers.IsTuple(item))
                {
                    return DataSourceHelpers.ShouldFlattenErasedTuple(item!, genericTupleParameter)
                        ? DataSourceHelpers.UnwrapTupleAot(item)
                        : [item];
                }

                // Invoke only the outer factory, matching ToObjectArrayWithTypes.
                return item is object?[] array && item.GetType() == typeof(object[])
                    ? array
                    : [item];
            }

            return item.ToObjectArrayWithTypes(paramTypes);
        }

        // If it's IAsyncEnumerable, handle it specially
        if (IsAsyncEnumerable(methodResult.GetType()))
        {
            await foreach (var item in ConvertToAsyncEnumerable(methodResult))
            {
                yield return async () =>
                {
                    return await Task.FromResult<object?[]?>(ToRow(item));
                };
            }
        }
        // If it's Task<IEnumerable>
        else if (methodResult is Task task)
        {
            await task.ConfigureAwait(false);
            var taskResult = GetTaskResult(task);
            if (taskResult is null && GetTaskResultType(task.GetType()) is { } resultType
                && resultType.FullName != "System.Threading.Tasks.VoidTaskResult")
            {
                yield break;
            }

            if (taskResult is System.Collections.IEnumerable enumerable and not string && !DataSourceHelpers.IsTuple(taskResult))
            {
                foreach (var item in enumerable)
                {
                    yield return async () =>
                    {
                        return await Task.FromResult<object?[]?>(ToRow(item));
                    };
                }
            }
            else
            {
                yield return async () =>
                {
                    return await Task.FromResult<object?[]?>(ToRow(taskResult));
                };
            }
        }
        // Regular IEnumerable - but check if it's a tuple first
        // Tuples implement IEnumerable but should be treated as single values
        else if (methodResult is System.Collections.IEnumerable enumerable and not string && !DataSourceHelpers.IsTuple(methodResult))
        {
            foreach (var item in enumerable)
            {
                yield return () => Task.FromResult<object?[]?>(ToRow(item));
            }
        }
        else
        {
            yield return async () =>
            {
                return await Task.FromResult<object?[]?>(ToRow(methodResult));
            };
        }
    }

    /// <summary>
    /// The declared type of one row of a data source member of type <paramref name="memberType"/>, read the way
    /// <see cref="GetRowsFromRuntimeValueAsync"/> reads its value: a <c>Task</c> or <c>ValueTask</c> is unwrapped; an
    /// <c>IAsyncEnumerable&lt;X&gt;</c>, an array of <c>X</c> or an <c>IEnumerable&lt;X&gt;</c> other than a string
    /// yields rows of <c>X</c>; any other value, such as a string or a tuple, is a single row. A <c>Func&lt;X&gt;</c>
    /// row is unwrapped, then one <c>TestDataRow&lt;X&gt;</c> and one <c>Func&lt;X&gt;</c> inside it. Null for <c>object[]</c> rows and non-generic sequences, whose element types are unknown.
    /// Reflection discovery uses it to infer a generic class's type arguments from a member it cannot read yet
    /// (#7208). Keep it in step with <see cref="GetRowsFromRuntimeValueAsync"/>; MethodDataSourceDeclaredRowTypeTests
    /// checks the two against each other.
    /// </summary>
    // Callers that do not consume spread metadata retain the original array type.
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Reflection mode requires dynamic access to data source members")]
    internal static Type? GetDeclaredRowType(Type memberType)
        => GetDeclaredRowTypeCore(memberType, out _, out _, normalizeReferenceArray: false);

    // Keep the spread shape alongside the element type: unlike a scalar row, a wrapped reference array
    // can supply more than one required method parameter.
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Reflection mode requires dynamic access to data source members")]
    internal static Type? GetDeclaredRowType(Type memberType, out bool spreadsReferenceArray)
        => GetDeclaredRowType(memberType, out spreadsReferenceArray, out _);

    // Tuple inference must not consume a nested wrapper after the reader already removed one.
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Reflection mode requires dynamic access to data source members")]
    internal static Type? GetDeclaredRowType(Type memberType, out bool spreadsReferenceArray, out bool rowWrapperRemoved)
        => GetDeclaredRowTypeCore(memberType, out spreadsReferenceArray, out rowWrapperRemoved, normalizeReferenceArray: true);

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Reflection mode requires dynamic access to data source members")]
    private static Type? GetDeclaredRowTypeCore(Type memberType, out bool spreadsReferenceArray, out bool rowWrapperRemoved, bool normalizeReferenceArray)
    {
        rowWrapperRemoved = false;
        spreadsReferenceArray = false;
        if (memberType == typeof(Task) || memberType == typeof(ValueTask))
        {
            return null;
        }

        var awaited = false;
        if (memberType.IsGenericType
            && (memberType.GetGenericTypeDefinition() == typeof(Task<>) || memberType.GetGenericTypeDefinition() == typeof(ValueTask<>)))
        {
            memberType = memberType.GetGenericArguments()[0];
            awaited = true;
        }

        Type? rowType;
        if (memberType == typeof(string))
        {
            rowType = memberType;
        }
        else if (!awaited && GetSequenceElementType(memberType, typeof(IAsyncEnumerable<>)) is { } asyncElementType)
        {
            // An awaited IAsyncEnumerable is not enumerated by invocation, so only a direct one yields rows
            rowType = asyncElementType;
        }
        else if (memberType.IsArray)
        {
            rowType = memberType.GetElementType();
        }
        else if (GetSequenceElementType(memberType, typeof(IEnumerable<>)) is { } elementType)
        {
            rowType = elementType;
        }
        else if (typeof(System.Collections.IEnumerable).IsAssignableFrom(memberType))
        {
            return null;
        }
        else
        {
            rowType = memberType;
        }

        // Peel only the layers the row reader removes: DataSourceHelpers.ToObjectArray invokes one outer Func, then
        // TestDataRowUnwrapper.UnwrapArray strips one TestDataRow and invokes one Func inside it
        rowType = UnwrapFunc(rowType);
        if (rowType != null && TestDataRowUnwrapper.GetInnerDataType(rowType) is { } rowData)
        {
            rowWrapperRemoved = true;
            rowType = UnwrapFunc(rowData);
            // UnwrapArray spreads reference arrays through object[] covariance.
            if (normalizeReferenceArray && rowType is { IsArray: true } && rowType.Name.EndsWith("[]", StringComparison.Ordinal) && rowType.GetElementType() is { IsValueType: false, IsPointer: false } elementType)
            {
                rowType = elementType;
                spreadsReferenceArray = true;
            }
        }

        return rowType == null || !spreadsReferenceArray && rowType == typeof(object[]) || spreadsReferenceArray && rowType == typeof(object) ? null : rowType;
    }

    private static Type? UnwrapFunc(Type? type) =>
        type is { IsGenericType: true } && type.GetGenericTypeDefinition() == typeof(Func<>)
            ? type.GetGenericArguments()[0]
            : type;

    /// <summary>
    /// <c>X</c> when <paramref name="type"/> is or implements <paramref name="sequenceDefinition"/> of <c>X</c>
    /// (<c>IEnumerable&lt;&gt;</c> or <c>IAsyncEnumerable&lt;&gt;</c>), otherwise null.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Reflection mode requires dynamic access to data source members")]
    private static Type? GetSequenceElementType(Type type, Type sequenceDefinition)
    {
        if (type.IsGenericType && type.GetGenericTypeDefinition() == sequenceDefinition)
        {
            return type.GetGenericArguments()[0];
        }

        foreach (var implemented in type.GetInterfaces())
        {
            if (implemented.IsGenericType && implemented.GetGenericTypeDefinition() == sequenceDefinition)
            {
                return implemented.GetGenericArguments()[0];
            }
        }

        return null;
    }

    /// <summary>
    /// The declared type of the member this source reads on <paramref name="targetType"/>: the return type of the
    /// method overload <see cref="GetDataRowsAsync"/> invokes, else the property or field type. Null when no such
    /// member exists or lookup is ambiguous. Reflection discovery uses it to infer a generic class's type arguments before reading the
    /// member, so it resolves the member exactly as invocation does.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Method data sources require runtime discovery. AOT users should use Factory property.")]
    internal Type? GetDeclaredMemberType([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicFields)] Type targetType)
    {
        try
        {
            var methodInfo = ResolveDataSourceMethod(targetType)
                ?? targetType.GetMethod(MethodNameProvidingDataSource, BindingFlags);

            return methodInfo?.ReturnType
                ?? targetType.GetProperty(MethodNameProvidingDataSource, BindingFlags)?.PropertyType
                ?? targetType.GetField(MethodNameProvidingDataSource, BindingFlags)?.FieldType;
        }
        catch (AmbiguousMatchException)
        {
            // An ambiguous source declares no usable row type. Its eventual read reports the failure.
            return null;
        }
    }

    // Resolves the data-source method overload that best matches the supplied Arguments.
    //
    // When every argument is non-null we know its runtime type, so we delegate to the runtime
    // binder via Type.GetMethod(name, flags, binder, types, modifiers). The binder applies normal
    // overload-resolution rules (most-specific match wins), which both honours the derived-type /
    // interface widening this fix intends AND disambiguates competing overloads such as
    // GetData(object) vs GetData(string) — where a plain IsAssignableFrom scan would match both and
    // throw on SingleOrDefault.
    //
    // When an argument is null, or the binder finds no exact-arity match, the overloads are scored
    // the way the source generator scores them (ScoreArguments):
    // a null needs a reference or Nullable<T> parameter, other arguments may use numeric widening,
    // missing trailing parameters must be optional or a CancellationToken, and exact-count overloads and
    // exact argument types rank higher. Ties prefer more specific supplied parameter types, then the
    // first declaration, as in the generator. If none match, use the caller's name-only lookup.
    //
    // With zero arguments the empty Type[] flows through the same binder path and selects the
    // parameterless overload directly — including when the name is shared with other-arity
    // overloads, which the caller's name-only GetMethod(name, flags) would reject as ambiguous
    // with an AmbiguousMatchException.
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Method data sources require runtime discovery. AOT users should use Factory property.")]
    private MethodInfo? ResolveDataSourceMethod([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods)] Type targetType)
    {
        var arguments = Arguments;

        // For zero arguments this produces an empty Type[], which the binder GetMethod overload
        // resolves to the parameterless overload — even when other-arity overloads share the name.
        // (The plain name-only GetMethod(name, flags) cannot: it returns null on an ambiguous name.)
        var argumentTypes = new Type[arguments.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            var argumentType = arguments[i]?.GetType();
            if (argumentType is null)
            {
                // A null argument has no runtime type the binder can match on.
                return ResolveDataSourceMethodByScore(targetType, arguments);
            }

            argumentTypes[i] = argumentType;
        }

        // Let the runtime binder pick the best overload for these exact argument types.
        // Ambiguous matches surface as AmbiguousMatchException (genuinely ambiguous code),
        // never as the spurious SingleOrDefault throw the old scan produced.
        // Generic method definitions are skipped: the Arguments cannot supply their type arguments, so
        // IEnumerable<int> Rows() is used rather than an ambiguous match with IEnumerable<T> Rows<T>(),
        // as the source generator does.
#if NET
        var resolvedMethod = targetType.GetMethod(MethodNameProvidingDataSource, genericParameterCount: 0, BindingFlags, binder: null, argumentTypes, modifiers: null);
#else
        List<MethodBase>? candidates = null;
        foreach (var method in targetType.GetMethods(BindingFlags))
        {
            if (method.Name == MethodNameProvidingDataSource && !method.IsGenericMethodDefinition)
            {
                (candidates ??= []).Add(method);
            }
        }

        var resolvedMethod = candidates is null
            ? null
            : (MethodInfo?)Type.DefaultBinder.SelectMethod(BindingFlags, candidates.ToArray(), argumentTypes, modifiers: null);
#endif
        // The binder requires exact arity. Match omitted optional and CancellationToken parameters
        // with the same scoring used for null arguments and by the source generator.
        return resolvedMethod ?? ResolveDataSourceMethodByScore(targetType, arguments);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Method data sources require runtime discovery. AOT users should use Factory property.")]
    private MethodInfo? ResolveDataSourceMethodByScore([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods)] Type targetType, object?[] arguments)
    {
        var bestScore = -1;
        MethodInfo? best = null;
        foreach (var method in targetType.GetMethods(BindingFlags))
        {
            if (method.Name != MethodNameProvidingDataSource || method.IsGenericMethodDefinition)
            {
                continue;
            }

            var parameters = method.GetParameters();
            var score = ScoreArguments(parameters, arguments);
            if (score > bestScore
                || (score == bestScore && score >= 0 && IsMoreSpecific(parameters, best!.GetParameters(), arguments.Length)))
            {
                bestScore = score;
                best = method;
            }
        }

        // Keep the first declaration on an otherwise equal tie, just as the source generator does.
        return best;
    }

    private static bool IsMoreSpecific(ParameterInfo[] candidate, ParameterInfo[] other, int argumentCount)
    {
        // Only called for overloads that ScoreArguments accepted, and it rejects any overload with fewer
        // parameters than arguments, so both have at least argumentCount parameters. Check it anyway, as the
        // generator's IsMoreSpecificDataSourceOverload does, so a broken invariant cannot index past the end.
        if (argumentCount > candidate.Length || argumentCount > other.Length)
        {
            return false;
        }

        var anyDifferent = false;
        for (var i = 0; i < argumentCount; i++)
        {
            var candidateType = candidate[i].ParameterType;
            var otherType = other[i].ParameterType;
            if (candidateType == otherType)
            {
                continue;
            }

            var candidateNullable = Nullable.GetUnderlyingType(candidateType);
            var otherNullable = Nullable.GetUnderlyingType(otherType);
            var otherUnderlying = otherNullable ?? otherType;
            // Specificity compares parameter types, not boxed argument conversions. Nullable numeric
            // conversions are lifted, and decimal conversions count even though Invoke cannot widen to decimal.
            var numericSource = candidateNullable ?? candidateType;
            var hasNumericConversion = (candidateNullable is null || otherNullable is not null)
                && (IsNumericWidening(numericSource, otherUnderlying)
                    || (otherUnderlying == typeof(decimal) && !numericSource.IsEnum
                        && Type.GetTypeCode(numericSource) is TypeCode.SByte or TypeCode.Byte
                            or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Char or TypeCode.Int32
                            or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64));
            if (!otherType.IsAssignableFrom(candidateType)
                && candidateType != otherUnderlying
                && !hasNumericConversion)
            {
                return false;
            }

            anyDifferent = true;
        }

        return anyDifferent;
    }

    /// <summary>
    /// Scores how well a method accepts <paramref name="arguments"/>, as the source generator's
    /// <c>ScoreDataSourceOverload</c> does: -1 when it cannot be called with them, otherwise higher for exact
    /// argument types. An overload with one parameter per argument outranks one that needs missing optional or
    /// <see cref="CancellationToken"/> parameters filled in by <see cref="BuildInvokeArgs"/>.
    /// </summary>
    private static int ScoreArguments(ParameterInfo[] parameters, object?[] arguments)
    {
        if (arguments.Length > parameters.Length)
        {
            return -1;
        }

        // Each argument adds at most 2, so this base puts every exact-count overload above every other one
        var score = arguments.Length == parameters.Length ? 2 * arguments.Length + 1 : 0;
        for (var i = 0; i < parameters.Length; i++)
        {
            var parameterType = parameters[i].ParameterType;
            if (i >= arguments.Length)
            {
                if (!parameters[i].HasDefaultValue && parameterType != typeof(CancellationToken))
                {
                    return -1;
                }

                continue;
            }

            if (arguments[i] is not { } argument)
            {
                if (parameterType.IsValueType && Nullable.GetUnderlyingType(parameterType) is null)
                {
                    return -1;
                }

                continue;
            }

            var argumentType = argument.GetType();
            var underlyingParameterType = Nullable.GetUnderlyingType(parameterType) ?? parameterType;
            if (argumentType == parameterType)
            {
                score += 2;
            }
            else if (parameterType.IsInstanceOfType(argument)
                     || argumentType == underlyingParameterType
                     || IsNumericWidening(argumentType, parameterType))
            {
                score += 1;
            }
            else
            {
                return -1;
            }
        }

        return score;
    }

    // The implicit numeric conversions C# allows, except to decimal, which MethodInfo.Invoke cannot apply.
    // Invoke cannot widen into Nullable<T> either (an int argument for a long? parameter throws), so callers
    // pass the parameter type itself, not its underlying type.
    private static bool IsNumericWidening(Type from, Type to)
    {
        var target = Type.GetTypeCode(to);
        return Type.GetTypeCode(from) switch
        {
            TypeCode.SByte => target is TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64 or TypeCode.Single or TypeCode.Double,
            TypeCode.Byte => target is TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double,
            TypeCode.Int16 => target is TypeCode.Int32 or TypeCode.Int64 or TypeCode.Single or TypeCode.Double,
            TypeCode.UInt16 => target is TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double,
            TypeCode.Char => target is TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double,
            TypeCode.Int32 => target is TypeCode.Int64 or TypeCode.Single or TypeCode.Double,
            TypeCode.UInt32 => target is TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double,
            TypeCode.Int64 or TypeCode.UInt64 => target is TypeCode.Single or TypeCode.Double,
            TypeCode.Single => target is TypeCode.Double,
            _ => false
        } && !to.IsEnum && !from.IsEnum;
    }

    // MethodInfo.Invoke does not auto-fill optional parameters the way a C# call site does.
    private static object?[] BuildInvokeArgs(MethodInfo methodInfo, object?[] suppliedArguments)
    {
        var parameters = methodInfo.GetParameters();
        if (parameters.Length <= suppliedArguments.Length)
        {
            // Exact match passes through; surplus supplied args are left to Invoke to surface as a mismatch.
            return suppliedArguments;
        }

        var args = new object?[parameters.Length];
        Array.Copy(suppliedArguments, args, suppliedArguments.Length);
        for (var i = suppliedArguments.Length; i < parameters.Length; i++)
        {
            var p = parameters[i];
            if (p.HasDefaultValue)
            {
                args[i] = Type.Missing;
            }
            else if (p.ParameterType == typeof(CancellationToken))
            {
                args[i] = CancellationToken.None;
            }
            else
            {
                // Required param missing — fall back so Invoke surfaces the original mismatch.
                return suppliedArguments;
            }
        }
        return args;
    }

    private static ParameterMetadata? GetSingleErasedGenericTupleParameter(IMemberMetadata[]? members)
    {
        ParameterMetadata? dataParameter = null;
        foreach (var member in members ?? [])
        {
            if (member is not ParameterMetadata parameter)
            {
                return null;
            }

            if (parameter.Type == typeof(CancellationToken))
            {
                continue;
            }

            if (dataParameter is not null)
            {
                return null;
            }

            dataParameter = parameter;
        }

        return dataParameter is not null && DataSourceHelpers.IsErasedGenericTupleParameter(dataParameter)
            ? dataParameter
            : null;
    }

    private static Type[]? GetMemberTypes(IMemberMetadata[]? members)
    {
        if (members == null || members.Length == 0)
        {
            return null;
        }

        var types = new Type[members.Length];
        for (var i = 0; i < members.Length; i++)
        {
            types[i] = members[i] switch
            {
                ParameterMetadata param => param.Type,
                PropertyMetadata prop => prop.Type,
                _ => throw new InvalidOperationException(
                    $"Unexpected member metadata type {members[i].GetType().Name} in GetMemberTypes")
            };
        }
        return types;
    }

    private static readonly ConcurrentDictionary<Type, bool> IsAsyncEnumerableCache = new();

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "The 'type' parameter is annotated with DynamicallyAccessedMemberTypes.Interfaces, so its interfaces are preserved; the closure-free factory only forwards that same Type instance.")]
    private static bool IsAsyncEnumerable([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)] Type type)
    {
        // Cache per-type: GetInterfaces() allocates an array on every call and the
        // result is invariant for a given Type. GetOrAdd with a static (closure-free)
        // factory ensures concurrent callers don't each run the interface scan.
        return IsAsyncEnumerableCache.GetOrAdd(type, static t =>
        {
            foreach (var i in t.GetInterfaces())
            {
                if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>))
                {
                    return true;
                }
            }

            return false;
        });
    }

    // One adapter per concrete source type. Building it costs a MakeGenericMethod and a delegate
    // creation; using it costs an interface-dispatched await foreach, so enumerating a row no
    // longer goes through MethodInfo.Invoke for MoveNextAsync and PropertyInfo.GetValue for
    // Current, twice for every row the source yields.
    private static readonly ConcurrentDictionary<Type, Func<object, CancellationToken, IAsyncEnumerable<object?>>> AsyncEnumerableAdapters = new();

    private static IAsyncEnumerable<object?> ConvertToAsyncEnumerable(object asyncEnumerable, CancellationToken cancellationToken = default)
    {
#if NET
        // Nothing references EnumerateAsObjects<T> statically, so Native AOT compiles no
        // instantiation of it for a value-type T and MakeGenericMethod would fail there. The
        // generated code reaches this through DataSourceFactories.FromRuntimeValue, which AOT
        // does run, so that platform keeps walking the enumerator reflectively.
        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            return EnumerateReflectively(asyncEnumerable, cancellationToken);
        }
#endif

        var adapter = AsyncEnumerableAdapters.GetOrAdd(
            asyncEnumerable.GetType(),
            static type => CreateAdapterOrFallBack(type, CreateDelegateAdapter));

        return adapter(asyncEnumerable, cancellationToken);
    }

    // The netstandard2.0 asset cannot ask RuntimeFeature whether dynamic code is supported, so on an
    // AOT-only runtime that consumes it (IL2CPP, Mono full AOT) the attempt itself is the probe. The
    // result is cached per source type and not once for the process, because such a runtime shares
    // code between reference-type elements and fails only for value types it did not precompile.
    internal static Func<object, CancellationToken, IAsyncEnumerable<object?>> CreateAdapterOrFallBack(
        Type sourceType,
        Func<Type, Func<object, CancellationToken, IAsyncEnumerable<object?>>> createAdapter)
    {
        try
        {
            var adapter = createAdapter(sourceType);

            // Missing code can also surface at the first call or, for an async iterator, only at
            // its first MoveNextAsync, so the probe enumerates once. EnumerateAsObjects<T> ends a
            // null source at once, so this runs no user code and completes synchronously.
            var probe = adapter(null!, CancellationToken.None).GetAsyncEnumerator();
            var moveNext = probe.MoveNextAsync();

            if (!moveNext.IsCompleted || moveNext.GetAwaiter().GetResult())
            {
                return EnumerateReflectively;
            }

            return adapter;
        }
        catch (Exception)
        {
            // Runtimes report missing code with different exception types. Nothing in the try runs
            // user code, so no failure of the data source itself can be swallowed here, and a type
            // that is not an IAsyncEnumerable<T> is reported by the walk as well.
            return EnumerateReflectively;
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection usage is documented. AOT-safe path available via Factory property")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Reflection usage is documented. AOT-safe path available via Factory property")]
    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Reflection usage is documented. AOT-safe path available via Factory property")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Dynamic code usage is documented. AOT-safe path available via Factory property")]
    internal static Func<object, CancellationToken, IAsyncEnumerable<object?>> CreateDelegateAdapter(Type type)
    {
        Type? elementType = null;

        foreach (var candidate in type.GetInterfaces())
        {
            if (candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>))
            {
                elementType = candidate.GetGenericArguments()[0];
                break;
            }
        }

        if (elementType is null)
        {
            throw new InvalidOperationException($"Type {type.Name} does not implement IAsyncEnumerable<T>");
        }

        // The trimmer resolves GetMethod with a constant name on a typeof and keeps the method, so the
        // lookup must stay in this form. It is made here rather than in a static field so that a
        // failure falls back to the reflective walk instead of failing this type's initializer, which
        // data sources that are not async run as well.
        var enumerateAsObjects = typeof(MethodDataSourceAttribute)
            .GetMethod(nameof(EnumerateAsObjects), BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{nameof(EnumerateAsObjects)} is missing.");

        return (Func<object, CancellationToken, IAsyncEnumerable<object?>>)enumerateAsObjects
            .MakeGenericMethod(elementType)
            .CreateDelegate(typeof(Func<object, CancellationToken, IAsyncEnumerable<object?>>));
    }

    // The reflective walk, for platforms that cannot construct a generic method at run time.
    // Unlike the version this replaces it disposes the enumerator in a finally, and through
    // IAsyncDisposable rather than a DisposeAsync looked up on the concrete type: a compiler
    // generated iterator implements IAsyncEnumerator<T> explicitly, so that lookup found nothing
    // and an enumeration abandoned part way through left the iterator's finally blocks unrun.
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection usage is documented. AOT-safe path available via Factory property")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Reflection usage is documented. AOT-safe path available via Factory property")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Reflection usage is documented. AOT-safe path available via Factory property")]
    internal static async IAsyncEnumerable<object?> EnumerateReflectively(
        object asyncEnumerable,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var type = asyncEnumerable.GetType();

        var asyncEnumerableInterface = type.GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>))
            ?? throw new InvalidOperationException($"Type {type.Name} does not implement IAsyncEnumerable<T>");

        var enumeratorMethod = asyncEnumerableInterface.GetMethod("GetAsyncEnumerator")
            ?? throw new InvalidOperationException($"Could not find GetAsyncEnumerator method on interface {asyncEnumerableInterface.Name}");

        var enumerator = enumeratorMethod.Invoke(asyncEnumerable, [cancellationToken])!;

        // IAsyncEnumerable<T>.GetAsyncEnumerator returns IAsyncEnumerator<T>, so the return type
        // is the closed enumerator interface for the very T picked above, without a
        // MakeGenericType this platform cannot do either. Searching the enumerator's own
        // interfaces instead would be a second, independent choice: an enumerator that
        // implements IAsyncEnumerator<T> for more than one T could be read through one that does
        // not match the IAsyncEnumerable<T> whose GetAsyncEnumerator produced it, and which of
        // them GetInterfaces returns first is not specified.
        var enumeratorInterface = enumeratorMethod.ReturnType;

        var moveNextMethod = enumeratorInterface.GetMethod("MoveNextAsync")
            ?? throw new InvalidOperationException($"Could not find MoveNextAsync method on interface {enumeratorInterface.Name}");
        var currentProperty = enumeratorInterface.GetProperty("Current")
            ?? throw new InvalidOperationException($"Could not find Current property on interface {enumeratorInterface.Name}");

        try
        {
            while (await ((ValueTask<bool>)moveNextMethod.Invoke(enumerator, null)!).ConfigureAwait(false))
            {
                yield return currentProperty.GetValue(enumerator);
            }
        }
        finally
        {
            await ((IAsyncDisposable)enumerator).DisposeAsync().ConfigureAwait(false);
        }
    }

    // Enumerates through IAsyncEnumerable<T> itself, so an explicitly implemented interface and a
    // struct enumerator both work, and the enumerator is disposed by await foreach.
    private static async IAsyncEnumerable<object?> EnumerateAsObjects<T>(
        object source,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Only the probe in CreateAdapterOrFallBack passes null: a real source is never null.
        if (source is null)
        {
            yield break;
        }

        await foreach (var item in ((IAsyncEnumerable<T>)source).WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            yield return item;
        }
    }

    private static readonly ConcurrentDictionary<Type, MethodInfo?> ValueTaskAsTaskMethodCache = new();

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "ValueTask<T>.AsTask is a public member of a framework type. AOT-safe path available via Factory property.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "ValueTask<T>.AsTask is a public member of a framework type. AOT-safe path available via Factory property.")]
    private static Task? TryConvertValueTaskToTask(object methodResult)
    {
        var asTaskMethod = ValueTaskAsTaskMethodCache.GetOrAdd(methodResult.GetType(), static type =>
            type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ValueTask<>)
                ? type.GetMethod(nameof(ValueTask<object>.AsTask), Type.EmptyTypes)
                : null);

        return asTaskMethod?.Invoke(methodResult, null) as Task;
    }

    private static Type? GetTaskResultType(Type taskType)
    {
        for (var current = taskType; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(Task<>))
            {
                return current.GetGenericArguments()[0];
            }
        }

        return null;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection usage is documented. AOT-safe path available via Factory property")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Reflection usage is documented. AOT-safe path available via Factory property")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Dynamic code usage is documented. AOT-safe path available via Factory property")]
    private static object? GetTaskResult(Task task)
    {
        var taskType = task.GetType();

        // Async Task methods and Task.CompletedTask can use Task<VoidTaskResult> internally.
        // That runtime implementation detail is not a data-source result.
        if (GetTaskResultType(taskType)?.FullName == "System.Threading.Tasks.VoidTaskResult")
        {
            return null;
        }

        if (taskType.IsGenericType)
        {
            var resultProperty = taskType.GetProperty("Result");
            return resultProperty?.GetValue(task);
        }

        return null;
    }

    /// <summary>
    /// Gets an existing test class instance or creates a new one.
    /// Uses InstanceFactory if available (which can perform property injection),
    /// otherwise falls back to Activator.CreateInstance.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection usage is documented. AOT-safe path available via Factory property")]
    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Reflection usage is documented. AOT-safe path available via Factory property")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Dynamic code usage is documented. AOT-safe path available via Factory property")]
    private static async Task<object?> GetOrCreateInstanceAsync(DataGeneratorMetadata metadata, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type targetType)
    {
        // First check if we have a valid test class instance
        var testClassInstance = metadata.TestClassInstance;
        if (testClassInstance is PlaceholderInstance)
        {
            testClassInstance = null;
        }

        if (testClassInstance != null && targetType.IsInstanceOfType(testClassInstance))
        {
            return testClassInstance;
        }

        // Try to use the InstanceFactory if available (which can perform property injection)
        if (metadata.InstanceFactory != null)
        {
            return await metadata.InstanceFactory(targetType);
        }

        // Fall back to creating a bare instance
        return Activator.CreateInstance(targetType);
    }
}
