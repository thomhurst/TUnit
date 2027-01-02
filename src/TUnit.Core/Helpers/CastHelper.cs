using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using TUnit.Core.Converters;

namespace TUnit.Core.Helpers;

public static class CastHelper
{
    // Cache for conversion methods to avoid repeated reflection lookups
    private static readonly ConcurrentDictionary<(Type Source, Type Target), MethodInfo?> ConversionMethodCache = new();

    /// <summary>
    /// Attempts to cast or convert a value to the specified type T.
    /// Uses a layered approach: fast paths first (AOT-safe), then reflection fallbacks.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2087:'type' argument does not satisfy 'DynamicallyAccessedMembersAttribute' in call to target method.",
        Justification = "Cast<T> is called from source-generated code that handles parseable types at compile time. The runtime TryParsableConvert fallback is only used in non-AOT scenarios.")]
    public static T? Cast<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(object? value)
    {
        if (value is TupleArgument retained)
        {
            value = retained.Materialize();
        }

        if (value is T t)
        {
            return t;
        }

        var result = Cast(typeof(T), value);
        return (T?)result;
    }

    /// <summary>
    /// Binds a single non-null argument to a trailing <c>T[]</c> parameter when the argument is not
    /// already a <c>T[]</c>. Applies C# params expansion first (a <typeparamref name="T"/> value becomes
    /// a one-element array), then converts any other array element-wise. For other values, tries
    /// a conversion to the declared array type before wrapping the converted scalar.
    /// </summary>
    /// <remarks>
    /// The element-wise branch exists because data sources often supply arrays whose runtime type is
    /// not the parameter's — e.g. an <c>object[]</c> from a custom <see cref="MatrixAttribute"/> for a
    /// <c>MyEnum[]</c> parameter (issue #6678). Without it the whole array would be forced into a single
    /// element and fail to cast. The <typeparamref name="T"/> check runs first so a <c>params object[]</c>
    /// parameter still receives an <c>int[]</c> argument as one element, matching C#.
    /// AOT-safe: allocates via <c>new T[]</c> and converts each element without unwrapping nested collections.
    /// </remarks>
    public static T[] ToTrailingArray<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(object value)
    {
        if (value is TupleArgument retained)
        {
            value = retained.Materialize();
        }

        if (value is T element)
        {
            return [element];
        }

        if (value is Array { Rank: 1 } source)
        {
            // Honour a non-zero lower bound (Array.CreateInstance with explicit bounds) rather than
            // assuming the source is zero-based; the result is always a normal zero-based T[].
            var lowerBound = source.GetLowerBound(0);
            var result = new T[source.Length];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = CastArrayElement<T>(source.GetValue(lowerBound + i))!;
            }

            return result;
        }

        if (TryConvertTrailingArray(typeof(T[]), value, out var converted))
        {
            return (T[])converted!;
        }

        return [Cast<T>(value)!];
    }

    // Shared by generated row binders and reflection constructor discovery. Try the declared
    // array conversion before scalar packing, without treating a missing conversion as an error.
    internal static bool TryConvertTrailingArray(Type arrayType, object value, out object? result)
    {
        var sourceType = value.GetType();
        if (AotConverterRegistry.TryConvert(sourceType, arrayType, value, out result))
        {
            return true;
        }

        if (!IsAotMode())
        {
            var conversion = GetConversionMethodCached(sourceType, arrayType);
            if (conversion != null)
            {
                result = conversion.Invoke(null, [value]);
                return true;
            }
        }

        result = null;
        return false;
    }

    /// <summary>
    /// Returns the value as-is if it's null or already assignable to the target type;
    /// otherwise delegates to <see cref="Cast"/> to apply conversion operators.
    /// Unlike <see cref="Cast"/>, null input always returns null (no default-value creation for value types).
    /// In Native AOT mode, throws <see cref="InvalidCastException"/> when reflection-based
    /// operator discovery is unavailable.
    /// </summary>
    [UnconditionalSuppressMessage("AOT", "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.")]
    public static object? CastIfNeeded(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor
            | DynamicallyAccessedMemberTypes.Interfaces
            | DynamicallyAccessedMemberTypes.PublicMethods)] Type type,
        object? value)
    {
        if (value is TupleArgument retained)
        {
            value = retained.Materialize();
        }

        if (value is null || value.GetType().IsAssignableTo(type))
        {
            return value;
        }

        return Cast(type, value);
    }

    /// <summary>
    /// Attempts to cast or convert a value to the specified type.
    /// Conversion priority:
    /// 1. Fast path: null handling, direct cast, nullable unwrapping
    /// 2. AOT-safe: AotConverterRegistry, primitives, enums
    /// 3. Reflection fallback: custom operators, arrays (throws in AOT)
    /// Built-in decimal-to-integral conversions round midpoint values to even and throw
    /// OverflowException for out-of-range values. Explicitly registered converters take priority.
    /// </summary>
    [UnconditionalSuppressMessage("AOT", "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.")]
    public static object? Cast([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.Interfaces | DynamicallyAccessedMemberTypes.PublicMethods)] Type type, object? value)
        => Cast(type, value, unwrapEnumerables: true);

    /// <summary>
    /// Converts one array element to <typeparamref name="T"/> without unwrapping nested collections.
    /// </summary>
    /// <remarks>
    /// <typeparamref name="T"/> keeps the same trimming annotation as <see cref="Cast{T}"/> and
    /// <see cref="ToTrailingArray{T}"/>. The IL2087 suppression matches <see cref="Cast{T}"/>:
    /// source-generated binders call those methods, and the reflection fallbacks run only outside Native AOT.
    /// </remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2087:'type' argument does not satisfy 'DynamicallyAccessedMembersAttribute' in call to target method.",
        Justification = "CastArrayElement<T> is used by ToTrailingArray<T>, which source-generated binders call. Element conversion uses the same runtime fallbacks as Cast<T>, which run only outside Native AOT.")]
    private static T? CastArrayElement<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(object? value)
        => (T?)CastArrayElement(typeof(T), value);

    /// <summary>
    /// Converts one element of an array argument. Nested collections are not unwrapped:
    /// a <c>List&lt;int&gt;</c> is not an <c>int</c>, so conversion fails instead of keeping the first item.
    /// </summary>
    [UnconditionalSuppressMessage("AOT", "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.")]
    internal static object? CastArrayElement(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor
            | DynamicallyAccessedMemberTypes.Interfaces
            | DynamicallyAccessedMemberTypes.PublicMethods)] Type elementType,
        object? value)
    {
        var converted = Cast(elementType, value, unwrapEnumerables: false);
        if (IsConvertedArrayElement(converted, elementType))
        {
            return converted;
        }

        throw new InvalidCastException(
            $"Cannot convert array element of type '{value?.GetType().FullName ?? "null"}' to '{elementType.FullName}'.");
    }

    private static bool IsConvertedArrayElement(object? converted, Type elementType)
    {
        if (converted is null)
        {
            return !elementType.IsValueType || Nullable.GetUnderlyingType(elementType) is not null;
        }

        var targetType = Nullable.GetUnderlyingType(elementType) ?? elementType;
        return converted.GetType().IsAssignableTo(targetType) || converted.GetType().IsAssignableTo(elementType);
    }

    [UnconditionalSuppressMessage("AOT", "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.")]
    private static object? Cast(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.Interfaces | DynamicallyAccessedMemberTypes.PublicMethods)] Type type,
        object? value,
        bool unwrapEnumerables)
    {
        if (value is TupleArgument retained)
        {
            value = retained.Materialize();
        }

        // Fast path: handle null
        if (value is null)
        {
            return type.IsValueType && Nullable.GetUnderlyingType(type) == null
                ? Activator.CreateInstance(type) // default(T) for non-nullable value types
                : null;
        }

        // TestDataAnalyzer.CanConvertReferenceTupleElement mirrors these element conversion limits.
        var targetType = Nullable.GetUnderlyingType(type) ?? type;
        var sourceType = value.GetType();

        // Fast path: direct cast if types are assignable
        if (sourceType.IsAssignableTo(targetType))
        {
            return value;
        }

        // Fast path: generic parameter types (can't convert)
        if (type.IsGenericParameter)
        {
            return value;
        }

        // Layer 1: AOT-safe conversions (no reflection)
        if (TryAotSafeConversion(targetType, sourceType, value, unwrapEnumerables, out var result))
        {
            return result;
        }

        // Layer 1.5: String-to-parseable conversions (uses reflection, but safe with proper annotations)
        if (value is string stringValue && TryParseFromString(targetType, stringValue, out result))
        {
            return result;
        }

        // Layer 2: Reflection-based conversions (not AOT-compatible)
        if (TryReflectionConversion(targetType, sourceType, value, out result))
        {
            return result;
        }

        // In AOT mode, if we reach here, throw a helpful diagnostic error
        if (IsAotMode())
        {
            throw new InvalidCastException(
                $"Cannot convert from '{sourceType.FullName}' to '{targetType.FullName}' in Native AOT mode. " +
                $"No AOT converter was found in the AotConverterRegistry. " +
                $"This typically happens when:\n" +
                $"1. A conversion operator exists but was not discovered during source generation (e.g., operators generated by other source generators like OneOf)\n" +
                $"2. The conversion requires reflection which is not supported in AOT\n" +
                $"Consider:\n" +
                $"- Manually registering an AOT converter using AotConverterRegistry.Register()\n" +
                $"- Using explicit type conversions instead of relying on implicit operators\n" +
                $"- Checking if your conversion operator is being generated after TUnit's source generators run");
        }

        // Last resort: return value as-is and hope for the best
        return value;
    }

    private static bool TryAotSafeConversion(Type targetType, Type sourceType, object value, bool unwrapEnumerables, out object? result)
    {
        // Try AOT converter registry first
        if (AotConverterRegistry.TryConvert(sourceType, targetType, value, out result))
        {
            return true;
        }

        // Decimal operators truncate integral results, whereas the primitive fallback
        // rounds to nearest even. Generated numeric converters use this same policy;
        // explicitly registered converters retain priority above.
        if (value is decimal && (targetType == typeof(sbyte) || targetType == typeof(byte) ||
            targetType == typeof(short) || targetType == typeof(ushort) ||
            targetType == typeof(int) || targetType == typeof(uint) ||
            targetType == typeof(long) || targetType == typeof(ulong)))
        {
            result = Convert.ChangeType(value, targetType, System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }

        // Parse decimal strings with invariant NumberStyles.Any (for example exponent forms
        // like "1e2"); Convert.ChangeType and decimal.Parse(string, IFormatProvider) use
        // NumberStyles.Number and reject exponents.
        if (value is string decimalText && targetType == typeof(decimal)
            && DecimalParsingHelper.TryParseInvariant(decimalText, out var parsedDecimal))
        {
            result = parsedDecimal;
            return true;
        }

        // Handle IConvertible primitives (int, string, double, etc.)
        if (value is IConvertible && targetType.IsPrimitive)
        {
            try
            {
                result = Convert.ChangeType(value, targetType, System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
            catch
            {
                // Conversion failed, continue with other strategies
            }
        }

        // Handle enum conversions
        if (targetType.IsEnum)
        {
            try
            {
                result = value is string name ? Enum.Parse(targetType, name) : Enum.ToObject(targetType, value);
                return true;
            }
            catch
            {
                // Conversion failed
            }
        }

        // Unwrap the first item of a non-string, non-array enumerable when converting a whole
        // argument to a non-enumerable target. Array elements skip this: a nested collection is
        // not a scalar, and taking only the first item would drop the rest of the data (#8268).
        if (unwrapEnumerables && value is not string && !sourceType.IsArray && value is IEnumerable enumerable && !typeof(IEnumerable).IsAssignableFrom(targetType))
        {
            object? firstElement = null;
            foreach (var item in enumerable)
            {
                firstElement = item;
                break;
            }
            if (firstElement != null)
            {
                // Recursively try to cast the first element
                return TryAotSafeConversion(targetType, firstElement.GetType(), firstElement, unwrapEnumerables, out result);
            }
        }

        result = null;
        return false;
    }

    private static bool TryParseFromString([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces | DynamicallyAccessedMemberTypes.PublicMethods)] Type targetType, string value, out object? result)
    {
#if NET
        if (TryParsableConvert(targetType, value, out result))
        {
            return true;
        }
#else
        if (targetType == typeof(DateTime) && DateTime.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dateTime))
        {
            result = dateTime;
            return true;
        }
        if (targetType == typeof(DateTimeOffset) && DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dateTimeOffset))
        {
            result = dateTimeOffset;
            return true;
        }
        if (targetType == typeof(TimeSpan) && TimeSpan.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var timeSpan))
        {
            result = timeSpan;
            return true;
        }
        if (targetType == typeof(Guid) && Guid.TryParse(value, out var guid))
        {
            result = guid;
            return true;
        }
