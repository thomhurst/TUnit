using Verifier = TUnit.Analyzers.Tests.Verifiers.CSharpAnalyzerVerifier<TUnit.Analyzers.ClassParametersAnalyzer>;

namespace TUnit.Analyzers.Tests;

public class ClassConstructorDataSourceAnalyzerTests
{
    private const string Source = """
                using System;
                using System.Diagnostics.CodeAnalysis;
                using System.Threading.Tasks;
                using TUnit.Core;
                using TUnit.Core.Interfaces;

                [ClassConstructor<MyClassConstructor>]
                public class MyClass
                {
                    public MyClass(int value)
                    {
                    }
                            
                    [Test]
                    public void MyTest()
                    {
                    }
                }

                public class MyClassConstructor : IClassConstructor
                {
                    public Task<object> Create([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type, ClassConstructorMetadata classConstructorMetadata, System.Threading.CancellationToken cancellationToken)
                    {
                        return Task.FromResult(Activator.CreateInstance(type, 1)!);
                    }
                }
                """;

    [Test]
    public async Task Class_Attribute_No_Error()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                Source,
                test => test.CompilerDiagnostics = Microsoft.CodeAnalysis.Testing.CompilerDiagnostics.None
            );
    }

    [Test]
    public async Task Assembly_Attribute_No_Error()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System;
                using System.Diagnostics.CodeAnalysis;
                using System.Threading.Tasks;
                using TUnit.Core;
                using TUnit.Core.Interfaces;

                [assembly: ClassConstructor<MyClassConstructor>]
                    
                public class MyClass
                {
                    public MyClass(int value)
                    {
                    }
                            
                    [Test]
                    public void MyTest()
                    {
                    }
                }

                public class MyClassConstructor : IClassConstructor
                {
                    public Task<object> Create([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type, ClassConstructorMetadata classConstructorMetadata, System.Threading.CancellationToken cancellationToken)
                    {
                        return Task.FromResult(Activator.CreateInstance(type, 1)!);
                    }
                }
                """,
                test => test.CompilerDiagnostics = Microsoft.CodeAnalysis.Testing.CompilerDiagnostics.None
            );
    }
}
