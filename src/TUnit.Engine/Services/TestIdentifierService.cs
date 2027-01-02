using TUnit.Core;
using TUnit.Core.Helpers;
using TUnit.Engine.Building;
using TUnit.Engine.Helpers;

namespace TUnit.Engine.Services;

internal static class TestIdentifierService
{
    public static string GenerateTestId(TestMetadata metadata, TestBuilder.TestData combination)
    {
        var methodMetadata = metadata.MethodMetadata;
        var classMetadata = methodMetadata.Class;

        var constructorParameters = classMetadata.Parameters;
        var methodParameters = methodMetadata.Parameters;

        // Use ValueStringBuilder for efficient string concatenation
        var vsb = new ValueStringBuilder(stackalloc char[256]); // Pre-size for typical test ID length

        try
        {
            vsb.Append(methodMetadata.Class.Namespace);
            vsb.Append('.');
            WriteTypeNameWithGenerics(ref vsb, metadata.TestClassType);
            WriteTypeWithParameters(ref vsb, metadata.TestClassType, constructorParameters);
            vsb.Append('.');
            vsb.Append(combination.ClassDataSourceAttributeIndex);
            vsb.Append('.');
            vsb.Append(combination.ClassDataLoopIndex);
            vsb.Append('.');
            vsb.Append(metadata.TestMethodName);

            // Add method generic type arguments to ensure uniqueness for generic methods
            // e.g., GenericMethod<int> vs GenericMethod<string> should have different IDs
            AppendMethodTypeArguments(ref vsb, metadata, combination.ResolvedMethodGenericArguments);

            WriteTypeWithParameters(ref vsb, metadata.TestClassType, methodParameters);
            vsb.Append('.');
            vsb.Append(combination.MethodDataSourceAttributeIndex);
            vsb.Append('.');
            vsb.Append(combination.MethodDataLoopIndex);
            vsb.Append('.');
            vsb.Append(combination.RepeatIndex);

            // Add inheritance information to ensure uniqueness
            if (combination.InheritanceDepth > 0)
            {
                vsb.Append("_inherited");
                vsb.Append(combination.InheritanceDepth);
            }

            return vsb.ToString();
        }
        finally
        {
            vsb.Dispose();
        }
    }

    /// <summary>
    /// Generates a stable id for a deferred-enumeration placeholder (a single node that stands in for a
    /// data source whose rows are expanded at runtime). Deterministic from metadata alone so it is
    /// identical across the discovery build and the execution build (the IDE "run" filter carries this id).
    /// </summary>
    /// <remarks>
    /// Cannot collide with a real test id despite the shared <c>_Deferred</c> token: every real id from
    /// <see cref="GenerateTestId"/> has the form <c>...(ctorParams).{classIdx}.{classLoop}.Method(params).{methodIdx}.{methodLoop}.{repeat}</c>
    /// — i.e. the method name is always preceded by two numeric data-index segments and followed by three
    /// more. The placeholder id places the method name directly after the constructor params and ends in
    /// <c>_Deferred</c> with none of those numeric segments, so the two id shapes can never be equal (a
    /// method literally named <c>Foo_Deferred</c> still produces <c>...Foo_Deferred(params).i.j.k</c>, not
    /// <c>...Foo(params)_Deferred</c>). Two placeholders only match if their method+params match, which
    /// means the same method — impossible to declare twice.
    /// </remarks>
    public static string GenerateDeferredPlaceholderTestId(TestMetadata metadata)
    {
        var methodMetadata = metadata.MethodMetadata;
        var classMetadata = methodMetadata.Class;

        var constructorParameters = classMetadata.Parameters;
        var methodParameters = methodMetadata.Parameters;

        var vsb = new ValueStringBuilder(stackalloc char[256]);

        try
        {
            vsb.Append(methodMetadata.Class.Namespace);
            vsb.Append('.');
            WriteTypeNameWithGenerics(ref vsb, metadata.TestClassType);
            WriteTypeWithParameters(ref vsb, metadata.TestClassType, constructorParameters);
            vsb.Append('.');
            vsb.Append(metadata.TestMethodName);
            AppendMethodTypeArguments(ref vsb, metadata, null);
            WriteTypeWithParameters(ref vsb, metadata.TestClassType, methodParameters);
            vsb.Append("_Deferred");

            return vsb.ToString();
        }
        finally
        {
            vsb.Dispose();
        }
    }

    public static string GenerateFailedTestId(TestMetadata metadata)
    {
        // For backward compatibility, use default combination values
        return GenerateFailedTestId(metadata, new TestDataCombination());
    }

    public static string GenerateFailedTestId(TestMetadata metadata, TestDataCombination combination)
    {
        var methodMetadata = metadata.MethodMetadata;
        var classMetadata = methodMetadata.Class;

        var constructorParameters = classMetadata.Parameters;
        var methodParameters = methodMetadata.Parameters;

        // Use ValueStringBuilder for efficient string concatenation
        var vsb = new ValueStringBuilder(stackalloc char[256]); // Pre-size for typical test ID length

        try
        {
            vsb.Append(methodMetadata.Class.Namespace);
            vsb.Append('.');
            WriteTypeNameWithGenerics(ref vsb, metadata.TestClassType);
            WriteTypeWithParameters(ref vsb, metadata.TestClassType, constructorParameters);
            vsb.Append('.');
            vsb.Append(combination.ClassDataSourceIndex);
            vsb.Append('.');
            vsb.Append(combination.ClassLoopIndex);
            vsb.Append('.');
            vsb.Append(metadata.TestMethodName);
            AppendMethodTypeArguments(ref vsb, metadata, null);
            WriteTypeWithParameters(ref vsb, metadata.TestClassType, methodParameters);
            vsb.Append('.');
            vsb.Append(combination.MethodDataSourceIndex);
            vsb.Append('.');
            vsb.Append(combination.MethodLoopIndex);
            vsb.Append('.');
            vsb.Append(combination.RepeatIndex);
            vsb.Append("_DataGenerationError");

            return vsb.ToString();
        }
        finally
        {
            vsb.Dispose();
        }
    }