#endif

        result = null;
        return false;
    }

#if NET
    private static readonly ConcurrentDictionary<Type, MethodInfo?> ParseMethodCache = new();

    private static bool TryParsableConvert([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces | DynamicallyAccessedMemberTypes.PublicMethods)] Type targetType, string value, out object? result)
    {
        if (!ParseMethodCache.TryGetValue(targetType, out var parseMethod))
        {
            parseMethod = FindParseMethod(targetType);
            ParseMethodCache.TryAdd(targetType, parseMethod);
        }

        if (parseMethod != null)
        {
            try
            {
                result = parseMethod.Invoke(null, [value, System.Globalization.CultureInfo.InvariantCulture]);

                // A Parse inherited from a base type may create something other than the target type.
                if (result is null || targetType.IsInstanceOfType(result))
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or TargetInvocationException { InnerException: FormatException or OverflowException or ArgumentException })
            {
                // Parse failed for the given string value
            }
        }

        result = null;
        return false;
    }

    private static MethodInfo? FindParseMethod([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces | DynamicallyAccessedMemberTypes.PublicMethods)] Type type)
    {
        var iParsableInterface = type.GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType
                && i.GetGenericTypeDefinition() == typeof(IParsable<>)
                && i.GenericTypeArguments[0] == type);

        if (iParsableInterface == null)
        {
            return null;
        }

        // Parse can be inherited, e.g. from ParsableBase<TSelf>. The most derived one wins.
        // Keep in sync with AotConverterGenerator.FindPublicParse.
        return type.GetMethod("Parse", 0,
            BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy,
            null,
            [typeof(string), typeof(IFormatProvider)],
            null);
    }
