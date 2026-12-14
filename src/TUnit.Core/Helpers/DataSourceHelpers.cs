using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using TUnit.Core.Interfaces;
using TUnit.Core.PropertyInjection;

namespace TUnit.Core.Helpers;

/// <summary>
/// AOT-compatible helper methods for data source processing
/// </summary>
public static class DataSourceHelpers
{
    internal static bool IsErasedGenericTupleParameter(ParameterMetadata parameter)
        => parameter.Type == typeof(object)
            && parameter.TypeInfo is ConstructedGeneric generic
            && generic.GenericDefinition.FullName is { } name
            && (name.StartsWith("System.ValueTuple`", StringComparison.Ordinal)
                || name.StartsWith("System.Tuple`", StringComparison.Ordinal));

    // Reference-tuple targets and sources need every element for invoker conversions. Value tuples can
    // retain their nested shape unless mutable element boxes must reach invocation.
    internal static bool ShouldFlattenErasedTuple(object tuple, ParameterMetadata parameter)
    {
        var targetName = (parameter.TypeInfo as ConstructedGeneric)?.GenericDefinition.FullName;
        var targetIsReferenceTuple = targetName?.StartsWith("System.Tuple`", StringComparison.Ordinal) == true;

        // A flattened [null] is indistinguishable from a null row. The reference-tuple
        // invoker can reconstruct a preserved singleton containing null, including conversions.
        if (targetName == "System.Tuple`1" && IsSingletonTupleContainingNull(tuple))
        {
            return false;
        }

        // Keep singleton value-tuple rows wrapped even across tuple families. An element
        // may itself be a singleton tuple; flattening would lose which container is the row.
        if (targetName == "System.ValueTuple`1")
        {
            return RequiresFlattenedTupleBinding(tuple);
        }

        return targetIsReferenceTuple
            || !tuple.GetType().IsValueType
            || RequiresFlattenedTupleBinding(tuple);
    }

    private static bool IsSingletonTupleContainingNull(object value)
    {
#if NET5_0_OR_GREATER || NETCOREAPP3_0_OR_GREATER
        // Inspect only the singleton element, without copying the row into a temporary array.
        if (value is ITuple tuple)
        {
            return tuple.Length == 1 && tuple[0] is null;
        }
#endif

        return UnwrapTupleAot(value) is [null];
    }

    private static readonly ConcurrentDictionary<Type, bool> TupleMutableElementShapes = new();

    // Property injection, initialization, and event callbacks mutate boxed structs.
    // Keep populated mutable elements in the flattened row so invocation reconstructs
    // the tuple from those same boxes. Empty nullable elements still preserve the tuple.
    internal static bool RequiresFlattenedTupleBinding(object tuple)
    {
        if (!HasMutableTupleElementShape(tuple.GetType()))
        {
            return false;
        }

        return ContainsMutableTupleElement(RetainTupleElements(tuple));
    }

