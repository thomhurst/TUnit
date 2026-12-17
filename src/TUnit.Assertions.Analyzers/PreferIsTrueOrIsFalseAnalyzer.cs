using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using TUnit.Assertions.Analyzers.Extensions;

namespace TUnit.Assertions.Analyzers;

/// <summary>
/// Detects usage of .IsEqualTo(true) or .IsEqualTo(false) and suggests using
/// .IsTrue() or .IsFalse() instead for clearer intent and better error messages.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public class PreferIsTrueOrIsFalseAnalyzer : ConcurrentDiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(Rules.PreferIsTrueOrIsFalseOverIsEqualToBool);

    public override void InitializeInternal(AnalysisContext context)
    {
        context.RegisterOperationAction(AnalyzeOperation, OperationKind.Invocation);
    }

    private void AnalyzeOperation(OperationAnalysisContext context)
    {
        if (context.Operation is not IInvocationOperation invocationOperation)
        {
            return;
        }

        var targetMethod = invocationOperation.TargetMethod;

        if (targetMethod.Name != "IsEqualTo")
        {
            return;
        }

        // Check that this is a TUnit assertion method
        if (!IsTUnitAssertionMethod(targetMethod))
        {
            return;
        }

        // Find the 'expected' parameter - for extension methods, the first parameter
        // is the 'this' parameter, so we need to find the right one by name
        var expectedArgument = invocationOperation.Arguments
            .FirstOrDefault(a => a.Parameter?.Name == "expected");

        if (expectedArgument is null)
        {
            return;
        }

        var boolValue = GetBooleanConstantValue(expectedArgument.Value);

        if (boolValue is null)
        {
            return;
        }

        var suggestedMethod = boolValue.Value ? "IsTrue" : "IsFalse";
        var literalText = boolValue.Value ? "true" : "false";

        // Only suggest the replacement when the extension actually binds for this receiver: the
        // generated IsTrue/IsFalse extensions exist for IAssertionSource<bool>, IAssertionSource<bool?>
        // and, since the object overloads, IAssertionSource<object?>. For any other TValue the advice
        // would point at a method that does not compile (TUnit #7982).
        if (!HasBooleanAssertionExtension(invocationOperation))
        {
            return;
        }

        context.ReportDiagnostic(
            Diagnostic.Create(
                Rules.PreferIsTrueOrIsFalseOverIsEqualToBool,
                invocationOperation.Syntax.GetLocation(),
                suggestedMethod,
                literalText)
        );
    }

    private static bool HasBooleanAssertionExtension(IInvocationOperation invocationOperation)
    {
        // The receiver may be a concrete assertion (e.g. ValueAssertion<bool>) rather than the
        // interface itself, so walk its interfaces for IAssertionSource<TValue> too. A generic
        // TValue of a test class is not bool-like, so it gives no suggestion.
        var receiverType = GetReceiverType(invocationOperation);

        if (receiverType is null)
        {
            return false;
        }

        return receiverType.AllInterfaces
            .Append(receiverType as INamedTypeSymbol)
            .OfType<INamedTypeSymbol>()
            .Where(i => i.OriginalDefinition is INamedTypeSymbol { Name: "IAssertionSource" } definition &&
                        definition.ContainingNamespace.ToDisplayString() == "TUnit.Assertions.Core")
            .SelectMany(i => i.TypeArguments)
            .Any(IsBoolLike);
    }

    /// <summary>
    /// Returns the type the extension method is called on. Newer Roslyn exposes it as the
    /// invocation's instance; older versions pass it as the extension's first argument.
    /// </summary>
    private static ITypeSymbol? GetReceiverType(IInvocationOperation invocationOperation)
    {
        if (invocationOperation.Instance?.Type is { } instanceType)
        {
            return instanceType;
        }

        return invocationOperation.TargetMethod.IsExtensionMethod &&
               invocationOperation.Arguments.Length > 0
            ? invocationOperation.Arguments[0].Value.Type
            : null;
    }

    private static bool IsBoolLike(ITypeSymbol valueArgument) =>
        valueArgument.SpecialType is SpecialType.System_Boolean or SpecialType.System_Object ||
        (valueArgument is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable &&
         nullable.TypeArguments[0].SpecialType == SpecialType.System_Boolean);

    private static bool IsTUnitAssertionMethod(IMethodSymbol method)
    {
        // Check if the return type is in the TUnit.Assertions namespace
        if (method.ReturnType?.ContainingNamespace.IsInTUnitAssertionsNamespace() == true)
        {
            return true;
        }

        // Check if the containing type is in the TUnit.Assertions namespace
        if (method.ContainingType?.ContainingNamespace.IsInTUnitAssertionsNamespace() == true)
        {
            return true;
        }

        return false;
    }

    private static bool? GetBooleanConstantValue(IOperation operation)
    {
        // Direct literal check
        if (operation is ILiteralOperation { ConstantValue: { HasValue: true, Value: bool directValue } })
        {
            return directValue;
        }

        // Check through constant value
        if (operation.ConstantValue is { HasValue: true, Value: bool constantValue })
        {
            return constantValue;
        }

        // Check through conversion (e.g., implicit conversions)
        if (operation is IConversionOperation conversionOperation)
        {
            return GetBooleanConstantValue(conversionOperation.Operand);
        }

        return null;
    }
}
