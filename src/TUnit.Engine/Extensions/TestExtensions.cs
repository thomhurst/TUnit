using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Testing.Extensions.TrxReport.Abstractions;
using Microsoft.Testing.Platform.Capabilities.TestFramework;
using Microsoft.Testing.Platform.Extensions.Messages;
using TUnit.Core;
using TUnit.Core.Extensions;
using TUnit.Engine.Capabilities;
using TUnit.Engine.Exceptions;
using TUnit.Engine.Helpers;
using TUnit.Engine.Reporters;
#pragma warning disable TPEXP

namespace TUnit.Engine.Extensions;

internal static class TestExtensions
{
    private static bool? _cachedIsTrxEnabled;

    private static readonly ConcurrentDictionary<Assembly, string> AssemblyFullNameCache = new();
    // Changing the scope invalidates entries even when callers retain a context
    // across service-provider resets, without a global per-test dictionary.
    private static object _reportingCacheScope = new();

    private sealed class CachedTestNodeProperties
    {
        public required object Scope { get; init; }
        public required TestFileLocationProperty FileLocation { get; init; }
        public required TestMethodIdentifierProperty MethodIdentifier { get; init; }
        public TestMetadataProperty[]? CategoryProperties { get; init; }
        public TestMetadataProperty[]? CustomProperties { get; init; }
        public string? TrxFullyQualifiedTypeName { get; init; }
        public TrxCategoriesProperty? TrxCategories { get; init; }
    }

    internal static void ClearCaches()
    {
        AssemblyFullNameCache.Clear();
        Volatile.Write(ref _reportingCacheScope, new object());
        TestContext.ClearReportingCaches();
        _cachedIsTrxEnabled = null;
    }

    private static string GetCachedAssemblyFullName(Assembly assembly)
    {
        return AssemblyFullNameCache.GetOrAdd(assembly, static a => a.GetName().FullName);
    }

    private static CachedTestNodeProperties GetOrCreateCachedProperties(TestContext testContext)
    {
        var scope = Volatile.Read(ref _reportingCacheScope);
        if (Volatile.Read(ref testContext.CachedReportingProperties) is CachedTestNodeProperties cached &&
            ReferenceEquals(cached.Scope, scope))
        {
            return cached;
        }

        var properties = CreateCachedProperties(testContext, scope);
        Volatile.Write(ref testContext.CachedReportingProperties, properties);
        // A reset may have swept this context while its properties were being
        // created. Do not retain an entry published after that sweep.
        if (!ReferenceEquals(scope, Volatile.Read(ref _reportingCacheScope)))
        {
            Interlocked.CompareExchange(ref testContext.CachedReportingProperties, null, properties);
        }
        return properties;

        static CachedTestNodeProperties CreateCachedProperties(TestContext testContext, object scope)
        {
            var testDetails = testContext.Metadata.TestDetails;

            var fileLocation = new TestFileLocationProperty(testDetails.TestFilePath, new LinePositionSpan(
                new LinePosition(testDetails.TestLineNumber, testDetails.TestStartColumnNumber),
                new LinePosition(
                    testDetails.TestEndLineNumber > 0 ? testDetails.TestEndLineNumber : testDetails.TestLineNumber,
                    testDetails.TestEndColumnNumber)
            ));

            var methodIdentifier = new TestMethodIdentifierProperty(
                @namespace: testDetails.MethodMetadata.Class.Type.Namespace ?? "",
                assemblyFullName: GetCachedAssemblyFullName(testDetails.MethodMetadata.Class.Type.Assembly),
                typeName: testContext.GetClassTypeName(),
                methodName: testDetails.MethodName,
                parameterTypeFullNames: CreateParameterTypeArray(testDetails.MethodMetadata.Parameters),
                returnTypeFullName: MetadataTypeNameFormatter.GetMetadataFullName(testDetails.ReturnType),
                methodArity: testDetails.MethodMetadata.GenericTypeCount
            );

            var categories = testDetails.CategoriesIfCreated;
            TestMetadataProperty[]? categoryProps = null;
            if (categories is { Count: > 0 })
            {
                categoryProps = new TestMetadataProperty[categories.Count];
                for (var i = 0; i < categories.Count; i++)
                {
                    categoryProps[i] = new TestMetadataProperty(categories[i]);
                }
            }

            var customProperties = testDetails.CustomPropertiesIfCreated;
            TestMetadataProperty[]? customProps = null;
            if (customProperties is { Count: > 0 })
            {
                var count = 0;
                foreach (var prop in customProperties)
                {
                    count += prop.Value.Count;
                }

                customProps = new TestMetadataProperty[count];
                var idx = 0;
                foreach (var prop in customProperties)
                {
                    foreach (var value in prop.Value)
                    {
                        customProps[idx++] = new TestMetadataProperty(prop.Key, value);
                    }
                }
            }

            var trxTypeName = GetReportedClassFullName(testDetails.MethodMetadata.Class.Type) ?? GetReportedClassFullName(testDetails.ClassType) ?? "UnknownType";

            TrxCategoriesProperty? trxCategories = null;
            if (categories is { Count: > 0 })
            {
                trxCategories = new TrxCategoriesProperty([..categories]);
            }

            return new CachedTestNodeProperties
            {
                Scope = scope,
                FileLocation = fileLocation,
                MethodIdentifier = methodIdentifier,
                CategoryProperties = categoryProps,
                CustomProperties = customProps,
                TrxFullyQualifiedTypeName = trxTypeName,
                TrxCategories = trxCategories
            };
        }
    }

