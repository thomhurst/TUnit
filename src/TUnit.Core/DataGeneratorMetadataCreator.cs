using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using TUnit.Core.Enums;
using TUnit.Core.Helpers;

namespace TUnit.Core;

internal static class DataGeneratorMetadataCreator
{
    public static DataGeneratorMetadata CreateDataGeneratorMetadata(
        TestMetadata testMetadata,
        string testSessionId,
        DataGeneratorType generatorType,
        object? testClassInstance,
        object?[]? classInstanceArguments,
        TestBuilderContextAccessor contextAccessor,
        Func<Type, Task<object?>>? instanceFactory = null)
    {
        // Determine which parameters we're generating for
        var parametersToGenerate = generatorType == DataGeneratorType.ClassParameters
            ? testMetadata.MethodMetadata.Class.Parameters
            : testMetadata.MethodMetadata.Parameters;

        // Filter out CancellationToken parameters (supplied by the engine wherever they are declared)
        if (generatorType == DataGeneratorType.TestParameters)
        {
            parametersToGenerate = FilterOutCancellationToken(parametersToGenerate);
        }

        IMemberMetadata[] membersToGenerate;
        if (generatorType == DataGeneratorType.Property)
        {
            if (testMetadata.PropertyDataSources.Length > 0)
            {
                var propertyMetadataList = new List<PropertyMetadata>();
                var allProperties = testMetadata.MethodMetadata.Class.Properties;

                // Build a name -> metadata lookup once (O(N)) so the per-data-source
                // resolution below is O(1) instead of an O(N*M) FirstOrDefault scan.
                var propertiesByName = new Dictionary<string, PropertyMetadata>(allProperties.Length, StringComparer.Ordinal);
                foreach (var property in allProperties)
                {
                    propertiesByName[property.Name] = property;
                }

                foreach (var propertyDataSource in testMetadata.PropertyDataSources)
                {
                    if (propertiesByName.TryGetValue(propertyDataSource.PropertyName, out var matchingProperty))
                    {
                        propertyMetadataList.Add(matchingProperty);
                    }
                }

                membersToGenerate = [.. propertyMetadataList];
            }
            else
            {
                membersToGenerate = testMetadata.MethodMetadata.Class.Properties;
            }
        }
        else
        {
            membersToGenerate = [..parametersToGenerate];
        }

        return new DataGeneratorMetadata
        {
            TestBuilderContext = contextAccessor,
            MembersToGenerate = membersToGenerate,
            TestInformation = testMetadata.MethodMetadata,
            Type = generatorType,
            TestSessionId = testSessionId,
            TestClassInstance = testClassInstance,
            ClassInstanceArguments = classInstanceArguments,
            InstanceFactory = instanceFactory
        };
    }

    /// <summary>
    /// Creates DataGeneratorMetadata for reflection-based test discovery.
    /// Used when discovering tests and expanding data sources during the discovery phase.
    /// </summary>
    public static DataGeneratorMetadata CreateForReflectionDiscovery(
        MethodMetadata methodMetadata,
        DataGeneratorType generatorType,
        string testSessionId = "reflection-discovery")
    {
        // Determine which members we're generating for based on type
        IMemberMetadata[] membersToGenerate = generatorType switch
        {
            DataGeneratorType.ClassParameters => methodMetadata.Class.Parameters,
            DataGeneratorType.TestParameters => FilterOutCancellationToken(methodMetadata.Parameters),
            DataGeneratorType.Property => methodMetadata.Class.Properties,
            _ => []
        };

        return new DataGeneratorMetadata
        {
            TestBuilderContext = new TestBuilderContextAccessor(new TestBuilderContext
            {
                TestMetadata = null!, // Not available during discovery
            }),
            MembersToGenerate = membersToGenerate,
            TestInformation = methodMetadata,
            Type = generatorType,
            TestSessionId = testSessionId,
            TestClassInstance = null,
            ClassInstanceArguments = null
        };
    }

