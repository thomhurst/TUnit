using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using TUnit.Analyzers.CodeFixers.Base;
using TUnit.Analyzers.CodeFixers.Base.TwoPhase;
using TUnit.Analyzers.CodeFixers.TwoPhase;

namespace TUnit.Analyzers.CodeFixers;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(XUnitMigrationCodeFixProvider)), Shared]
public class XUnitMigrationCodeFixProvider : BaseMigrationCodeFixProvider
{
    protected override string FrameworkName => "XUnit";
    protected override string DiagnosticId => DiagnosticIds.XunitMigration;
    protected override string CodeFixTitle => "Convert xUnit code to TUnit";

    protected override MigrationAnalyzer CreateTwoPhaseAnalyzer(SemanticModel semanticModel, Compilation compilation)
    {
        return new XUnitTwoPhaseAnalyzer(semanticModel, compilation);
    }
}