    internal static TestNode ToTestNode(this TestContext testContext, TestNodeStateProperty stateProperty, IReadOnlyList<Artifact>? artifacts = null)
    {
        var testDetails = testContext.Metadata.TestDetails ?? throw new ArgumentNullException(nameof(testContext.Metadata.TestDetails));

        var isFinalState = stateProperty.IsFinalState();

        var isTrxEnabled = isFinalState && IsTrxEnabled(testContext);

        var cachedProps = GetOrCreateCachedProperties(testContext);

        var propertyBag = new PropertyBag();
        propertyBag.Add(stateProperty);
        propertyBag.Add(cachedProps.FileLocation);
        propertyBag.Add(cachedProps.MethodIdentifier);

        if (cachedProps.CategoryProperties != null)
        {
            foreach (var property in cachedProps.CategoryProperties)
            {
                propertyBag.Add(property);
            }
        }

        if (cachedProps.CustomProperties != null)
        {
            foreach (var property in cachedProps.CustomProperties)
            {
                propertyBag.Add(property);
            }
        }

        artifacts ??= testContext.Artifacts;
        if (isFinalState && artifacts.Count > 0)
        {
            foreach (var artifact in artifacts)
            {
                propertyBag.Add(new FileArtifactProperty(artifact.File, artifact.DisplayName, artifact.Description));
            }
        }

        string? output = null;
        string? error = null;

        if (isFinalState)
        {
            output = testContext.GetStandardOutput();
            error = testContext.GetErrorOutput();

            if (!string.IsNullOrEmpty(output))
            {
                propertyBag.Add(new StandardOutputProperty(output));
            }

            if (!string.IsNullOrEmpty(error))
            {
                propertyBag.Add(new StandardErrorProperty(error));
            }
        }

        if (isFinalState && isTrxEnabled)
        {
            propertyBag.Add(new TrxFullyQualifiedTypeNameProperty(cachedProps.TrxFullyQualifiedTypeName!));

            if (cachedProps.TrxCategories != null)
            {
                propertyBag.Add(cachedProps.TrxCategories);
            }

            var trxMessages = GetTrxMessages(testContext, output, error);
            if (trxMessages.Length > 0)
            {
                propertyBag.Add(new TrxMessagesProperty(trxMessages));
            }

            if (stateProperty is ErrorTestNodeStateProperty or FailedTestNodeStateProperty or TimeoutTestNodeStateProperty)
            {
                var (exception, explanation) = GetException(stateProperty);

                if (exception is not null)
                {
                    // A TRX ErrorInfo only carries a message and a stack trace, so fold the inner-exception
                    // chain into both (#1327). IDE clients already receive a FlattenedException (no inner
                    // chain, so this is a no-op); console clients still hand over the full chain here.
                    var folded = FlattenedException.Wrap(exception);

                    propertyBag.Add(new TrxExceptionProperty(
                        folded.Message,
                        string.IsNullOrEmpty(folded.StackTrace) ? null : folded.StackTrace));
                }
                else if (!string.IsNullOrEmpty(explanation))
                {
                    propertyBag.Add(new TrxExceptionProperty(explanation, string.Empty));
                }
            }
        }

        if (isFinalState)
        {
            propertyBag.Add(GetTimingProperty(testContext, testContext.Execution.TestStart.GetValueOrDefault()));
        }

        // Carry failed-retry history to reporters. Only the final update is emitted per test, so
        // this is the one chance to surface the per-attempt list captured during execution.
        if (isFinalState && testContext.RetryAttempts is { Count: > 0 } retryAttempts)
        {
            // Defensive copy: the live List<TestResult> on the TestContext could otherwise
            // be mutated after the property is published.
            propertyBag.Add(new TUnitRetryAttemptsProperty([.. retryAttempts]));
        }

        var testNode = new TestNode
        {
            Uid = new TestNodeUid(testDetails.TestId),
            DisplayName = testContext.GetDisplayName(),
            Properties = propertyBag
        };

        if (isFinalState)
        {
            // Placeholders and failures before execution do not reach the
            // coordinator's registry cleanup. The node owns its property snapshot.
            Volatile.Write(ref testContext.CachedReportingProperties, null);
        }

        return testNode;
    }

