using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using TUnit.Analyzers.Extensions;

namespace TUnit.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public class DisposableFieldPropertyAnalyzer : ConcurrentDiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(Rules.Dispose_Member_In_Cleanup);

    protected override void InitializeInternal(AnalysisContext context)
    {
        context.RegisterSyntaxNodeAction(AnalyzeClass, SyntaxKind.ClassDeclaration);
    }

    private void AnalyzeClass(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not ClassDeclarationSyntax classDeclarationSyntax)
        {
            return;
        }

        var namedTypeSymbol = context.SemanticModel.GetDeclaredSymbol(classDeclarationSyntax);

        if (namedTypeSymbol == null || !namedTypeSymbol.IsTestClass(context.Compilation))
        {
            return;
        }

        // Only methods declared in source have bodies to inspect; metadata base types (e.g. System.Object) contribute nothing.
        var methods = namedTypeSymbol.GetSelfAndBaseTypes()
            .SelectMany(x => x.GetMembers())
            .OfType<IMethodSymbol>()
            .Where(x => !x.DeclaringSyntaxReferences.IsDefaultOrEmpty)
            .ToArray();

        var semanticModels = new SemanticModelCache(context.SemanticModel);

        CheckMethods(context, semanticModels, methods, true);
        CheckMethods(context, semanticModels, methods, false);
    }

    private static void CheckMethods(SyntaxNodeAnalysisContext context, SemanticModelCache semanticModels, IMethodSymbol[] methods, bool isStaticMethod)
    {
        var createdObjects = new ConcurrentDictionary<ISymbol, HookLevel?>(SymbolEqualityComparer.Default);

        var methodSymbols = methods.Where(x => x.IsStatic == isStaticMethod).ToArray();

        // Check field initializers first
        CheckFieldInitializers(context, isStaticMethod, createdObjects);

        foreach (var methodSymbol in methodSymbols)
        {
            CheckSetUps(context, semanticModels, methodSymbol, createdObjects);
        }

        // Teardown analysis can only remove members discovered during setup.
        if (createdObjects.IsEmpty)
        {
            return;
        }

        foreach (var methodSymbol in methodSymbols)
        {
            CheckTeardowns(context, semanticModels, methodSymbol, createdObjects);
        }

        foreach (var kvp in createdObjects)
        {
            var createdObject = kvp.Key;

            context.ReportDiagnostic(Diagnostic.Create(Rules.Dispose_Member_In_Cleanup,
                createdObject.Locations.FirstOrDefault(), createdObject.Name));
        }
    }

    private static void CheckFieldInitializers(SyntaxNodeAnalysisContext context, bool isStatic, ConcurrentDictionary<ISymbol, HookLevel?> createdObjects)
    {
        // Directly traverse the class syntax to find field declarations
        if (context.Node is not ClassDeclarationSyntax classDeclaration)
        {
            return;
        }

        var members = classDeclaration.Members;

        foreach (var member in members)
        {
            // Handle field declarations: private HttpClient _client = new HttpClient();
            if (member is FieldDeclarationSyntax fieldDeclaration)
            {
                if (fieldDeclaration.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword)) != isStatic)
                {
                    continue;
                }

                foreach (var variable in fieldDeclaration.Declaration.Variables)
                {
                    if (variable.Initializer == null)
                    {
                        continue;
                    }

                    // Check if the initializer contains an object creation expression
                    var objectCreations = variable.Initializer.Value.DescendantNodesAndSelf()
                        .OfType<ObjectCreationExpressionSyntax>();

                    foreach (var objectCreation in objectCreations)
                    {
                        var typeInfo = context.SemanticModel.GetTypeInfo(objectCreation);
                        if (typeInfo.Type?.IsDisposable() is true || typeInfo.Type?.IsAsyncDisposable() is true)
                        {
                            var fieldSymbol = context.SemanticModel.GetDeclaredSymbol(variable) as IFieldSymbol;
                            // Only flag if the field type itself is disposable (not e.g. Func<IDisposable>)
                            if (fieldSymbol != null &&
                                (fieldSymbol.Type?.IsDisposable() is true || fieldSymbol.Type?.IsAsyncDisposable() is true))
                            {
                                createdObjects.TryAdd(fieldSymbol, HookLevel.Test);
                                break; // Only need to add once
                            }
                        }
                    }
                }
            }

            // Handle property declarations: public HttpClient Client { get; set; } = new HttpClient();
            if (member is PropertyDeclarationSyntax propertyDeclaration)
            {
                if (propertyDeclaration.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword)) != isStatic)
                {
                    continue;
                }

                if (propertyDeclaration.Initializer == null)
                {
                    continue;
                }

                // Check if the initializer contains an object creation expression
                var objectCreations = propertyDeclaration.Initializer.Value.DescendantNodesAndSelf()
                    .OfType<ObjectCreationExpressionSyntax>();

                foreach (var objectCreation in objectCreations)
                {
                    var typeInfo = context.SemanticModel.GetTypeInfo(objectCreation);
                    if (typeInfo.Type?.IsDisposable() is true || typeInfo.Type?.IsAsyncDisposable() is true)
                    {
                        var propertySymbol = context.SemanticModel.GetDeclaredSymbol(propertyDeclaration) as IPropertySymbol;
                        // Only flag if the property type itself is disposable (not e.g. Func<IDisposable>)
                        if (propertySymbol != null &&
                            (propertySymbol.Type?.IsDisposable() is true || propertySymbol.Type?.IsAsyncDisposable() is true))
                        {
                            createdObjects.TryAdd(propertySymbol, HookLevel.Test);
                            break; // Only need to add once
                        }
                    }
                }
            }
        }
    }

    private static void CheckSetUps(SyntaxNodeAnalysisContext context, SemanticModelCache semanticModels, IMethodSymbol methodSymbol, ConcurrentDictionary<ISymbol, HookLevel?> createdObjects)
    {
        var syntaxNodes = methodSymbol.DeclaringSyntaxReferences
            .SelectMany(x => x.GetSyntax().DescendantNodesAndSelf());

        var isHookMethod = methodSymbol.IsHookMethod(context.Compilation, out _, out var level, out _);

        // Check for IAsyncInitializer.InitializeAsync() and ICancellableAsyncInitializer.InitializeAsync(CancellationToken)
        var isInitializeAsyncMethod = false;
        if (methodSymbol.Name == "InitializeAsync" &&
            (ImplementsInitializer("TUnit.Core.Interfaces.IAsyncInitializer") ||
             ImplementsInitializer("TUnit.Core.Interfaces.ICancellableAsyncInitializer")))
        {
            isInitializeAsyncMethod = true;
            level = HookLevel.Test;
        }

        if (!isHookMethod && methodSymbol.MethodKind != MethodKind.Constructor && !isInitializeAsyncMethod)
        {
            return;
        }

        if (methodSymbol.MethodKind == MethodKind.Constructor)
        {
            level = HookLevel.Test;
        }

        foreach (var assignment in syntaxNodes
                     .Where(x => x.IsKind(SyntaxKind.SimpleAssignmentExpression)))
        {
            // Only assignments containing an object creation can be reported; skip binding the rest.
            // (Every IObjectCreationOperation comes from an ObjectCreation or ImplicitObjectCreation expression.)
            if (!assignment.DescendantNodes().Any(x => x is BaseObjectCreationExpressionSyntax))
            {
                continue;
            }

            var assignmentOperation = semanticModels.GetOperation(assignment) as IAssignmentOperation;

            if (assignmentOperation?.Target is not IFieldReferenceOperation and not IPropertyReferenceOperation)
            {
                continue;
            }

            if (assignmentOperation
               .Descendants()
               .OfType<IObjectCreationOperation>()
               .Any(x => x.Type?.IsDisposable() is true || x.Type?.IsAsyncDisposable() is true))
            {
                // Only flag if the field type itself is disposable (not e.g. Func<IDisposable>)
                if (assignmentOperation.Target is IFieldReferenceOperation fieldReferenceOperation
                   && context.Compilation.HasImplicitConversion(methodSymbol.ContainingType, fieldReferenceOperation.Field.ContainingType)
                   && (fieldReferenceOperation.Field.Type?.IsDisposable() is true || fieldReferenceOperation.Field.Type?.IsAsyncDisposable() is true))
                {
                    createdObjects.TryAdd(fieldReferenceOperation.Field, level);
                }

                // Only flag if the property type itself is disposable (not e.g. Func<IDisposable>)
                if (assignmentOperation.Target is IPropertyReferenceOperation propertyReferenceOperation
                   && context.Compilation.HasImplicitConversion(methodSymbol.ContainingType, propertyReferenceOperation.Property.ContainingType)
                   && (propertyReferenceOperation.Property.Type?.IsDisposable() is true || propertyReferenceOperation.Property.Type?.IsAsyncDisposable() is true))
                {
                    createdObjects.TryAdd(propertyReferenceOperation.Property, level);
                }
            }
        }

        // An unrelated overload can have the same name.
        bool ImplementsInitializer(string interfaceName)
        {
            var type = methodSymbol.ContainingType;
            return context.Compilation.GetTypeByMetadataName(interfaceName) is { } initializer &&
                type.Interfaces.Contains(initializer, SymbolEqualityComparer.Default) &&
                initializer.GetMembers("InitializeAsync").Any(member =>
                    SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(member), methodSymbol));
        }
    }

    private static void CheckTeardowns(SyntaxNodeAnalysisContext context, SemanticModelCache semanticModels, IMethodSymbol methodSymbol, ConcurrentDictionary<ISymbol, HookLevel?> createdObjects)
    {
        // Independent of the invocation, so decide it once rather than per Dispose call.
        HookLevel? level = null;
        bool? isValidTearDownMethod = null;

        var syntaxNodes = methodSymbol.DeclaringSyntaxReferences
            .SelectMany(x => x.GetSyntax().DescendantNodesAndSelf());

        foreach (var assignment in syntaxNodes
                     .Where(x => x.IsKind(SyntaxKind.InvocationExpression)))
        {
            // IsDisposeInvocation only accepts methods named Dispose/DisposeAsync; skip binding every other call.
            if (!IsPossibleDisposeInvocation((InvocationExpressionSyntax) assignment))
            {
                continue;
            }

            if (semanticModels.GetOperation(assignment) is not IInvocationOperation invocationOperation)
            {
                continue;
            }

            if (!IsDisposeInvocation(context, invocationOperation))
            {
                continue;
            }

            isValidTearDownMethod ??= IsValidTearDownMethod(context, methodSymbol, out level);

            if (isValidTearDownMethod != true)
            {
                continue;
            }

            var fieldOrPropertyOperation = GetFieldOrPropertyOperation(invocationOperation);

            if (fieldOrPropertyOperation is IFieldReferenceOperation fieldReferenceOperation && createdObjects.TryGetValue(fieldReferenceOperation.Field, out var createdObjectLevel) && createdObjectLevel == level)
            {
                createdObjects.TryRemove(fieldReferenceOperation.Field, out _);
            }

            if (fieldOrPropertyOperation is IPropertyReferenceOperation propertyReferenceOperation && createdObjects.TryGetValue(propertyReferenceOperation.Property, out createdObjectLevel) && createdObjectLevel == level)
            {
                createdObjects.TryRemove(propertyReferenceOperation.Property, out _);
            }
        }
    }

    private static bool IsPossibleDisposeInvocation(InvocationExpressionSyntax invocation)
    {
        var name = invocation.Expression switch
        {
            MemberAccessExpressionSyntax memberAccess => memberAccess.Name,
            MemberBindingExpressionSyntax memberBinding => memberBinding.Name,
            SimpleNameSyntax simpleName => simpleName,
            _ => null,
        };

        // Other shapes (e.g. an invoked parenthesized expression) are rare; bind them to be safe.
        return name is null || name.Identifier.ValueText is "Dispose" or "DisposeAsync";
    }

    private static bool IsValidTearDownMethod(SyntaxNodeAnalysisContext context, IMethodSymbol methodSymbol, out HookLevel? hookLevel)
    {
        if (!methodSymbol.IsStatic)
        {
            hookLevel = HookLevel.Test;
            return IsValidInstanceTearDownMethod(context, methodSymbol);
        }

        return IsValidStaticTearDownMethod(context, methodSymbol, out hookLevel);
    }

    private static bool IsValidStaticTearDownMethod(SyntaxNodeAnalysisContext context, IMethodSymbol methodSymbol, out HookLevel? hookLevel)
    {
        return methodSymbol.IsHookMethod(context.Compilation, out var type, out hookLevel, out _)
               && type.Name.StartsWith("After", StringComparison.Ordinal)
               && hookLevel is HookLevel.TestSession or HookLevel.Assembly or HookLevel.Class;
    }

    private static bool IsValidInstanceTearDownMethod(SyntaxNodeAnalysisContext context, IMethodSymbol methodSymbol)
    {
        if (methodSymbol is { Name: "Dispose", Parameters.IsDefaultOrEmpty: true }
            && methodSymbol.ContainingType.Interfaces.Any(x => x.SpecialType == SpecialType.System_IDisposable))
        {
            return true;
        }

        if (methodSymbol is { Name: "DisposeAsync", Parameters.IsDefaultOrEmpty: true })
        {
            var asyncDisposable = context.Compilation.GetTypeByMetadataName("System.IAsyncDisposable");
            return methodSymbol.ContainingType.Interfaces.Any(x =>
                SymbolEqualityComparer.Default.Equals(x, asyncDisposable));
        }

        if (methodSymbol.IsHookMethod(context.Compilation, out var type, out var level, out _)
            && type.Name.StartsWith("After", StringComparison.Ordinal) && level == HookLevel.Test)
        {
            return true;
        }

        return false;
    }

    private static IOperation? GetFieldOrPropertyOperation(IInvocationOperation invocationOperation)
    {
        var operation = invocationOperation.Instance;

        if (operation is IConditionalAccessInstanceOperation)
        {
            var parent = operation.Parent;
            while (parent is not null and not IConditionalAccessOperation)
            {
                parent = parent.Parent;
            }

            operation = (parent as IConditionalAccessOperation)?.Operation;
        }

        // Boxing and unboxing dispose a copy; user-defined conversions can return another object.
        // Only unwrap identity and reference conversions.
        while (operation is IConversionOperation { OperatorMethod: null } conversion
               && (conversion.Conversion.IsIdentity || conversion.Conversion.IsReference))
        {
            operation = conversion.Operand;
        }

        return operation is IFieldReferenceOperation or IPropertyReferenceOperation ? operation : null;
    }

    private static bool IsDisposeInvocation(SyntaxNodeAnalysisContext context, IInvocationOperation invocationOperation)
    {
        if (invocationOperation.TargetMethod is { Name: "Dispose", Parameters.IsDefaultOrEmpty: true })
        {
            var instanceType = invocationOperation.Instance?.Type;
            return instanceType?.SpecialType == SpecialType.System_IDisposable
                   || instanceType?.AllInterfaces.Any(x => x.SpecialType == SpecialType.System_IDisposable) == true;
        }

        if (invocationOperation.TargetMethod is { Name: "DisposeAsync", Parameters.IsDefaultOrEmpty: true })
        {
            var asyncDisposable = context.Compilation.GetTypeByMetadataName("System.IAsyncDisposable");
            var instanceType = invocationOperation.Instance?.Type;
            return asyncDisposable != null
                   && (SymbolEqualityComparer.Default.Equals(instanceType, asyncDisposable)
                       || instanceType?.AllInterfaces.Any(x =>
                           SymbolEqualityComparer.Default.Equals(x, asyncDisposable)) == true);
        }

        return false;
    }

    /// <summary>
    /// Methods of base classes can be declared in other syntax trees. Creating a semantic model is expensive,
    /// so reuse one per tree for the duration of a single analysis callback.
    /// Not thread-safe and holds semantic models alive: never store it in a field or share it across callbacks.
    /// </summary>
    private sealed class SemanticModelCache(SemanticModel semanticModel)
    {
        private Dictionary<SyntaxTree, SemanticModel?>? _otherTrees;

        public IOperation? GetOperation(SyntaxNode syntaxNode)
        {
            var tree = syntaxNode.SyntaxTree;

            if (tree == semanticModel.SyntaxTree)
            {
                return semanticModel.GetOperation(syntaxNode);
            }

            _otherTrees ??= new Dictionary<SyntaxTree, SemanticModel?>();

            if (!_otherTrees.TryGetValue(tree, out var model))
            {
                model = semanticModel.Compilation.ContainsSyntaxTree(tree)
                    ? semanticModel.Compilation.GetSemanticModel(tree)
                    : null;
                _otherTrees[tree] = model;
            }

            return model?.GetOperation(syntaxNode);
        }
    }
}
