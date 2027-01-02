using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Core.SourceGenerator.CodeGenerators.Helpers;
using TUnit.Core.SourceGenerator.CodeGenerators.Writers;
using TUnit.Core.SourceGenerator.Extensions;
using TUnit.Core.SourceGenerator.Helpers;

namespace TUnit.Core.SourceGenerator.Models;

public record CompilationContext(CSharpCompilation Compilation, AttributeWriter AttributeWriter, WellKnownTypes WellKnownTypes)
{
    private MethodDataSourceRowTypes? _methodDataSourceRowTypes;

    /// <summary>
    /// The generic definitions used to unwrap [MethodDataSource] row types, looked up once per compilation
    /// on first use. A race only repeats the lookups: both instances hold the same symbols.
    /// </summary>
    public MethodDataSourceRowTypes MethodDataSourceRowTypes => _methodDataSourceRowTypes ??= new MethodDataSourceRowTypes(Compilation);

    /// <summary>
    /// The row settings reader of each data source attribute class, which depends on the class alone and would
    /// otherwise be worked out again for every usage. Keyed including nullability because it holds type names.
    /// </summary>
    private readonly ConcurrentDictionary<INamedTypeSymbol, string?> _rowMetadataReaders = new(SymbolEqualityComparer.IncludeNullability);

    private readonly ConcurrentDictionary<IAssemblySymbol, AssemblyAttributeInfo> _assemblyAttributeInfos =
        new(SymbolEqualityComparer.Default);

    private readonly ConcurrentDictionary<INamedTypeSymbol, ClassAttributeInfo> _classAttributeInfos =
        new(SymbolEqualityComparer.Default);

    private AssemblyAttributeInfo? _compilationAssemblyInfo;

    public string? GetRowMetadataReader(INamedTypeSymbol attributeClass)
    {
        if (!_rowMetadataReaders.TryGetValue(attributeClass, out var reader))
        {
            reader = _rowMetadataReaders.GetOrAdd(attributeClass, DataSourceRowMetadataReader.TryCreate(attributeClass, Compilation));
        }

        return reader;
    }

    public AssemblyAttributeInfo GetAssemblyAttributeInfo(IAssemblySymbol assembly)
    {
        if (SymbolEqualityComparer.Default.Equals(assembly, Compilation.Assembly))
        {
            return _compilationAssemblyInfo ??= AssemblyAttributeInfo.Create(assembly, AttributeWriter);
        }

        return _assemblyAttributeInfos.GetOrAdd(assembly, symbol => AssemblyAttributeInfo.Create(symbol, AttributeWriter));
    }

    public ClassAttributeInfo GetClassAttributeInfo(INamedTypeSymbol typeSymbol)
    {
        return _classAttributeInfos.GetOrAdd(typeSymbol, symbol => ClassAttributeInfo.Create(symbol, AttributeWriter));
    }
}

/// <summary>
/// Per-compilation view of an assembly's filter attributes, computed once per assembly.
/// </summary>
public sealed class AssemblyAttributeInfo
{
    private AssemblyAttributeInfo(
        AttributeData[] writableAttributes,
        string[] categories,
        string[] properties,
        int? repeatCount)
    {
        WritableAttributes = writableAttributes;
        Categories = categories;
        Properties = properties;
        RepeatCount = repeatCount;
    }

    public AttributeData[] WritableAttributes { get; }

    public string[] Categories { get; }

    public string[] Properties { get; }

    public int? RepeatCount { get; }

    internal static AssemblyAttributeInfo Create(IAssemblySymbol assembly, AttributeWriter attributeWriter)
    {
        List<AttributeData>? writableAttributes = null;
        HashSet<string>? categories = null;
        List<string>? properties = null;
        int? repeatCount = null;

        foreach (var attribute in assembly.GetAttributes())
        {
            if (attributeWriter.CanWriteAttribute(attribute))
            {
                (writableAttributes ??= []).Add(attribute);
            }

            if (attribute.TryGetCategory(out var category))
            {
                (categories ??= new HashSet<string>()).Add(category);
            }

            if (attribute.TryGetProperty(out var property))
            {
                var propertyList = properties ??= [];
                if (!propertyList.Contains(property))
                {
                    propertyList.Add(property);
                }
            }

            if (repeatCount is null && attribute.TryGetRepeatCount(out var count))
            {
                repeatCount = count;
            }
        }

        return new AssemblyAttributeInfo(
            writableAttributes?.ToArray() ?? Array.Empty<AttributeData>(),
            categories is null ? Array.Empty<string>() : categories.ToArray(),
            properties?.ToArray() ?? Array.Empty<string>(),
            repeatCount);
    }
}

/// <summary>
/// Per-compilation view of a type's attributes and inherited filter data, computed once per type.
/// </summary>
public sealed class ClassAttributeInfo
{
    private ClassAttributeInfo(
        AttributeData[] attributesIncludingBaseTypes,
        AttributeData[] writableAttributesIncludingBaseTypes,
        string[] categories,
        string[] properties,
        int? repeatCount,
        string[] dependsOnFilters,
        AttributeData[] dependsOnAttributes,
        bool hasDataSources,
        AttributeData[] classDataSources)
    {
        AttributesIncludingBaseTypes = attributesIncludingBaseTypes;
        WritableAttributesIncludingBaseTypes = writableAttributesIncludingBaseTypes;
        Categories = categories;
        Properties = properties;
        RepeatCount = repeatCount;
        DependsOnFilters = dependsOnFilters;
        DependsOnAttributes = dependsOnAttributes;
        HasDataSources = hasDataSources;
        ClassDataSources = classDataSources;
    }