#endif

    [RequiresDynamicCode("Uses reflection to find custom conversion operators and create arrays, which is not compatible with AOT compilation.")]
    [UnconditionalSuppressMessage("Trimming", "IL2072:Target parameter argument does not satisfy 'DynamicallyAccessedMembersAttribute'")]
    private static bool TryReflectionConversion(Type targetType, Type sourceType, object value, out object? result)
    {
        // Check if we're in AOT mode - if so, skip reflection-based conversions
        var isAotMode = IsAotMode();

        // Handle array conversions (requires dynamic code)
        if (!isAotMode && targetType.IsArray && TryConvertArray(targetType, sourceType, value, out result))
        {
            return true;
        }

        // Try custom conversion operators (op_Implicit, op_Explicit) - requires dynamic code
        if (!isAotMode)
        {
            var conversionMethod = GetConversionMethodCached(sourceType, targetType);
            if (conversionMethod != null)
            {
                try
                {
                    result = conversionMethod.Invoke(null, [value]);
                    return true;
                }
                catch (Exception ex) when (ex is NotSupportedException || ex is InvalidOperationException)
                {
                    // Reflection invoke failed - likely in AOT scenario despite our check
                    // Try direct cast as fallback
                    try
                    {
                        result = value;
                        return true;
                    }
                    catch
                    {
                        // Give up
                    }
                }
            }
        }

        // [TypeConverter] string conversions when no generated AOT converter is registered (e.g. source generation disabled)
        if (!isAotMode && value is string stringValue && TryTypeConverterConvert(targetType, stringValue, out result))
        {
            return true;
        }

        // Try IConvertible for non-primitives
        if (value is IConvertible)
        {
            try
            {
                result = Convert.ChangeType(value, targetType, System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
            catch
            {
                // Conversion failed
            }
        }

        // Check for unboxing scenario
        if (targetType.IsValueType && sourceType == typeof(object))
        {
            try
            {
                result = value;
                return true;
            }
            catch
            {
                // Unboxing failed
            }
        }

        // Diagnostic logging for debugging
        if (Environment.GetEnvironmentVariable("TUNIT_DIAGNOSTIC_CAST") == "true")
        {
            Console.WriteLine($"[CastHelper] No conversion found from {sourceType.FullName} to {targetType.FullName}");
        }

        result = null;
        return false;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2067:Target parameter argument does not satisfy 'DynamicallyAccessedMembersAttribute'",
        Justification = "Not called in AOT mode; the source generator registers AOT converters that construct the declared converter directly.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075:'this' argument does not satisfy 'DynamicallyAccessedMembersAttribute' in call to target method",
        Justification = "Not called in AOT mode; the source generator registers AOT converters that construct the declared converter directly.")]
    [UnconditionalSuppressMessage("Trimming", "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "Not called in AOT mode; the source generator registers AOT converters that construct the declared converter directly.")]
    private static bool TryTypeConverterConvert(Type targetType, string value, out object? result)
    {
        // Only converters the source generator and analyzer also recognise: declared ones, plus the built-in ones
        // for CultureInfo, Uri and Version (keep in sync with ParsableTypeExtensions.GetBuiltInConverter).
        // They must override ConvertFrom. CanConvertFrom is not consulted because the generated converter does not call it either.
#if NET
        // A parsable type only converts through Parse, as in generated code, so a rejected string stays rejected.
        if (ParseMethodCache.TryGetValue(targetType, out var parseMethod) && parseMethod is not null)
        {
            result = null;
            return false;
        }
#endif

        if ((targetType.IsDefined(typeof(System.ComponentModel.TypeConverterAttribute), inherit: true)
                || targetType == typeof(System.Globalization.CultureInfo) || targetType == typeof(Uri) || targetType == typeof(Version))
            && System.ComponentModel.TypeDescriptor.GetConverter(targetType) is { } converter
            && converter.GetType().GetMethod(nameof(System.ComponentModel.TypeConverter.ConvertFrom),
                [typeof(System.ComponentModel.ITypeDescriptorContext), typeof(System.Globalization.CultureInfo), typeof(object)])
                ?.DeclaringType != typeof(System.ComponentModel.TypeConverter))
        {
            result = converter.ConvertFrom(null, System.Globalization.CultureInfo.InvariantCulture, value);
            return true;
        }

        result = null;
        return false;
    }

    [RequiresDynamicCode("Array element conversion requires dynamic code for type inspection and conversion.")]
    [UnconditionalSuppressMessage("Trimming", "IL2072:Target parameter argument does not satisfy 'DynamicallyAccessedMembersAttribute'")]
    private static bool TryConvertArray(Type targetType, Type sourceType, object value, out object? result)
    {
        var targetElementType = targetType.GetElementType()!;

        // Handle null -> empty array
        if (value is null)
        {
            result = Array.CreateInstance(targetElementType, 0);
            return true;
        }

        // Handle single value -> single element array
        if (!sourceType.IsArray)
        {
            if (value is string decimalText && targetElementType == typeof(decimal)
                && DecimalParsingHelper.TryParseInvariant(decimalText, out var parsedDecimal))
            {
                var array = Array.CreateInstance(targetElementType, 1);
                array.SetValue(parsedDecimal, 0);
                result = array;
                return true;
            }

            if (value is IConvertible)
            {
                try
                {
                    var convertedValue = Convert.ChangeType(value, targetElementType, System.Globalization.CultureInfo.InvariantCulture);
                    var array = Array.CreateInstance(targetElementType, 1);
                    array.SetValue(convertedValue, 0);
                    result = array;
                    return true;
                }
                catch
                {
                    // Conversion failed
                }
            }

            result = null;
            return false;
        }

        // Handle array -> array with element type conversion
        if (value is Array sourceArray)
        {
            var sourceElementType = sourceType.GetElementType()!;

            // If element types match, return as-is
            if (sourceElementType == targetElementType)
            {
                result = value;
                return true;
            }

            // Convert each element without unwrapping nested collections, as ToTrailingArray and
            // generated row binders do, so registered element converters apply in both discovery modes.
            var lowerBound = sourceArray.GetLowerBound(0);
            var targetArray = Array.CreateInstance(targetElementType, sourceArray.Length);
            for (var i = 0; i < sourceArray.Length; i++)
            {
                targetArray.SetValue(CastArrayElement(targetElementType, sourceArray.GetValue(lowerBound + i)), i);
            }
            result = targetArray;
            return true;
        }

        result = null;
        return false;
    }

    // Share the binder's cached operator discovery without executing user code.
    internal static bool HasReflectionConversion(Type sourceType, Type targetType)
        => !IsAotMode() && GetConversionMethodCached(sourceType, targetType) is not null;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, StructuralConversion[]> StructuralConversionMethods = new();

    private sealed record StructuralConversion(Type ReturnType, Type InputType);

    // Structural targets cannot be closed with MakeGenericType in AOT-safe metadata code.
    // Match source-declared closed return types and substitute target-declared operator
    // signatures structurally before accepting their inputs. Never invoke user code.
    internal static bool HasStructuralReflectionConversion<TState>(Type sourceType, Type targetDefinition,
        TState state, Func<Type, TState, bool> matchesTarget, Func<Type, Type, TState, bool> matchesOpenOperator)
    {
        if (IsAotMode()) return false;
        foreach (var method in GetStructuralConversionMethods(sourceType))
        {
            if (matchesTarget(method.ReturnType, state) && HasReflectionConversion(sourceType, method.ReturnType))
                return true;
        }
        foreach (var method in GetStructuralConversionMethods(targetDefinition))
        {
            if (matchesOpenOperator(method.ReturnType, method.InputType, state))
                return true;
        }
        return false;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Operator discovery is disabled in Native AOT, like the binder's reflection conversion path.")]
    private static StructuralConversion[] GetStructuralConversionMethods(Type type)
        => StructuralConversionMethods.GetValue(type, static candidate => candidate.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.Name is "op_Implicit" or "op_Explicit")
            .Where(method => method.GetParameters().Length == 1)
            .Select(method => new StructuralConversion(method.ReturnType, method.GetParameters()[0].ParameterType)).ToArray());

    [UnconditionalSuppressMessage("AOT", "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.")]
    private static MethodInfo? GetConversionMethodCached(Type sourceType, Type targetType)
    {
        return ConversionMethodCache.GetOrAdd(
            (sourceType, targetType),
            static key => FindConversionMethod(key.Item1, key.Item2));
    }

    [RequiresDynamicCode("Finding conversion operators requires reflection which is not compatible with AOT compilation.")]
    [UnconditionalSuppressMessage("Trimming", "IL2070:Target parameter argument does not satisfy 'DynamicallyAccessedMembersAttribute'")]
    private static MethodInfo? FindConversionMethod(Type sourceType, Type targetType)
    {
        // Get all static methods from both types
        var sourceMethods = sourceType.GetMethods(BindingFlags.Public | BindingFlags.Static);
        var targetMethods = targetType.GetMethods(BindingFlags.Public | BindingFlags.Static);

        // Look for implicit conversion first
        foreach (var method in sourceMethods)
        {
            if (method.Name == "op_Implicit" && method.ReturnType == targetType && HasCorrectInputType(sourceType, method))
            {
                return method;
            }
        }

        foreach (var method in targetMethods)
        {
            if (method.Name == "op_Implicit" && method.ReturnType == targetType && HasCorrectInputType(sourceType, method))
            {
                return method;
            }
        }

        // Look for explicit conversion
        foreach (var method in sourceMethods)
        {
            if (method.Name == "op_Explicit" && method.ReturnType == targetType && HasCorrectInputType(sourceType, method))
            {
                return method;
            }
        }

        foreach (var method in targetMethods)
        {
            if (method.Name == "op_Explicit" && method.ReturnType == targetType && HasCorrectInputType(sourceType, method))
            {
                return method;
            }
        }

        return null;
    }

    private static bool HasCorrectInputType(Type expectedType, MethodInfo method)
    {
        var parameters = method.GetParameters();
        return parameters.Length == 1 && parameters[0].ParameterType == expectedType;
    }

    internal static bool IsAotModeInternal => IsAotMode();

    private static bool IsAotMode()
    {
#if NET
        return !RuntimeFeature.IsDynamicCodeSupported;
#else
        return false;
#endif
    }
}