    /// <summary>
    /// Creates minimal DataGeneratorMetadata for discovery phase when inferring generic types.
    /// This is used when we need to get data from sources to determine generic type arguments.
    /// </summary>
    /// <param name="dataSource">The data source attribute.</param>
    /// <param name="existingMethodMetadata">Optional method metadata if available.</param>
    /// <param name="instanceFactory">Optional factory for creating instances with property injection.
    /// Used in reflection mode when instance data sources depend on property injection.</param>
    public static DataGeneratorMetadata CreateForGenericTypeDiscovery(
        IDataSourceAttribute dataSource,
        MethodMetadata? existingMethodMetadata = null,
        Func<Type, Task<object?>>? instanceFactory = null)
    {
        var dummyParameter = new ParameterMetadata(typeof(object))
        {
            Name = "param0",
            TypeInfo = new ConcreteType(typeof(object)),
            ReflectionInfo = null!
        };

        var discoveryMethodMetadata = existingMethodMetadata ?? new MethodMetadata
        {
            Name = "Discovery",
            Type = typeof(object),
            Class = ClassMetadata.GetOrAdd("Discovery", () => new ClassMetadata
            {
                Name = "Discovery",
                Type = typeof(object),
                Namespace = string.Empty,
                TypeInfo = new ConcreteType(typeof(object)),
                Assembly = AssemblyMetadata.GetOrAdd("Discovery", () => new AssemblyMetadata { Name = "Discovery" }),
                Parameters = [dummyParameter],
                Properties = [],
                Parent = null
            }),
            Parameters = [],
            GenericTypeCount = 0,
            ReturnTypeInfo = new ConcreteType(typeof(void)),
            ReturnType = typeof(void),
            TypeInfo = new ConcreteType(typeof(object))
        };

        return new DataGeneratorMetadata
        {
            TestBuilderContext = new TestBuilderContextAccessor(new TestBuilderContext
            {
                TestMetadata = discoveryMethodMetadata,
                DataSourceAttribute = dataSource,
            }),
            MembersToGenerate = [dummyParameter],
            TestInformation = discoveryMethodMetadata,
            Type = DataGeneratorType.ClassParameters,
            TestSessionId = "discovery",
            TestClassInstance = null,
            ClassInstanceArguments = null,
            InstanceFactory = instanceFactory
        };
    }

    /// <summary>
    /// Creates DataGeneratorMetadata for property injection scenarios.
    /// </summary>
    public static DataGeneratorMetadata CreateForPropertyInjection(
        PropertyMetadata propertyMetadata,
        MethodMetadata? methodMetadata,
        IDataSourceAttribute dataSource,
        string testSessionId,
        TestContext? testContext = null,
        object? testClassInstance = null,
        TestContextEvents? events = null,
        ConcurrentDictionary<string, object?>? objectBag = null)
    {
        TestBuilderContext testBuilderContext;
        if (testContext != null)
        {
            testBuilderContext = TestBuilderContext.FromTestContext(testContext, dataSource);
        }
        else if (methodMetadata != null)
        {
            testBuilderContext = new TestBuilderContext
            {
                Events = events ?? new TestContextEvents(),
                TestMetadata = methodMetadata,
                DataSourceAttribute = dataSource,
            };
            if (objectBag != null)
            {
                testBuilderContext.StateBag = objectBag;
            }
        }
        else
        {
            testBuilderContext = events == null
                ? TestSessionContext.GlobalStaticPropertyContext
                : new TestBuilderContext
                {
                    TestMetadata = TestSessionContext.GlobalStaticPropertyContext.TestMetadata,
                    Events = events,
                    DataSourceAttribute = dataSource,
                    StateBag = objectBag ?? new ConcurrentDictionary<string, object?>()
                };
        }

        return new DataGeneratorMetadata
        {
            TestBuilderContext = new TestBuilderContextAccessor(testBuilderContext),
            MembersToGenerate = [propertyMetadata],
            TestInformation = methodMetadata,
            PropertyFixtureType = testContext?.Metadata.TestDetails.ClassType,
            Type = DataGeneratorType.Property,
            TestSessionId = testSessionId,
            TestClassInstance = testClassInstance ?? testContext?.Metadata.TestDetails.ClassInstance,
            ClassInstanceArguments = testContext?.Metadata.TestDetails.TestClassArguments ?? []
        };
    }

    /// <summary>
    /// Creates DataGeneratorMetadata for property injection using PropertyInfo (reflection mode).
    /// This method is only called in reflection mode, not in source-generated/AOT scenarios.
    /// </summary>
    public static DataGeneratorMetadata CreateForPropertyInjection(
        PropertyInfo property,
        Type containingType,
        MethodMetadata? methodMetadata,
        IDataSourceAttribute dataSource,
        string testSessionId,
        TestContext? testContext = null,
        object? testClassInstance = null,
        TestContextEvents? events = null,
        ConcurrentDictionary<string, object?>? objectBag = null)
        => CreateForPropertyInjection(property, containingType, methodMetadata, dataSource, testSessionId, testContext, testClassInstance, events, objectBag, property);