    public AttributeData[] AttributesIncludingBaseTypes { get; }

    public AttributeData[] WritableAttributesIncludingBaseTypes { get; }

    public string[] Categories { get; }

    public string[] Properties { get; }

    public int? RepeatCount { get; }

    public string[] DependsOnFilters { get; }

    public AttributeData[] DependsOnAttributes { get; }

    public bool HasDataSources { get; }

    public AttributeData[] ClassDataSources { get; }

    internal static ClassAttributeInfo Create(INamedTypeSymbol typeSymbol, AttributeWriter attributeWriter)
    {
        HashSet<string>? categories = null;
        List<string>? properties = null;
        int? repeatCount = null;
        List<string>? dependsOnFilters = null;
        List<AttributeData>? dependsOnAttributes = null;

        foreach (var attribute in typeSymbol.GetAttributes())
        {
            if (attribute.TryGetCategory(out var category))
            {
                (categories ??= new HashSet<string>()).Add(category);
            }

            if (attribute.TryGetProperty(out var property))
            {
                var propertyList = properties ??= [];
                if (!propertyList.Contains(property))
                {
                    propertyList.Add(property);
                }
            }

            if (repeatCount is null && attribute.TryGetRepeatCount(out var count))
            {
                repeatCount = count;
            }

            if (attribute.TryGetDependsOnFilter(out var filter))
            {
                var filterList = dependsOnFilters ??= [];
                if (!filterList.Contains(filter))
                {
                    filterList.Add(filter);
                }
            }

            if (attribute.IsTUnitCoreDependsOnAttribute())
            {
                (dependsOnAttributes ??= []).Add(attribute);
            }
        }

        List<AttributeData>? allAttributes = null;
        List<AttributeData>? writableAttributes = null;
        List<AttributeData>? classDataSources = null;

        foreach (var attribute in typeSymbol.GetAttributesIncludingBaseTypes())
        {
            (allAttributes ??= []).Add(attribute);

            if (attributeWriter.CanWriteAttribute(attribute))
            {
                (writableAttributes ??= []).Add(attribute);
            }

            if (DataSourceAttributeHelper.IsDataSourceAttribute(attribute.AttributeClass))
            {
                (classDataSources ??= []).Add(attribute);
            }
        }

        return new ClassAttributeInfo(
            allAttributes?.ToArray() ?? Array.Empty<AttributeData>(),
            writableAttributes?.ToArray() ?? Array.Empty<AttributeData>(),
            categories is null ? Array.Empty<string>() : categories.ToArray(),
            properties?.ToArray() ?? Array.Empty<string>(),
            repeatCount,
            dependsOnFilters?.ToArray() ?? Array.Empty<string>(),
            dependsOnAttributes?.ToArray() ?? Array.Empty<AttributeData>(),
            classDataSources is { Count: > 0 },
            classDataSources?.ToArray() ?? Array.Empty<AttributeData>());
    }
}

/// <summary>
/// The generic type definitions that wrap a [MethodDataSource] row. It holds symbols from one compilation, so,
/// like <see cref="CompilationContext"/>, it must never flow through the incremental pipeline.
/// </summary>
public sealed class MethodDataSourceRowTypes(Compilation compilation)
{
    public INamedTypeSymbol? TaskType { get; } = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1");
    public INamedTypeSymbol? ValueTaskType { get; } = compilation.GetTypeByMetadataName("System.Threading.Tasks.ValueTask`1");
    public INamedTypeSymbol? FuncType { get; } = compilation.GetTypeByMetadataName("System.Func`1");
    public INamedTypeSymbol? AsyncEnumerableType { get; } = compilation.GetTypeByMetadataName("System.Collections.Generic.IAsyncEnumerable`1");
    public INamedTypeSymbol? TestDataRowType { get; } = compilation.GetTypeByMetadataName("TUnit.Core.TestDataRow`1");
}

/// <summary>
/// Contains all the metadata about a test method discovered by the source generator.
/// </summary>
/// <remarks>
/// This is a working object used while generating code for one test. It holds symbols from a single
/// compilation, so it must never be used as an incremental pipeline value: the pipeline carries the
/// equatable <see cref="TestMethodGenerationResult"/> produced from it instead.
/// </remarks>
public sealed class TestMethodMetadata
{
    public required IMethodSymbol MethodSymbol { get; init; }
    public required INamedTypeSymbol TypeSymbol { get; init; }
    public required string FilePath { get; init; }
    public required int LineNumber { get; init; }
    public required int StartColumnNumber { get; init; }
    public required int EndLineNumber { get; init; }
    public required int EndColumnNumber { get; init; }
    public required CompilationContext CompilationContext { get; init; }
    public bool IsGenericType { get; init; }
    public bool IsGenericMethod { get; init; }

    /// <summary>
    /// All attributes on the method, stored for later use during data combination generation
    /// </summary>
    public ImmutableArray<AttributeData> MethodAttributes { get; init; } = ImmutableArray<AttributeData>.Empty;

    /// <summary>
    /// The inheritance depth of this test method.
    /// 0 = method is declared directly in the test class
    /// 1 = method is inherited from immediate base class
    /// 2 = method is inherited from base's base class, etc.
    /// </summary>
    public int InheritanceDepth { get; init; } = 0;
}
