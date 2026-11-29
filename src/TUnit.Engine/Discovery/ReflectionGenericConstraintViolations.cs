using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using TUnit.Core;
using TUnit.Core.Extensions;
using TUnit.Engine.Building;

namespace TUnit.Engine.Discovery;

/// <summary>
/// Collects, per test method of an open generic test class, the class type arguments that break the
/// class's generic constraints, and turns them into one failed test per violation (#7107).
/// </summary>
/// <remarks>
/// The source generator reports the same violations through <see cref="GenericConstraintViolationEntry"/>.
/// Both modes build the failed tests from <see cref="GenericConstraintViolationTestMetadata"/>, in the
/// same order (class-level <see cref="GenerateGenericTestAttribute"/> types, then class rows, then
/// method rows), so the names, messages and test ids match.
/// </remarks>
[RequiresUnreferencedCode("Uses reflection to analyze generic types")]
[RequiresDynamicCode("Uses reflection to analyze generic types")]
internal sealed class ReflectionGenericConstraintViolations(
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors
        | DynamicallyAccessedMemberTypes.NonPublicConstructors
        | DynamicallyAccessedMemberTypes.PublicMethods
        | DynamicallyAccessedMemberTypes.NonPublicMethods
        | DynamicallyAccessedMemberTypes.PublicProperties)] Type genericTypeDefinition,
    MethodInfo[] testMethods)
{
    private Dictionary<MethodInfo, List<string>>? _messagesByMethod;

    /// <summary>
    /// Records <paramref name="typeArguments"/> as a violation for every test method when they break
    /// the class's constraints. Returns <c>true</c> when they do, so the caller skips the instantiation.
    /// </summary>
    public bool TryAddClassViolation(Type[] typeArguments)
    {
        var message = ReflectionGenericTypeResolver.FindConstraintViolation(genericTypeDefinition, typeArguments);
        if (message == null)
        {
            return false;
        }

        foreach (var testMethod in testMethods)
        {
            Add(testMethod, message);
        }

        return true;
    }

    /// <summary>
    /// For a non-generic test method of the generic class, records each method-level
    /// <see cref="ArgumentsAttribute"/> row whose values infer class type arguments that break the
    /// class's constraints, as the source generator does.
    /// </summary>
    /// <remarks>
    /// Only invalid rows are reported here. Running the valid rows of such methods is tracked by #7106.
    /// When <see cref="GenerateGenericTestAttribute"/> or a class-level data source already supplies the
    /// class type arguments (<paramref name="classDataSuppliesTypeArguments"/>), method rows do not infer them,
    /// so nothing is reported. A class [Arguments] row whose values go to no type parameter supplies none (#7209).
    /// </remarks>
    public void AddMethodRowViolations(bool classDataSuppliesTypeArguments)
    {
        if (classDataSuppliesTypeArguments
            || genericTypeDefinition.IsDefined(typeof(GenerateGenericTestAttribute), inherit: false))
        {
            return;
        }

        var classGenericParameters = genericTypeDefinition.GetGenericArguments();

        foreach (var testMethod in testMethods)
        {
            if (testMethod.IsGenericMethodDefinition)
            {
                continue;
            }

            var parameters = testMethod.GetParameters();

            foreach (var argumentsAttribute in testMethod.GetCustomAttributes<ArgumentsAttribute>(inherit: false))
            {
                // The same inference that builds the instantiations: CancellationToken parameters are skipped,
                // and [Arguments(null)] (a null params array) infers object, as in the source generator (#7141)
                var typeArguments = ReflectionTestDataCollector.InferClassTypeArgumentsFromMethodRow(
                    classGenericParameters, parameters, argumentsAttribute, nullValuesArrayInfersObject: true);
                if (typeArguments == null)
                {
                    continue;
                }

                var message = ReflectionGenericTypeResolver.FindConstraintViolation(genericTypeDefinition, typeArguments);
                if (message != null)
                {
                    Add(testMethod, message);
                }
            }

            // A typed source's declared class types (ClassDataSource<int>) that break the constraints are reported,
            // as the generator reports them (#7904 review).
            foreach (var dataSource in ReflectionAttributeExtractor.ExtractDataSources(testMethod))
            {
                if (dataSource is not ArgumentsAttribute and not MethodDataSourceAttribute
                    && ReflectionTestDataCollector.InferClassTypesFromTypedMethodSource(dataSource, classGenericParameters.Length) is { } typedTypes
                    && ReflectionGenericTypeResolver.FindConstraintViolation(genericTypeDefinition, typedTypes) is { } typedMessage)
                {
                    Add(testMethod, typedMessage);
                }
            }

            // A [MethodDataSource] whose declared rows infer class types that break the constraints is reported too,
            // after the literal rows, as the generator reports it (#7885).
            foreach (var methodDataSource in testMethod.GetCustomAttributes<MethodDataSourceAttribute>(inherit: false))
            {
                if (ReflectionTestDataCollector.InferClassTypesFromMethodDataSource(genericTypeDefinition, methodDataSource, parameters, classGenericParameters) is { } typeArguments
                    && ReflectionGenericTypeResolver.FindConstraintViolation(genericTypeDefinition, typeArguments) is { } message)
                {
                    Add(testMethod, message);
                }
            }
        }
    }

    /// <summary>
    /// Creates one metadata per test method with violations. Each violation becomes one failed test.
    /// </summary>
    public IEnumerable<TestMetadata> CreateMetadata()
    {
        if (_messagesByMethod == null)
        {
            yield break;
        }

        foreach (var testMethod in testMethods)
        {
            if (!_messagesByMethod.TryGetValue(testMethod, out var messages))
            {
                continue;
            }

            var testAttribute = testMethod.GetCustomAttribute<TestAttribute>();

            yield return GenericConstraintViolationTestMetadata.Create(
                genericTypeDefinition,
                testMethod.Name,
                ReflectionMetadataBuilder.CreateMethodMetadata(genericTypeDefinition, testMethod),
                testAttribute?.File ?? "Unknown",
                testAttribute?.Line ?? 0,
                messages,
                () => TestBuilder.ScopeRowAttributesToTest(
                    // Data sources are excluded before construction, so a throwing data-source
                    // constructor cannot replace the constraint failure (#7671).
                    MetadataExtensions.GetCustomAttributesExceptDataSources(testMethod, genericTypeDefinition),
                    null, null));
        }
    }

    private void Add(MethodInfo testMethod, string message)
    {
        _messagesByMethod ??= [];
        if (!_messagesByMethod.TryGetValue(testMethod, out var messages))
        {
            messages = [];
            _messagesByMethod[testMethod] = messages;
        }

        messages.Add(message);
    }
}