    [UnconditionalSuppressMessage("Trimming", "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access",
        Justification = "This method is only used in reflection mode. In AOT/source-gen mode, property injection uses compile-time generated PropertyMetadata.")]
    [UnconditionalSuppressMessage("AOT", "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling",
        Justification = "This method is only used in reflection mode. In AOT/source-gen mode, property injection uses compile-time generated PropertyMetadata.")]
    [UnconditionalSuppressMessage("Trimming", "IL2072:Target parameter argument does not satisfy \'DynamicallyAccessedMembersAttribute\' in call to target method. The return value of the source method does not have matching annotations.")]
    internal static DataGeneratorMetadata CreateForPropertyInjection(
        PropertyInfo property,
        Type containingType,
        MethodMetadata? methodMetadata,
        IDataSourceAttribute dataSource,
        string testSessionId,
        TestContext? testContext,
        object? testClassInstance,
        TestContextEvents? events,
        ConcurrentDictionary<string, object?>? objectBag,
        PropertyInfo? readableProperty)
    {
        var propertyMetadata = new PropertyMetadata
        {
            IsStatic = property.GetMethod?.IsStatic ?? false,
            Name = property.Name,
            ClassMetadata = GetClassMetadataForType(containingType),
            Type = property.PropertyType,
            ReflectionInfo = property,
            Getter = parent => readableProperty is { CanRead: true } readable ? readable.GetValue(parent) : null,
            ContainingTypeMetadata = GetClassMetadataForType(containingType)
        };

        return CreateForPropertyInjection(
            propertyMetadata,
            methodMetadata,
            dataSource,
            testSessionId,
            testContext,
            testClassInstance,
            events,
            objectBag);
    }

    /// <summary>
    /// Removes CancellationToken parameters, which take no row value: the engine passes the test's
    /// token to them wherever they are declared. Returns <paramref name="parameters"/> itself when
    /// there are none.
    /// </summary>
    /// <remarks>Keep in step with the other copies of this rule: TUnit0001 (<c>ParameterExtensions.WithoutTestMethodCancellationTokens</c>), the generator (<c>TestMetadataGenerator.GetDataParameters</c>), the runtime (<c>DataGeneratorMetadataCreator.FilterOutCancellationToken</c>, <c>DataUnwrapper</c>) and reflection discovery (<c>ReflectionTestMetadata</c>, <c>ReflectionTestDataCollector</c>).</remarks>
    private static ParameterMetadata[] FilterOutCancellationToken(ParameterMetadata[] parameters)
    {
        var tokenCount = 0;
        foreach (var parameter in parameters)
        {
            if (parameter.Type == typeof(CancellationToken))
            {
                tokenCount++;
            }
        }

        if (tokenCount == 0)
        {
            return parameters;
        }

        var filtered = new ParameterMetadata[parameters.Length - tokenCount];
        var index = 0;
        foreach (var parameter in parameters)
        {
            if (parameter.Type != typeof(CancellationToken))
            {
                filtered[index++] = parameter;
            }
        }

        return filtered;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access",
        Justification = "This helper is only used in reflection mode. In AOT/source-gen mode, class metadata is generated at compile time.")]
    [UnconditionalSuppressMessage("Trimming", "IL2070:Target method return value does not satisfy 'DynamicallyAccessedMembersAttribute'",
        Justification = "This helper is only used in reflection mode. In AOT/source-gen mode, class metadata is generated at compile time.")]
    [UnconditionalSuppressMessage("Trimming", "IL2072:Target parameter argument does not satisfy \'DynamicallyAccessedMembersAttribute\' in call to target method. The return value of the source method does not have matching annotations.")]
    [UnconditionalSuppressMessage("Trimming", "IL2067:Target parameter argument does not satisfy \'DynamicallyAccessedMembersAttribute\' in call to target method. The parameter of method does not have matching annotations.")]
    private static ClassMetadata GetClassMetadataForType(Type type)
    {
        return ClassMetadata.GetOrAdd(type.FullName ?? type.Name, () =>
        {
            var constructor = PropertyInjection.ClassMetadataHelper.GetParameterConstructor(type.GetConstructors(BindingFlags.Public | BindingFlags.Instance));

            var constructorParameters = constructor?.GetParameters().Select((p, i) => new ParameterMetadata(p.ParameterType)
            {
                Name = p.Name ?? $"param{i}",
                TypeInfo = new ConcreteType(p.ParameterType),
                ReflectionInfo = p
            }).ToArray() ?? [];

            return PropertyInjection.ClassMetadataHelper.WithProperties(new ClassMetadata
            {
                Type = type,
                TypeInfo = new ConcreteType(type),
                Name = TypeNameFormatter.GetNameWithoutGenericArity(type),
                Namespace = type.Namespace ?? string.Empty,
                Assembly = AssemblyMetadata.GetOrAdd(type.Assembly.GetName().Name ?? type.Assembly.GetName().FullName ?? "Unknown", () => new AssemblyMetadata
                {
                    Name = type.Assembly.GetName().Name ?? type.Assembly.GetName().FullName ?? "Unknown"
                }),
                Properties = [],
                Parameters = constructorParameters,
                Parent = type.DeclaringType != null ? GetClassMetadataForType(type.DeclaringType) : null
            });
        });
    }
}