    private static bool ContainsMutableTupleElement(object?[] elements)
    {
        // Nullable struct elements box to null when empty. Only flatten when an actual
        // mutable value needs reconstruction; otherwise retain the tuple container.
        foreach (var element in elements)
        {
            if (element is TupleArgument
                || element is not null && element.GetType().IsValueType
                && (element is IAsyncInitializer or IEventReceiver
                    || PropertyInjectionCache.HasInjectableProperties(element.GetType())))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasMutableTupleElementShape(Type tupleType)
        => TupleMutableElementShapes.GetOrAdd(tupleType, static type =>
        {
            var elements = type.GetGenericArguments();
            for (var i = 0; i < elements.Length; i++)
            {
                var element = Nullable.GetUnderlyingType(elements[i]) ?? elements[i];
                if (IsMutableTupleElementType(element)
                    || TupleHelper.IsTupleType(element) && HasMutableTupleElementShape(element))
                {
                    return true;
                }
            }
            return false;
        });

    private static bool IsMutableTupleElementType(Type type)
        => type.IsValueType && (typeof(IAsyncInitializer).IsAssignableFrom(type)
            || typeof(IEventReceiver).IsAssignableFrom(type)
            || PropertyInjectionCache.HasInjectableProperties(type));

    /// <summary>
    /// Invokes a Func&lt;T&gt; if the value is one, otherwise returns the value as-is.
    /// Note: Most Func invocation should be handled by the source generator at compile time for AOT compatibility.
    /// This method is kept for backward compatibility and edge cases.
    /// </summary>
    public static object? InvokeIfFunc(object? value)
    {
        if (value == null)
        {
            return null;
        }

        var type = value.GetType();
        if(type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Func<>))
        {
            return ((Delegate)value).DynamicInvoke();
        }

        return value;
    }

    /// <summary>
    /// Generic version that can be used when the type is known at compile time
    /// </summary>
    public static T InvokeIfFunc<T>(object? value)
    {
        if (value is Func<T> func)
        {
            return func();
        }
        return (T)value!;
    }

    /// <summary>
    /// Handles tuple values for method and class arguments in an AOT-compatible way
    /// Each returned factory invokes the original data source function to ensure fresh instances
    /// </summary>
    public static Func<Task<object?>>[] HandleTupleValue(object? value, bool shouldUnwrap)
    {
        if (!shouldUnwrap || value == null)
        {
            return [() => Task.FromResult<object?>(value)];
        }

        // Use AOT-compatible tuple unwrapping
        var unwrapped = UnwrapTupleAot(value);
        if (unwrapped.Length > 1)
        {
            // Multiple values from tuple - create a factory for each that returns the specific element
            var factories = new Func<Task<object?>>[unwrapped.Length];
            for (var i = 0; i < factories.Length; i++)
            {
                var index = i;
                // Elements are stable: ValueTuple fields are value-copied at extraction time and
                // Tuple<T> items are readonly, so re-unwrapping `value` would yield the same references.
                factories[i] = () => Task.FromResult<object?>(unwrapped[index]);
            }
            return factories;
        }

        // Single value or not a tuple
        return [() => Task.FromResult<object?>(value)];
    }

#if NET5_0_OR_GREATER || NETCOREAPP3_0_OR_GREATER
    private static object?[] CopyTupleElements(ITuple tuple, int count)
    {
        var result = new object?[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = tuple[i];
        }
        return result;
    }
#endif

    internal static object?[] RetainTupleElements(object? tuple)
    {
        var elements = UnwrapTupleAot(tuple);
        for (var i = 0; i < elements.Length; i++)
        {
            elements[i] = RetainNestedTuple(elements[i]);
        }
        return elements;
    }

    // Recursively keep the same mutable boxes at each nested tuple boundary. Invocation
    // reconstructs each retained tuple after discovery services finish mutating its elements.
    private static object? RetainNestedTuple(object? element)
    {
        if (element is null || !TupleHelper.IsTupleType(element.GetType())
            || !HasMutableTupleElementShape(element.GetType()))
        {
            return element;
        }

        // Inspect and retain one extraction, rather than recursively extracting twice per level.
        var elements = RetainTupleElements(element);
        return ContainsMutableTupleElement(elements) ? new TupleArgument(element.GetType(), elements) : element;
    }

    /// <summary>
    /// AOT-compatible tuple unwrapping that handles common tuple types without reflection
    /// </summary>
    public static object?[] UnwrapTupleAot(object? value)
    {
        if (value == null)
        {
            return [null];
        }

        if (value is TupleArgument argument)
        {
            return argument.Elements;
        }

#if NET5_0_OR_GREATER || NETCOREAPP3_0_OR_GREATER
        // Try to use ITuple interface first for any ValueTuple type (available in .NET Core 3.0+)
        if (value is ITuple tuple)
        {
            return CopyTupleElements(tuple, tuple.Length);
        }
#endif

        // Handle common ValueTuple types explicitly as fallback
        switch (value)
        {
            case ValueTuple<object?> vt1:
                return [vt1.Item1];
            case ValueTuple<object?, object?> vt2:
                return [vt2.Item1, vt2.Item2];
            case ValueTuple<object?, object?, object?> vt3:
                return [vt3.Item1, vt3.Item2, vt3.Item3];
            case ValueTuple<object?, object?, object?, object?> vt4:
                return [vt4.Item1, vt4.Item2, vt4.Item3, vt4.Item4];
            case ValueTuple<object?, object?, object?, object?, object?> vt5:
                return [vt5.Item1, vt5.Item2, vt5.Item3, vt5.Item4, vt5.Item5];
            case ValueTuple<object?, object?, object?, object?, object?, object?> vt6:
                return [vt6.Item1, vt6.Item2, vt6.Item3, vt6.Item4, vt6.Item5, vt6.Item6];
            case ValueTuple<object?, object?, object?, object?, object?, object?, object?> vt7:
                return [vt7.Item1, vt7.Item2, vt7.Item3, vt7.Item4, vt7.Item5, vt7.Item6, vt7.Item7];

            // Handle regular Tuple types
            case Tuple<object?> t1:
                return [t1.Item1];
            case Tuple<object?, object?> t2:
                return [t2.Item1, t2.Item2];
            case Tuple<object?, object?, object?> t3:
                return [t3.Item1, t3.Item2, t3.Item3];
            case Tuple<object?, object?, object?, object?> t4:
                return [t4.Item1, t4.Item2, t4.Item3, t4.Item4];
            case Tuple<object?, object?, object?, object?, object?> t5:
                return [t5.Item1, t5.Item2, t5.Item3, t5.Item4, t5.Item5];
            case Tuple<object?, object?, object?, object?, object?, object?> t6:
                return [t6.Item1, t6.Item2, t6.Item3, t6.Item4, t6.Item5, t6.Item6];
            case Tuple<object?, object?, object?, object?, object?, object?, object?> t7:
                return [t7.Item1, t7.Item2, t7.Item3, t7.Item4, t7.Item5, t7.Item6, t7.Item7];

            default:
                // For backward compatibility, fall back to reflection-based approach if available
                // This allows existing code to continue working in non-AOT scenarios
                if (TupleHelper.IsTupleType(value.GetType()))
                {
                    return TupleHelper.UnwrapTuple(value);
                }

                // Not a tuple, return as single-element array
                return [value];
        }
    }

#if !NETSTANDARD2_1_OR_GREATER && !NETCOREAPP
    /// <summary>
    /// Generic tuple unwrapping for when types are known at compile time
    /// </summary>
    public static object?[] UnwrapTuple<T1>(ValueTuple<T1> tuple)
        => [tuple.Item1];

    public static object?[] UnwrapTuple<T1, T2>(ValueTuple<T1, T2> tuple)
        => [tuple.Item1, tuple.Item2];

    public static object?[] UnwrapTuple<T1, T2, T3>(ValueTuple<T1, T2, T3> tuple)
        => [tuple.Item1, tuple.Item2, tuple.Item3];

    public static object?[] UnwrapTuple<T1, T2, T3, T4>(ValueTuple<T1, T2, T3, T4> tuple)
        => [tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4];

    public static object?[] UnwrapTuple<T1, T2, T3, T4, T5>(ValueTuple<T1, T2, T3, T4, T5> tuple)
        => [tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item5];

    public static object?[] UnwrapTuple<T1, T2, T3, T4, T5, T6>(ValueTuple<T1, T2, T3, T4, T5, T6> tuple)
        => [tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item5, tuple.Item6];

    public static object?[] UnwrapTuple<T1, T2, T3, T4, T5, T6, T7>(ValueTuple<T1, T2, T3, T4, T5, T6, T7> tuple)
        => [tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item5, tuple.Item6, tuple.Item7];
#endif

    /// <summary>
    /// AOT-compatible data source processor for when the return type is known at compile time
    /// </summary>
    public static async Task<object?> ProcessDataSourceResult<T>(T data)
    {
        if (data == null)
        {
            return null;
        }

        // If it's a Func<TResult>, invoke it first
        var actualData = InvokeIfFunc(data);

        // During discovery, only IAsyncDiscoveryInitializer objects are initialized.
        // Regular IAsyncInitializer objects are deferred to Execution phase.
        await ObjectInitializer.InitializeForDiscoveryAsync(actualData);

        return actualData;
    }

    /// <summary>
    /// AOT-compatible data source processor for IEnumerable types known at compile time
    /// </summary>
    public static async Task<object?> ProcessEnumerableDataSource<T>(IEnumerable<T> enumerable)
    {
        if (enumerable == null)
        {
            return null;
        }

        var enumerator = enumerable.GetEnumerator();
        if (enumerator.MoveNext())
        {
            var value = enumerator.Current;
            // Discovery: only IAsyncDiscoveryInitializer
            await ObjectInitializer.InitializeForDiscoveryAsync(value);
            return value;
        }

        return null;
    }

    /// <summary>
    /// AOT-compatible data source processor that handles any type by checking if it's enumerable
    /// </summary>
    public static async Task<object?> ProcessDataSourceResultGeneric<T>(T data)
    {
        if (data == null)
        {
            return null;
        }

        // If it's a Func<TResult>, invoke it first
        var actualData = InvokeIfFunc(data);

        // Handle IEnumerable types (but not string)
        if (actualData is IEnumerable enumerable and not string)
        {
            var enumerator = enumerable.GetEnumerator();
            if (enumerator.MoveNext())
            {
                var value = enumerator.Current;
                // Discovery: only IAsyncDiscoveryInitializer
                await ObjectInitializer.InitializeForDiscoveryAsync(value);
                return value;
            }
            return null;
        }

        // During discovery, only IAsyncDiscoveryInitializer objects are initialized.
        // Regular IAsyncInitializer objects are deferred to Execution phase.
        await ObjectInitializer.InitializeForDiscoveryAsync(actualData);
        return actualData;
    }

    /// <summary>
    /// AOT-compatible method that processes data and returns factories for test data combination
    /// Replaces the complex HandleTupleValue + InvokeIfFunc pattern
    /// Each returned factory invokes the original data source function to ensure fresh instances
    /// </summary>
    public static Func<Task<object?>>[] ProcessTestDataSource<T>(T data, int expectedParameterCount = -1)
    {
        if (data == null)
        {
            return [() => Task.FromResult<object?>(null)];
        }

        // Determine how many factories we need to return based on the data structure
        // We need to evaluate the data once to understand its structure
        var sampleData = InvokeIfFunc(data);

        // Always unwrap tuples - they explicitly represent multiple values
        if (IsTuple(sampleData))
        {
            var unwrapped = UnwrapTupleAot(sampleData);
            // For tuples, return individual factories for each parameter
            if (expectedParameterCount > 0 && unwrapped.Length == expectedParameterCount)
            {
                var factories = new Func<Task<object?>>[unwrapped.Length];
                for (var i = 0; i < factories.Length; i++)
                {
                    var index = i;
                    factories[i] = () =>
                    {
                        var freshData = InvokeIfFunc(data);
                        var freshUnwrapped = UnwrapTupleAot(freshData);
                        return Task.FromResult<object?>(index < freshUnwrapped.Length ? freshUnwrapped[index] : null);
                    };
                }
                return factories;
            }
            // If parameter count doesn't match, return as single tuple value
            return [() => Task.FromResult<object?>(InvokeIfFunc(data))];
        }

        // For arrays, decide based on expected parameter count
        if (sampleData is object?[] array && expectedParameterCount > 0)
        {
            // If expecting multiple parameters and array length matches, unwrap it
            if (expectedParameterCount > 1 && array.Length == expectedParameterCount)
            {
                var factories = new Func<Task<object?>>[array.Length];
                for (var i = 0; i < factories.Length; i++)
                {
                    var index = i;
                    factories[i] = () =>
                    {
                        var freshData = InvokeIfFunc(data);
                        if (freshData is object?[] freshArray && index < freshArray.Length)
                        {
                            return Task.FromResult<object?>(freshArray[index]);
                        }
                        return Task.FromResult<object?>(null);
                    };
                }
                return factories;
            }
            // If expecting 1 parameter, keep array as single value
            // Or if array length doesn't match expected count, treat as single value
        }

        // Default: return as single value, invoking the original function each time
        return [() => Task.FromResult<object?>(InvokeIfFunc(data))];
    }

    public static object?[] ToObjectArray(this object? item)
    {
        item = InvokeIfFunc(item);

        if (item is null)
        {
            return [ null ];
        }

        // Check if it's specifically object?[] (not other array types like string[])
        // We need to check the element type because string[] is assignable to object?[] due to covariance
        if(item is object?[] array && item.GetType().GetElementType() == typeof(object))
        {
            return array;
        }

        // Don't treat strings as character arrays
        if (item is string)
        {
            return [item];
        }

        // Check if it's any other kind of array (string[], int[], etc.)
        if (item is Array)
        {
            return [item];
        }

        // Check tuples before IEnumerable because tuples implement IEnumerable
        // but need special unwrapping logic
        if (IsTuple(item))
        {
            return UnwrapTupleAot(item);
        }

        // Don't expand IEnumerable - test methods expect the IEnumerable itself as a parameter
        // Only arrays and tuples are expanded (handled above)
        return [item];
    }

    /// <summary>
    /// Converts an item to an object array, considering the expected parameter types.
    /// This version handles nested tuples correctly by checking if parameters expect tuples.
    /// </summary>
    public static object?[] ToObjectArrayWithTypes(this object? item, Type[]? expectedTypes)
    {
        item = InvokeIfFunc(item);

        if (item is null)
        {
            return [ null ];
        }

        // Check if it's specifically object?[] (not other array types like string[])
        if(item is object?[] array && item.GetType().GetElementType() == typeof(object))
        {
            return array;
        }

        // Don't treat strings as character arrays
        if (item is string)
        {
            return [item];
        }

        // Check if it's any other kind of array (string[], int[], etc.)
        if (item is Array)
        {
            return [item];
        }

        // Check tuples before IEnumerable because tuples implement IEnumerable
        // but need special unwrapping logic
        if (IsTuple(item))
        {
            // If we have expected types, handle nested tuples intelligently
            if (expectedTypes != null && expectedTypes.Length > 0)
            {
                // Keep a matching first tuple parameter whole, including when later parameters
                // are omitted. A nested row of a different type still spreads into columns.
                if (TupleHelper.IsTupleType(expectedTypes[0])
                    && (expectedTypes.Length == 1 || expectedTypes[0].ContainsGenericParameters
                        && TupleHelper.MatchesOpenTuple(expectedTypes[0], item.GetType())
                        || expectedTypes[0].IsInstanceOfType(item)))
                {
                    // A bare singleton value-tuple row exposes its TestDataRow before wrapper removal.
                    // Preserve the reference-tuple payload, rather than its outer row container.
                    if (!expectedTypes[0].IsInstanceOfType(item)
                        && !expectedTypes[0].IsValueType && item.GetType().IsValueType
                        && UnwrapTupleAot(item) is [ITestDataRow wrapped])
                    {
                        return [wrapped];
                    }

                    if (RequiresFlattenedTupleBinding(item))
                    {
                        var elements = RetainTupleElements(item);
                        return expectedTypes.Length == 1 ? elements : [new TupleArgument(item.GetType(), elements)];
                    }

                    return [item];
                }

                return UnwrapTupleWithTypes(item, expectedTypes);
            }
            // Fall back to default unwrapping if no type info
            return UnwrapTupleAot(item);
        }

        // Don't expand IEnumerable - test methods expect the IEnumerable itself as a parameter
        return [item];
    }

    /// <summary>
    /// Unwraps a tuple considering the expected parameter types.
    /// Preserves nested tuples when parameters expect tuple types.
    /// </summary>
    private static object?[] UnwrapTupleWithTypes(object? value, Type[] expectedTypes)
    {
        if (value == null)
        {
            return [null];
        }

#if NET5_0_OR_GREATER || NETCOREAPP3_0_OR_GREATER
        // Try to use ITuple interface first for any ValueTuple type
        if (value is ITuple tuple)
        {
            // Keep every column: trailing collecting parameters consume excess values,
            // and the binder must see invalid excess arguments rather than silently drop them.
            return CopyTupleElements(tuple, tuple.Length);
        }
#endif

        // Fallback to default unwrapping
        return UnwrapTupleAot(value);
    }


    public static bool IsTuple(object? obj)
    {
        if (obj is TupleArgument)
        {
            return true;
        }

        if (obj is null)
        {
            return false;
        }

#if NET5_0_OR_GREATER || NETCOREAPP3_0_OR_GREATER
    // Fast path for modern .NET: ITuple covers all tuple types
    return obj is ITuple;
#else
        return IsTupleTypeFallback(obj.GetType());
#endif
    }

    // netstandard2.0 has no ITuple. Kept callable in modern builds so tests exercise this path.
    // Includes the eight-argument definitions, whose TRest holds the elements after the seventh.
    internal static bool IsTupleTypeFallback(Type type)
    {
        if (!type.IsGenericType)
        {
            return false;
        }

        var genericType = type.GetGenericTypeDefinition();
        return genericType == typeof(ValueTuple<>) ||
            genericType == typeof(ValueTuple<,>) ||
            genericType == typeof(ValueTuple<,,>) ||
            genericType == typeof(ValueTuple<,,,>) ||
            genericType == typeof(ValueTuple<,,,,>) ||
            genericType == typeof(ValueTuple<,,,,,>) ||
            genericType == typeof(ValueTuple<,,,,,,>) ||
            genericType == typeof(ValueTuple<,,,,,,,>) ||
            genericType == typeof(Tuple<>) ||
            genericType == typeof(Tuple<,>) ||
            genericType == typeof(Tuple<,,>) ||
            genericType == typeof(Tuple<,,,>) ||
            genericType == typeof(Tuple<,,,,>) ||
            genericType == typeof(Tuple<,,,,,>) ||
            genericType == typeof(Tuple<,,,,,,>) ||
            genericType == typeof(Tuple<,,,,,,,>);
    }

    /// <summary>
    /// Tries to create an instance using a generated creation method that handles init-only properties.
    /// Returns true if successful, false if no creator is available.
    /// </summary>
    public static async Task<(bool success, object? createdInstance)> TryCreateWithInitializerAsync(Type type, MethodMetadata testInformation, string testSessionId)
    {
        // Check if we have a registered creator for this type
        if (!TypeCreators.TryGetValue(type, out var creator))
        {
            return (false, null);
        }

        // Use the creator to create and initialize the instance
        var createdInstance = await creator(testInformation, testSessionId).ConfigureAwait(false);
        return (true, createdInstance);
    }

    private static readonly ConcurrentDictionary<Type, Func<MethodMetadata, string, Task<object>>> TypeCreators = new();

    /// <summary>
    /// Registers a type creator function for types with init-only data source properties.
    /// Called by generated code.
    /// </summary>
    public static void RegisterTypeCreator<T>(Func<MethodMetadata, string, Task<T>> creator)
    {
        TypeCreators[typeof(T)] = async (metadata, sessionId) => (await creator(metadata, sessionId))!;
    }

    /// <summary>
    /// Resolves a data source property value at runtime.
    /// This method handles all IDataSourceAttribute implementations generically.
    /// Only used in reflection mode - in AOT/source-gen mode, property injection is handled by generated code.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access",
        Justification = "This method is only used in reflection mode. In AOT/source-gen mode, property injection uses compile-time generated code.")]
    [UnconditionalSuppressMessage("AOT", "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling",
        Justification = "This method is only used in reflection mode. In AOT/source-gen mode, property injection uses compile-time generated code.")]
    public static async Task<object?> ResolveDataSourceForPropertyAsync([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicFields)] Type containingType, string propertyName, MethodMetadata testInformation, string testSessionId)
    {
        // Use PropertyInjectionService to resolve the data source attribute
        var propertyInfo = containingType.GetProperty(propertyName);
        if (propertyInfo == null)
        {
            return null;
        }

        var dataSourceAttributes = propertyInfo.GetCustomAttributes(typeof(IDataSourceAttribute), true);
        if (dataSourceAttributes.Length == 0)
        {
            return null;
        }

        var dataSourceAttribute = (IDataSourceAttribute)dataSourceAttributes[0];

        // Create the data generator metadata with required fields
        var currentTest = TestContext.CurrentOrDefault;
        var dataGeneratorMetadata = DataGeneratorMetadataCreator.CreateForPropertyInjection(
            propertyInfo,
            containingType,
            testInformation,
            dataSourceAttribute,
            testSessionId,
            currentTest,
            currentTest?.Metadata.TestDetails.ClassInstance,
            currentTest?.InternalEvents,
            currentTest?.StateBag.Items ?? new ConcurrentDictionary<string, object?>()
        );

        // Generate the data source value using the attribute's GetDataRowsAsync method
        var dataRows = dataSourceAttribute.GetDataRowsAsync(dataGeneratorMetadata);

        // Get the first value from the async enumerable
        await foreach (var factory in dataRows)
        {
            var args = await factory();
            if (args is { Length: > 0 })
            {
                var value = args[0];

                // Discovery: only IAsyncDiscoveryInitializer
                await ObjectInitializer.InitializeForDiscoveryAsync(value);

                return value;
            }
        }

        return null;
    }
}