    private static (Exception? Exception, string? Reason) GetException(TestNodeStateProperty stateProperty)
    {
        if (stateProperty is ErrorTestNodeStateProperty errorState)
        {
            return (errorState.Exception, errorState.Explanation);
        }

        if (stateProperty is FailedTestNodeStateProperty failedState)
        {
            return (failedState.Exception, failedState.Explanation);
        }

        if (stateProperty is TimeoutTestNodeStateProperty timeoutState)
        {
            return (timeoutState.Exception, timeoutState.Explanation);
        }

        return (null, null);
    }

    private static int EstimateCount(TestContext testContext, TestNodeStateProperty stateProperty, bool isTrxEnabled)
    {
        var isFinalState = stateProperty.IsFinalState();

        var testDetails = testContext.Metadata.TestDetails ?? throw new ArgumentNullException(nameof(testContext.Metadata.TestDetails));

        var count = 3; // State + FileLocation + MethodIdentifier

        count += testDetails.CustomPropertiesIfCreated?.Count ?? 0;
        var categoryCount = testDetails.CategoriesIfCreated?.Count ?? 0;
        count += categoryCount;

        if (isFinalState)
        {
            count += 3; // Timing + StdOut + StdErr;
        }

        if (isTrxEnabled)
        {
            count += 2; // TRX TypeName + TRX Messages

            if (categoryCount > 0)
            {
                count += 1; // TRX Categories
            }

            if (stateProperty is ErrorTestNodeStateProperty or FailedTestNodeStateProperty or TimeoutTestNodeStateProperty)
            {
                count += 1; // Trx Exception
            }
        }

        return count;
    }

    private static bool IsTrxEnabled(TestContext testContext)
    {
        if (_cachedIsTrxEnabled.HasValue)
        {
            return _cachedIsTrxEnabled.Value;
        }

        if (testContext.Services.GetService<ITestFrameworkCapabilities>() is not {} capabilities)
        {
            _cachedIsTrxEnabled = false;
            return false;
        }

        if (capabilities.GetCapability<ITrxReportCapability>() is not TrxReportCapability trxCapability)
        {
            _cachedIsTrxEnabled = false;
            return false;
        }

        _cachedIsTrxEnabled = trxCapability.IsTrxEnabled;
        return _cachedIsTrxEnabled.Value;
    }

    private static TimingProperty GetTimingProperty(TestContext testContext, DateTimeOffset overallStart)
    {
        if (overallStart == default(DateTimeOffset))
        {
            return new TimingProperty(new TimingInfo());
        }

        var end = testContext.Execution.TestEnd ?? DateTimeOffset.Now;
        var timings = testContext.Timings;
        StepTimingInfo[] stepTimings = timings.Count == 0 ? [] : new StepTimingInfo[timings.Count];
        for (var i = 0; i < stepTimings.Length; i++)
        {
            var timing = timings[i];
            stepTimings[i] = new StepTimingInfo(timing.StepName, timing.StepName, new TimingInfo(timing.Start, timing.End, timing.Duration));
        }

        return new TimingProperty(new TimingInfo(overallStart, end, end - overallStart), stepTimings);
    }

    private static TrxMessage[] GetTrxMessages(TestContext testContext, string? standardOutput, string? standardError)
    {
        var hasOutput = !string.IsNullOrEmpty(standardOutput);
        var hasError = !string.IsNullOrEmpty(standardError);
        var hasSkip = !string.IsNullOrEmpty(testContext.SkipReason);

        var count = (hasOutput ? 1 : 0) + (hasError ? 1 : 0) + (hasSkip ? 1 : 0);
        if (count == 0)
        {
            return [];
        }

        var result = new TrxMessage[count];
        var i = 0;
        if (hasOutput) result[i++] = new StandardOutputTrxMessage(standardOutput!);
        if (hasError) result[i++] = new StandardErrorTrxMessage(standardError!);
        if (hasSkip) result[i++] = new DebugOrTraceTrxMessage($"Skipped: {testContext.SkipReason}");
        return result;
    }

    /// <summary>
    /// The class name reported to TRX and JSON output. A constructed generic class is reported by its
    /// generic type definition (<c>Ns.Class`1</c>), as source-generated mode already does, so every
    /// instantiation shares one name and reflection mode does not leak assembly-qualified type arguments.
    /// </summary>
    internal static string? GetReportedClassFullName(Type type)
    {
        return type.IsConstructedGenericType
            ? type.GetGenericTypeDefinition().FullName
            : type.FullName;
    }

    private static string[] CreateParameterTypeArray(ParameterMetadata[] parameters)
    {
        if (parameters.Length == 0)
        {
            return [];
        }

        var array = new string[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            array[i] = MetadataTypeNameFormatter.GetMetadataFullName(parameters[i].Type);
        }
        return array;
    }
}