    /// <summary>
    /// Appends a generic-method instantiation's type arguments so that its id is unique, because every
    /// instantiation shares the bare <see cref="TestMetadata.TestMethodName"/> (#7105). Uses the
    /// arguments resolved for this test, else the fully qualified identity source-gen emits per
    /// instantiation, else the arguments the metadata was closed over. Never the display name: it drops
    /// namespaces, so <c>A.Payload</c> and <c>B.Payload</c> would collide.
    /// </summary>
    private static void AppendMethodTypeArguments(ref ValueStringBuilder vsb, TestMetadata metadata, Type[]? resolvedMethodGenericArguments)
    {
        if (resolvedMethodGenericArguments is { Length: > 0 })
        {
            AppendTypeFullNames(ref vsb, resolvedMethodGenericArguments);
        }
        else if (metadata.MethodTypeArgumentsIdentity is { } identity)
        {
            vsb.Append(identity);
        }
        else if (metadata.GenericMethodTypeArguments is { Length: > 0 } closedArguments)
        {
            AppendTypeFullNames(ref vsb, closedArguments);
        }
    }

    private static void AppendTypeFullNames(ref ValueStringBuilder vsb, Type[] types)
    {
        vsb.Append('<');
        for (var i = 0; i < types.Length; i++)
        {
            if (i > 0)
            {
                vsb.Append(',');
            }
            vsb.Append(types[i].FullName ?? types[i].Name);
        }
        vsb.Append('>');
    }

    private static void WriteTypeNameWithGenerics(ref ValueStringBuilder vsb, Type type)
    {
        // Collect the nested-type chain (inner -> outer) without allocating per-segment strings.
        var typeHierarchy = new ValueListBuilder<Type>([null!, null!, null!, null!]);
        try
        {
            var currentType = type;
            while (currentType != null)
            {
                typeHierarchy.Append(currentType);
                currentType = currentType.DeclaringType;
            }

            // Reverse to get outer-to-inner order (matches .NET Type.FullName convention for nested types).
            for (var i = typeHierarchy.Length - 1; i >= 0; i--)
            {
                if (i < typeHierarchy.Length - 1)
                {
                    vsb.Append('+');
                }
                TypeNameHelper.AppendTypeNameWithGenericArgs(ref vsb, typeHierarchy[i]);
            }
        }
        finally
        {
            typeHierarchy.Dispose();
        }
    }

    private static void WriteTypeWithParameters(ref ValueStringBuilder vsb, Type testClassType, ReadOnlySpan<ParameterMetadata> parameterTypes)
    {
        if (parameterTypes.Length == 0)
        {
            return;
        }

        var classTypeArguments = testClassType.IsGenericType && !testClassType.ContainsGenericParameters
            ? testClassType.GetGenericArguments()
            : null;

        vsb.Append('(');

        for (var i = 0; i < parameterTypes.Length; i++)
        {
            if (i > 0)
            {
                vsb.Append(", ");
            }

            WriteParameterType(ref vsb, parameterTypes[i], classTypeArguments);
        }

        vsb.Append(')');
    }

    private static void WriteParameterType(ref ValueStringBuilder vsb, ParameterMetadata parameter, Type[]? classTypeArguments)
    {
        if (parameter.TypeInfo is { } typeInfo)
        {
            WriteTypeInfo(ref vsb, typeInfo, classTypeArguments);
            if (parameter.Type.IsByRef && typeInfo is not ConcreteType)
            {
                vsb.Append('&');
            }
            return;
        }

        vsb.Append(parameter.Type.ToString());
    }

    private static void WriteTypeInfo(ref ValueStringBuilder vsb, TypeInfo typeInfo, Type[]? classTypeArguments)
    {
        switch (typeInfo)
        {
            case ConcreteType concrete:
                vsb.Append(concrete.Type.ToString());
                break;
            case GenericParameter gp:
                if (!gp.IsMethodParameter
                    && classTypeArguments is not null
                    && (uint)gp.Position < (uint)classTypeArguments.Length)
                {
                    vsb.Append(classTypeArguments[gp.Position].ToString());
                }
                else
                {
                    vsb.Append(gp.Name ?? $"T{gp.Position}");
                }
                break;
            case ArrayType array:
                WriteArrayType(ref vsb, array, classTypeArguments);
                break;
            case ConstructedGeneric constructed:
                vsb.Append(constructed.GenericDefinition.FullName ?? constructed.GenericDefinition.Name);
                vsb.Append('[');
                for (var i = 0; i < constructed.TypeArguments.Length; i++)
                {
                    if (i > 0)
                    {
                        vsb.Append(',');
                    }
                    WriteTypeInfo(ref vsb, constructed.TypeArguments[i], classTypeArguments);
                }
                vsb.Append(']');
                break;
            default:
                vsb.Append(typeInfo.ToString());
                break;
        }
    }

    private static void WriteArrayType(ref ValueStringBuilder vsb, ArrayType array, Type[]? classTypeArguments)
    {
        WriteTypeInfo(ref vsb, array.ElementType, classTypeArguments);
        vsb.Append('[');
        if (array.Rank == 1)
        {
            if (!array.IsVector)
            {
                vsb.Append('*');
            }
        }
        else
        {
            vsb.Append(',', array.Rank - 1);
        }
        vsb.Append(']');
    }
}
