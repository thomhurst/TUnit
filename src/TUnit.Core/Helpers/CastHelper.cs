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
    /// AOT-safe: allocates via <c>new T[]</c> and converts through <see cref="Cast{T}"/>.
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
                result[i] = Cast<T>(source.GetValue(lowerBound + i))!;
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
        if (TryAotSafeConversion(targetType, sourceType, value, out var result))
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

    private static bool TryAotSafeConversion(Type targetType, Type sourceType, object value, out object? result)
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
            result = Convert.ChangeType(value, targetType);
            return true;
        }

        // Handle IConvertible primitives (int, string, double, etc.)
        if (value is IConvertible && targetType.IsPrimitive)
        {
            try
            {
                result = Convert.ChangeType(value, targetType);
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
                result = Enum.ToObject(targetType, value);
                return true;
            }
            catch
            {
                // Conversion failed
            }
        }

        // Unwrap single-element enumerables (but not strings or arrays)
        if (value is not string && !sourceType.IsArray && value is IEnumerable enumerable && !typeof(IEnumerable).IsAssignableFrom(targetType))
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
                return TryAotSafeConversion(targetType, firstElement.GetType(), firstElement, out result);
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
                return true;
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

        return type.GetMethod("Parse",
            BindingFlags.Public | BindingFlags.Static,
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
                result = Convert.ChangeType(value, targetType);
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
            if (value is IConvertible)
            {
                try
                {
                    var convertedValue = Convert.ChangeType(value, targetElementType);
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

            // Convert each element
            try
            {
                var targetArray = Array.CreateInstance(targetElementType, sourceArray.Length);
                for (var i = 0; i < sourceArray.Length; i++)
                {
                    var sourceElement = sourceArray.GetValue(i);
                    var convertedElement = sourceElement is IConvertible
                        ? Convert.ChangeType(sourceElement, targetElementType)
                        : sourceElement;
                    targetArray.SetValue(convertedElement, i);
                }
                result = targetArray;
                return true;
            }
            catch
            {
                // Array conversion failed
            }
        }

        result = null;
        return false;
    }

    /// <summary>
    /// Whether <see cref="Cast(Type, object?)"/> can convert some value of <paramref name="sourceType"/> to
    /// <paramref name="targetType"/>, decided from the types alone and never running user code or enumerating data.
    /// It follows Cast's layers in order: assignment, registered AOT converters, decimal and IConvertible primitives,
    /// enums, the first element of a non-array enumerable, string parsing, element-wise arrays, conversion operators,
    /// [TypeConverter] strings, IConvertible and unboxing. Constructor selection uses it so a constructor is passed
    /// over only when its binder could never accept the value (#7365). Keep it in step with Cast.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Parse and TypeConverter lookups only probe the target type; Cast performs the same lookups with the same annotations when it binds.")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "As above.")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "As above.")]
    internal static bool MayCast(Type sourceType, Type targetType)
    {
        if (targetType.IsGenericParameter || targetType == typeof(object))
        {
            return true;
        }

        // A populated nullable reaches the binder boxed as its underlying value.
        targetType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        sourceType = Nullable.GetUnderlyingType(sourceType) ?? sourceType;
        if (targetType.IsAssignableFrom(sourceType))
        {
            return true;
        }

        if (AotConverterRegistry.TryGetConverter(sourceType, targetType, out _))
        {
            return true;
        }

        var sourceIsConvertible = typeof(IConvertible).IsAssignableFrom(sourceType);
        if (sourceIsConvertible && (targetType.IsPrimitive || targetType == typeof(decimal)))
        {
            return true;
        }

        if (targetType.IsEnum && (sourceType.IsEnum || sourceType.IsPrimitive))
        {
            return true;
        }

        // A tuple is rebuilt element by element for a tuple parameter of the same arity (TupleArgumentHelper, #7883 review).
        if (TupleHelper.IsTupleType(sourceType) && TupleHelper.IsTupleType(targetType)
            && sourceType.GetGenericArguments() is var sourceElements && targetType.GetGenericArguments() is var targetElements
            && sourceElements.Length == targetElements.Length)
        {
            var allConvert = true;
            for (var i = 0; i < sourceElements.Length && allConvert; i++)
            {
                allConvert = targetElements[i].IsAssignableFrom(sourceElements[i]) || MayCast(sourceElements[i], targetElements[i]);
            }

            if (allConvert)
            {
                return true;
            }
        }

        // A single-element enumerable binds its first element, whose type is only known at run time.
        if (sourceType != typeof(string) && !sourceType.IsArray && typeof(IEnumerable).IsAssignableFrom(sourceType)
            && !typeof(IEnumerable).IsAssignableFrom(targetType))
        {
            return true;
        }

        if (sourceType == typeof(string))
        {
            if (targetType == typeof(DateTime) || targetType == typeof(DateTimeOffset) || targetType == typeof(TimeSpan)
                || targetType == typeof(Guid) || targetType.IsPrimitive || targetType == typeof(decimal) || targetType.IsEnum)
            {
                return true;
            }
#if NET
            if (FindParseMethod(targetType) is not null)
            {
                return true;
            }
#endif
            if (!IsAotMode() && (targetType.IsDefined(typeof(System.ComponentModel.TypeConverterAttribute), inherit: true)
                    || targetType == typeof(System.Globalization.CultureInfo) || targetType == typeof(Uri) || targetType == typeof(Version)))
            {
                return true;
            }
        }

        if (!IsAotMode())
        {
            // Arrays convert element by element; a single IConvertible value becomes a one-element array.
            if (targetType.IsArray)
            {
                // An object or interface element type may hold assignable values at run time.
                var targetElement = targetType.GetElementType()!;
                var sourceElement = sourceType.IsArray ? sourceType.GetElementType()! : null;
                if (sourceElement is not null
                        ? sourceElement == typeof(object) || sourceElement.IsInterface || MayCast(sourceElement, targetElement)
                        : sourceIsConvertible)
                {
                    return true;
                }
            }

            if (GetConversionMethodCached(sourceType, targetType) is not null)
            {
                return true;
            }
        }

        // IConvertible to other IConvertible types (DateTime, string), a custom IConvertible's own ToType (which
        // Convert.ChangeType calls for any target), and unboxing an object.
        return (sourceIsConvertible && (typeof(IConvertible).IsAssignableFrom(targetType) || sourceType.Namespace != "System"))
               || (targetType.IsValueType && sourceType == typeof(object));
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
