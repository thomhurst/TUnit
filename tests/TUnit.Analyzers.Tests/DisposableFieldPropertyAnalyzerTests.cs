using Verifier = TUnit.Analyzers.Tests.Verifiers.CSharpAnalyzerVerifier<TUnit.Analyzers.DisposableFieldPropertyAnalyzer>;

namespace TUnit.Analyzers.Tests;

public class DisposableFieldPropertyAnalyzerTests
{
    [Test]
    [MatrixDataSource]
    public async Task Boxing_Dispose_Flags_Issue(
        [Matrix("((IDisposable)obj).Dispose(); return default;",
            "((IDisposable)obj)?.Dispose(); return default;",
            "(obj as IDisposable)?.Dispose(); return default;",
            "((IDisposable)(object)obj).Dispose(); return default;",
            "return ((IAsyncDisposable)obj).DisposeAsync();",
            "return ((IAsyncDisposable)obj)?.DisposeAsync() ?? default;",
            "return (obj as IAsyncDisposable)?.DisposeAsync() ?? default;",
            "return ((IAsyncDisposable)(object)obj).DisposeAsync();")]
        string cleanup,
        [Matrix(false, true)] bool useProperty)
    {
        await Verifier.VerifyAnalyzerAsync(
            $$"""
            using System;
            using System.Threading.Tasks;
            using TUnit.Core;

            struct Resource : IDisposable, IAsyncDisposable
            {
                public bool IsDisposed { get; private set; }
                public void Dispose() => IsDisposed = true;
                public ValueTask DisposeAsync() { Dispose(); return default; }
            }

            public sealed class MyTest : IAsyncDisposable
            {
                {{(useProperty ? "Resource {|#0:obj|} { get; }" : "Resource {|#0:obj|};")}}

                public MyTest() => obj = new Resource();
                public ValueTask DisposeAsync() { {{cleanup}} }

                [Test]
                public void Test() { }
            }
            """,
            Verifier.Diagnostic(Rules.Dispose_Member_In_Cleanup).WithLocation(0).WithArguments("obj"));
    }

    [Test]
    [MatrixDataSource]
    public async Task Unboxing_Dispose_Flags_Issue(
        [Matrix("((Resource)obj).Dispose(); return default;", "return ((Resource)obj).DisposeAsync();")]
        string cleanup,
        [Matrix(false, true)] bool useProperty)
    {
        await Verifier.VerifyAnalyzerAsync(
            $$"""
            using System;
            using System.Threading.Tasks;
            using TUnit.Core;

            interface IResource : IDisposable, IAsyncDisposable { }

            struct Resource : IResource
            {
                public bool IsDisposed { get; private set; }
                public void Dispose() => IsDisposed = true;
                public ValueTask DisposeAsync() { Dispose(); return default; }
            }

            public sealed class MyTest : IAsyncDisposable
            {
                {{(useProperty ? "IResource {|#0:obj|} { get; }" : "IResource {|#0:obj|};")}}

                public MyTest() => obj = new Resource();
                public ValueTask DisposeAsync() { {{cleanup}} }

                [Test]
                public void Test() { }
            }
            """,
            Verifier.Diagnostic(Rules.Dispose_Member_In_Cleanup).WithLocation(0).WithArguments("obj"));
    }

    [Test]
    public async Task Explicit_IDisposable_Implementation_No_Issue_When_Disposed_Through_Cast()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using System;
            using TUnit.Core;

            class MyObject : IDisposable
            {
                void IDisposable.Dispose() => throw new NotImplementedException();
            }

            public sealed class MyTest : IDisposable
            {
                public MyTest() => obj = new();
                readonly MyObject obj;
                public void Dispose() => ((IDisposable)obj).Dispose();

                [Test]
                public void Test() { }
            }
            """);
    }

    [Test]
    [MatrixDataSource]
    public async Task Cast_Dispose_No_Issue(
        [Matrix("((IDisposable)obj).Dispose()", "((IDisposable)this.obj).Dispose()",
            "((IDisposable)obj)?.Dispose()", "(obj as IDisposable)?.Dispose()",
            "((MyObject)obj).Dispose()", "((MyObject)obj)?.Dispose()",
            "((IDisposable)(object)obj).Dispose()", "((IDisposable)(object)obj)?.Dispose()")]
        string disposeExpression,
        [Matrix(false, true)] bool useProperty)
    {
        await Verifier.VerifyAnalyzerAsync(
            $$"""
            using System;
            using TUnit.Core;

            class MyObject : IDisposable
            {
                void IDisposable.Dispose() { }
                public void Dispose() { }
            }

            public sealed class MyTest : IDisposable
            {
                {{(useProperty ? "MyObject obj { get; }" : "readonly MyObject obj;")}}

                public MyTest() => obj = new();
                public void Dispose() => {{disposeExpression}};

                [Test]
                public void Test() { }
            }
            """);
    }

    [Test]
    [MatrixDataSource]
    public async Task Cast_DisposeAsync_No_Issue(
        [Matrix("((IAsyncDisposable)obj).DisposeAsync()", "((IAsyncDisposable)this.obj).DisposeAsync()",
            "((IAsyncDisposable)obj)?.DisposeAsync() ?? default", "(obj as IAsyncDisposable)?.DisposeAsync() ?? default",
            "((MyObject)obj).DisposeAsync()", "((MyObject)obj)?.DisposeAsync() ?? default",
            "((IAsyncDisposable)(object)obj).DisposeAsync()", "((IAsyncDisposable)(object)obj)?.DisposeAsync() ?? default")]
        string disposeExpression,
        [Matrix(false, true)] bool useProperty)
    {
        await Verifier.VerifyAnalyzerAsync(
            $$"""
            using System;
            using System.Threading.Tasks;
            using TUnit.Core;

            class MyObject : IAsyncDisposable
            {
                ValueTask IAsyncDisposable.DisposeAsync() => default;
                public ValueTask DisposeAsync() => default;
            }

            public sealed class MyTest : IAsyncDisposable
            {
                {{(useProperty ? "MyObject obj { get; }" : "readonly MyObject obj;")}}

                public MyTest() => obj = new();
                public ValueTask DisposeAsync() => {{disposeExpression}};

                [Test]
                public void Test() { }
            }
            """);
    }

    [Test]
    [MatrixDataSource]
    public async Task Cast_Dispose_In_Hook_Respects_Hook_Level(
        [Matrix("Class", "Assembly", "TestSession")] string setupHook,
        [Matrix(false, true)] bool useAsync,
        [Matrix(false, true)] bool wrongHook)
    {
        var cleanupHook = wrongHook ? (setupHook == "Class" ? "Assembly" : "Class") : setupHook;
        var memberName = wrongHook ? "{|#0:obj|}" : "obj";
        var disposeStatement = useAsync
            ? "return ((IAsyncDisposable)obj).DisposeAsync();"
            : "((IDisposable)obj).Dispose(); return default;";

        await Verifier.VerifyAnalyzerAsync(
            $$"""
            using System;
            using System.Threading.Tasks;
            using TUnit.Core;

            class MyObject : IDisposable, IAsyncDisposable
            {
                void IDisposable.Dispose() { }
                ValueTask IAsyncDisposable.DisposeAsync() => default;
            }

            public class MyTest
            {
                static MyObject {{memberName}} = null!;

                [Before(HookType.{{setupHook}})]
                public static void Setup() => obj = new MyObject();

                [After(HookType.{{cleanupHook}})]
                public static ValueTask Cleanup()
                {
                    {{disposeStatement}}
                }

                [Test]
                public void Test() { }
            }
            """,
            wrongHook
                ? [Verifier.Diagnostic(Rules.Dispose_Member_In_Cleanup).WithLocation(0).WithArguments("obj")]
                : []);
    }

    [Test]
    [Arguments("public void Dispose() => ((IDisposable)new MyObject()).Dispose();")]
    [Arguments("public void Dispose() => ((IDisposable)new MyObject())?.Dispose();")]
    [Arguments("public void Cleanup() => ((IDisposable)obj).Dispose(); public void Dispose() { }")]
    [Arguments("public void Dispose() => ((OtherObject)obj).Dispose();")]
    [Arguments("public void Dispose() => ((OtherObject)obj)?.Dispose();")]
    public async Task Cast_Dispose_Without_Member_Cleanup_Flags_Issue(string cleanup)
    {
        await Verifier.VerifyAnalyzerAsync(
            $$"""
            using System;
            using TUnit.Core;

            class MyObject : IDisposable
            {
                void IDisposable.Dispose() { }
                public static explicit operator OtherObject(MyObject value) => new OtherObject();
            }

            class OtherObject : IDisposable
            {
                public void Dispose() { }
            }

            public sealed class MyTest : IDisposable
            {
                readonly MyObject {|#0:obj|};

                public MyTest() => obj = new();
                {{cleanup}}

                [Test]
                public void Test() { }
            }
            """,
            Verifier.Diagnostic(Rules.Dispose_Member_In_Cleanup)
                .WithLocation(0)
                .WithArguments("obj"));
    }

    [Test]
    public async Task New_Disposable_Flags_Issue()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private HttpClient? {|#0:_httpClient|};
                            
                    [Before(HookType.Test)]
                    public void Setup()
                    {
                        _httpClient = new HttpClient();
                    }
                            
                    [Test]
                    public void Test1()
                    {
                    }
                }
                """,

                Verifier.Diagnostic(Rules.Dispose_Member_In_Cleanup)
                    .WithLocation(0)
                    .WithArguments("_httpClient")
            );
    }

    [Test]
    public async Task New_Disposable__Static_Flags_Issue()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private static HttpClient? {|#0:_httpClient|};
                            
                    [Before(HookType.Class)]
                    public static void Setup()
                    {
                        _httpClient = new HttpClient();
                    }
                            
                    [Test]
                    public void Test1()
                    {
                    }
                }
                """,

                Verifier.Diagnostic(Rules.Dispose_Member_In_Cleanup)
                    .WithLocation(0)
                    .WithArguments("_httpClient")
            );
    }

    [Test]
    [Arguments("Class", "Assembly")]
    [Arguments("Class", "TestSession")]
    [Arguments("Assembly", "Class")]
    [Arguments("Assembly", "TestSession")]
    [Arguments("TestSession", "Class")]
    [Arguments("TestSession", "Assembly")]
    public async Task New_Disposable__Static_Flags_Issue_When_Wrong_Hook_Used(string beforeHook, string afterHook)
    {
        await Verifier
            .VerifyAnalyzerAsync(
                $$"""
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private static HttpClient? {|#0:_httpClient|};
                            
                    [Before(HookType.{{beforeHook}})]
                    public static void Setup()
                    {
                        _httpClient = new HttpClient();
                    }
                    
                    [After(HookType.{{afterHook}})]
                    public static void Cleanup()
                    {
                        _httpClient?.Dispose();
                    }
                            
                    [Test]
                    public void Test1()
                    {
                    }
                }
                """,

                Verifier.Diagnostic(Rules.Dispose_Member_In_Cleanup)
                    .WithLocation(0)
                    .WithArguments("_httpClient")
            );
    }

    [Test]
    [Arguments("Class")]
    [Arguments("Assembly")]
    [Arguments("TestSession")]
    public async Task New_Disposable__Static_No_Issue_When_Same_Hook_Used(string hook)
    {
        await Verifier
            .VerifyAnalyzerAsync(
                $$"""
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private static HttpClient? {|#0:_httpClient|};
                            
                    [Before(HookType.{{hook}})]
                    public static void Setup()
                    {
                        _httpClient = new HttpClient();
                    }
                    
                    [After(HookType.{{hook}})]
                    public static void Cleanup()
                    {
                        _httpClient?.Dispose();
                    }
                            
                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    [Test]
    public async Task New_Disposable_No_Issue_When_Cleaned_Up_Nullable()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                #nullable enable
                
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private HttpClient? {|#0:_httpClient|};
                            
                    [Before(HookType.Test)]
                    public void Setup()
                    {
                        _httpClient = new HttpClient();
                    }
                    
                    [After(HookType.Test)]
                    public void Cleanup()
                    {
                        _httpClient?.Dispose();
                    }
                            
                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    [Test]
    public async Task New_Disposable_No_Issue_When_Cleaned_Up_PrimaryConstructor()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System.Net.Http;
                using TUnit.Core;
                
                public class Test() // note the use of primary constructor here
                {
                    private HttpClient? _client = null!;
                
                    [Before(HookType.Test)]
                    public void Setup()
                    {
                        _client = new HttpClient();
                    }
                
                    [After(HookType.Test)]
                    public void Cleanup()
                    {
                        _client?.Dispose();
                    }
                
                    [Test]
                    public void TestMethod()
                    {
                    }
                }
                """
            );
    }

    [Test]
    public async Task New_Disposable__Static_No_Issue_When_Cleaned_Up_Nullable()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                #nullable enable
                
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private static HttpClient? {|#0:_httpClient|};
                            
                    [Before(HookType.Class)]
                    public static void Setup()
                    {
                        _httpClient = new HttpClient();
                    }
                    
                    [After(HookType.Class)]
                    public static void Cleanup()
                    {
                        _httpClient?.Dispose();
                    }
                            
                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    [Test]
    public async Task New_IAsyncDisposable_No_Issue_When_Cleaned_Up_Nullable()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                #nullable enable
                
                using System.IO;
                using TUnit.Core;
                using System.Threading.Tasks;

                public class DisposableFieldTests
                {
                    private StringWriter? {|#0:_stringWriter|};
                            
                    [Before(HookType.Test)]
                    public void Setup()
                    {
                        _stringWriter = new StringWriter();
                    }
                    
                    [After(HookType.Test)]
                    public async Task Cleanup()
                    {
                        await (_stringWriter?.DisposeAsync() ?? ValueTask.CompletedTask);
                    }
                            
                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    [Test]
    public async Task New_IAsyncDisposable__Static_No_Issue_When_Cleaned_Up_Nullable()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                #nullable enable
                
                using System.IO;
                using TUnit.Core;
                using System.Threading.Tasks;

                public class DisposableFieldTests
                {
                    private static StringWriter? {|#0:_stringWriter|};
                            
                    [Before(HookType.Class)]
                    public static void Setup()
                    {
                        _stringWriter = new StringWriter();
                    }
                    
                    [After(HookType.Class)]
                    public static async Task Cleanup()
                    {
                        await (_stringWriter?.DisposeAsync() ?? ValueTask.CompletedTask);
                    }
                            
                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    [Test]
    public async Task New_Disposable_No_Issue_When_Cleaned_Up()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private HttpClient? {|#0:_httpClient|};
                            
                    [Before(HookType.Test)]
                    public void Setup()
                    {
                        _httpClient = new HttpClient();
                    }
                    
                    [After(HookType.Test)]
                    public void Cleanup()
                    {
                        _httpClient?.Dispose();
                    }
                            
                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    [Test]
    public async Task New_Disposable__Static_No_Issue_When_Cleaned_Up()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private static HttpClient? {|#0:_httpClient|};
                            
                    [Before(HookType.Class)]
                    public static void Setup()
                    {
                        _httpClient = new HttpClient();
                    }
                    
                    [After(HookType.Class)]
                    public static void Cleanup()
                    {
                        _httpClient?.Dispose();
                    }
                            
                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    [Test]
    public async Task New_IAsyncDisposable_No_Issue_When_Cleaned_Up()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System.IO;
                using TUnit.Core;
                using System.Threading.Tasks;

                public class DisposableFieldTests
                {
                    private StringWriter? {|#0:_stringWriter|};
                            
                    [Before(HookType.Test)]
                    public void Setup()
                    {
                        _stringWriter = new StringWriter();
                    }
                    
                    [After(HookType.Test)]
                    public async Task Cleanup()
                    {
                        await _stringWriter!.DisposeAsync();
                    }
                            
                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    [Test]
    public async Task New_IAsyncDisposable__Static_No_Issue_When_Cleaned_Up()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System.IO;
                using TUnit.Core;
                using System.Threading.Tasks;

                public class DisposableFieldTests
                {
                    private static StringWriter? {|#0:_stringWriter|};
                            
                    [Before(HookType.Class)]
                    public static void Setup()
                    {
                        _stringWriter = new StringWriter();
                    }
                    
                    [After(HookType.Class)]
                    public static async Task Cleanup()
                    {
                        await _stringWriter!.DisposeAsync();
                    }
                            
                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    [Test]
    public async Task Not_Flagged_When_InjectedClassData()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System.Net.Http;
                using TUnit.Core;

                [ClassDataSource<HttpClient>(Shared = SharedType.Keyed, Key = "key")]
                public class DisposableFieldTests
                {
                    private HttpClient? _httpClient;
                            
                    public DisposableFieldTests(HttpClient httpClient)
                    {
                        _httpClient = httpClient;
                    }
                            
                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }
    
    
    [Test]
    [Arguments("Class")]
    [Arguments("Assembly")]
    [Arguments("TestSession")]
    public async Task Bug3213(string hook)
    {
        await Verifier
            .VerifyAnalyzerAsync(
                $$"""
                  using System;
                  using System.Linq;
                  using System.Net;
                  using System.Net.Http;
                  using System.Threading;
                  using System.Threading.Tasks;
                  using TUnit.Core;

                  record RegisterPaymentHttp(string BookingId, string RoomId, decimal Amount, DateTimeOffset PaidAt);
                  record BookingState;
                  class Result<T> { public class Ok { public HttpStatusCode StatusCode { get; set; } } }
                  class BookingEvents { public record BookingFullyPaid(DateTimeOffset PaidAt); }
                  class Booking { public object Payload { get; set; } = null!; }
                  class RestRequest {
                      public RestRequest(string path) { }
                      public RestRequest AddJsonBody(object obj) => this;
                  }
                  class ServerFixture {
                      public HttpClient GetClient() => null!;
                      public static BookRoom GetBookRoom() => null!;
                      public Task<System.Collections.Generic.IEnumerable<Booking>> ReadStream<T>(string id) => Task.FromResult(Enumerable.Empty<Booking>());
                  }
                  class BookRoom {
                      public string BookingId => string.Empty;
                      public string RoomId => string.Empty;
                  }
                  class TestEventListener : IDisposable {
                      public void Dispose() { }
                  }
                  static class HttpClientExtensions {
                      public static Task PostJsonAsync(this HttpClient client, string path, object body, CancellationToken cancellationToken) => Task.CompletedTask;
                      public static Task<TResult> ExecutePostAsync<TResult>(this HttpClient client, RestRequest request, CancellationToken cancellationToken) => Task.FromResult<TResult>(default!);
                  }
                  static class ObjectExtensions {
                      public static void ShouldBe(this object obj, object expected) { }
                      public static void ShouldBeEquivalentTo(this object obj, object expected) { }
                  }

                  [ClassDataSource<string>]
                  public class ControllerTests {
                      readonly ServerFixture _fixture = null!;

                      public ControllerTests(string value) {
                      }
                  
                      [Test]
                      public async Task RecordPaymentUsingMappedCommand(CancellationToken cancellationToken) {
                          using var client = _fixture.GetClient();
                  
                          var bookRoom = ServerFixture.GetBookRoom();
                  
                          await client.PostJsonAsync("/book", bookRoom, cancellationToken: cancellationToken);
                  
                          var registerPayment = new RegisterPaymentHttp(bookRoom.BookingId, bookRoom.RoomId, 100, DateTimeOffset.Now);
                  
                          var request  = new RestRequest("/v2/pay").AddJsonBody(registerPayment);
                          var response = await client.ExecutePostAsync<Result<BookingState>.Ok>(request, cancellationToken: cancellationToken);
                          response.StatusCode.ShouldBe(HttpStatusCode.OK);
                  
                          var expected = new BookingEvents.BookingFullyPaid(registerPayment.PaidAt);
                  
                          var events = await _fixture.ReadStream<Booking>(bookRoom.BookingId);
                          var last   = events.LastOrDefault();
                          last!.Payload.ShouldBeEquivalentTo(expected);
                      }
                  
                      static TestEventListener? listener;

                      [After(HookType.{{hook}})]
                      public static void Dispose() => listener?.Dispose();

                      [Before(HookType.{{hook}})]
                      public static void BeforeClass() => listener = new();
                  }
                  """
            );
    }

    [Test]
    public async Task New_Disposable_In_AsyncInitializer_Flags_Issue()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System;
                using System.Net.Http;
                using System.Threading.Tasks;
                using TUnit.Core;
                using TUnit.Core.Interfaces;

                public class DisposableFieldTests : IAsyncInitializer
                {
                    private HttpClient? {|#0:_httpClient|};

                    public Task InitializeAsync()
                    {
                        _httpClient = new HttpClient();
                        return Task.CompletedTask;
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """,

                Verifier.Diagnostic(Rules.Dispose_Member_In_Cleanup)
                    .WithLocation(0)
                    .WithArguments("_httpClient")
            );
    }

    [Test]
    public async Task New_Disposable_In_CancellableAsyncInitializer_Flags_Issue()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System;
                using System.Net.Http;
                using System.Threading;
                using System.Threading.Tasks;
                using TUnit.Core;
                using TUnit.Core.Interfaces;

                public class DisposableFieldTests : ICancellableAsyncInitializer
                {
                    private HttpClient? {|#0:_httpClient|};

                    public Task InitializeAsync() => InitializeAsync(CancellationToken.None);

                    public Task InitializeAsync(CancellationToken cancellationToken)
                    {
                        _httpClient = new HttpClient();
                        return Task.CompletedTask;
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """,

                Verifier.Diagnostic(Rules.Dispose_Member_In_Cleanup)
                    .WithLocation(0)
                    .WithArguments("_httpClient")
            );
    }

    [Test]
    [Arguments("ICancellableAsyncInitializer")]
    [Arguments("IAsyncInitializer, ICancellableAsyncInitializer")]
    public async Task Unrelated_InitializeAsync_Overload_Is_Not_An_Initializer(string interfaces)
    {
        await Verifier
            .VerifyAnalyzerAsync(
                $$"""
                using System.Net.Http;
                using System.Threading;
                using System.Threading.Tasks;
                using TUnit.Core;
                using TUnit.Core.Interfaces;

                public class DisposableFieldTests : {{interfaces}}
                {
                    private HttpClient? _httpClient;

                    public Task InitializeAsync() => InitializeAsync(CancellationToken.None);

                    public Task InitializeAsync(CancellationToken cancellationToken) => InitializeAsync(1);

                    public Task InitializeAsync(int attempts)
                    {
                        _httpClient = new HttpClient();
                        _httpClient.Dispose();
                        return Task.CompletedTask;
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    [Test]
    public async Task New_Disposable_In_AsyncInitializer_No_Issue_When_Cleaned_Up()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System;
                using System.Net.Http;
                using System.Threading.Tasks;
                using TUnit.Core;
                using TUnit.Core.Interfaces;

                public class DisposableFieldTests : IAsyncInitializer, IAsyncDisposable
                {
                    private HttpClient? _httpClient;

                    public Task InitializeAsync()
                    {
                        _httpClient = new HttpClient();
                        return Task.CompletedTask;
                    }

                    public ValueTask DisposeAsync()
                    {
                        _httpClient?.Dispose();
                        return ValueTask.CompletedTask;
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    // ========================================
    // FIELD INITIALIZATION TESTS
    // ========================================

    [Test]
    public async Task FieldInitialization_Flags_Issue()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private HttpClient? {|#0:_httpClient|} = new HttpClient();

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """,

                Verifier.Diagnostic(Rules.Dispose_Member_In_Cleanup)
                    .WithLocation(0)
                    .WithArguments("_httpClient")
            );
    }

    [Test]
    public async Task FieldInitialization_No_Issue_When_Disposed_In_Dispose()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System;
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests : IDisposable
                {
                    private HttpClient? _httpClient = new HttpClient();

                    public void Dispose()
                    {
                        _httpClient?.Dispose();
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    [Test]
    public async Task FieldInitialization_No_Issue_When_Disposed_In_DisposeAsync()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System;
                using System.Net.Http;
                using System.Threading.Tasks;
                using TUnit.Core;

                public class DisposableFieldTests : IAsyncDisposable
                {
                    private HttpClient? _httpClient = new HttpClient();

                    public ValueTask DisposeAsync()
                    {
                        _httpClient?.Dispose();
                        return ValueTask.CompletedTask;
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    [Test]
    public async Task FieldInitialization_No_Issue_When_Disposed_In_After()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private HttpClient? _httpClient = new HttpClient();

                    [After(HookType.Test)]
                    public void Cleanup()
                    {
                        _httpClient?.Dispose();
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    // ========================================
    // CONSTRUCTOR INITIALIZATION TESTS
    // ========================================

    [Test]
    public async Task Constructor_Flags_Issue()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private HttpClient? {|#0:_httpClient|};

                    public DisposableFieldTests()
                    {
                        _httpClient = new HttpClient();
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """,

                Verifier.Diagnostic(Rules.Dispose_Member_In_Cleanup)
                    .WithLocation(0)
                    .WithArguments("_httpClient")
            );
    }

    [Test]
    public async Task Constructor_No_Issue_When_Disposed_In_Dispose()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System;
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests : IDisposable
                {
                    private HttpClient? _httpClient;

                    public DisposableFieldTests()
                    {
                        _httpClient = new HttpClient();
                    }

                    public void Dispose()
                    {
                        _httpClient?.Dispose();
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    [Test]
    public async Task Constructor_No_Issue_When_Disposed_In_DisposeAsync()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System;
                using System.Net.Http;
                using System.Threading.Tasks;
                using TUnit.Core;

                public class DisposableFieldTests : IAsyncDisposable
                {
                    private HttpClient? _httpClient;

                    public DisposableFieldTests()
                    {
                        _httpClient = new HttpClient();
                    }

                    public ValueTask DisposeAsync()
                    {
                        _httpClient?.Dispose();
                        return ValueTask.CompletedTask;
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    [Test]
    public async Task Constructor_No_Issue_When_Disposed_In_After()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private HttpClient? _httpClient;

                    public DisposableFieldTests()
                    {
                        _httpClient = new HttpClient();
                    }

                    [After(HookType.Test)]
                    public void Cleanup()
                    {
                        _httpClient?.Dispose();
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    // ========================================
    // BEFORE(TEST) WITH DISPOSE/DISPOSEASYNC TESTS
    // ========================================

    [Test]
    public async Task BeforeTest_No_Issue_When_Disposed_In_Dispose()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System;
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests : IDisposable
                {
                    private HttpClient? _httpClient;

                    [Before(HookType.Test)]
                    public void Setup()
                    {
                        _httpClient = new HttpClient();
                    }

                    public void Dispose()
                    {
                        _httpClient?.Dispose();
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    [Test]
    public async Task BeforeTest_No_Issue_When_Disposed_In_DisposeAsync()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System;
                using System.Net.Http;
                using System.Threading.Tasks;
                using TUnit.Core;

                public class DisposableFieldTests : IAsyncDisposable
                {
                    private HttpClient? _httpClient;

                    [Before(HookType.Test)]
                    public void Setup()
                    {
                        _httpClient = new HttpClient();
                    }

                    public ValueTask DisposeAsync()
                    {
                        _httpClient?.Dispose();
                        return ValueTask.CompletedTask;
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    // ========================================
    // IASYNCINITIALIZER ADDITIONAL COMBINATIONS
    // ========================================

    [Test]
    public async Task IAsyncInitializer_No_Issue_When_Disposed_In_Dispose()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System;
                using System.Net.Http;
                using System.Threading.Tasks;
                using TUnit.Core;
                using TUnit.Core.Interfaces;

                public class DisposableFieldTests : IAsyncInitializer, IDisposable
                {
                    private HttpClient? _httpClient;

                    public Task InitializeAsync()
                    {
                        _httpClient = new HttpClient();
                        return Task.CompletedTask;
                    }

                    public void Dispose()
                    {
                        _httpClient?.Dispose();
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    [Test]
    public async Task IAsyncInitializer_No_Issue_When_Disposed_In_After()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System;
                using System.Net.Http;
                using System.Threading.Tasks;
                using TUnit.Core;
                using TUnit.Core.Interfaces;

                public class DisposableFieldTests : IAsyncInitializer
                {
                    private HttpClient? _httpClient;

                    public Task InitializeAsync()
                    {
                        _httpClient = new HttpClient();
                        return Task.CompletedTask;
                    }

                    [After(HookType.Test)]
                    public void Cleanup()
                    {
                        _httpClient?.Dispose();
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    // ========================================
    // STATIC FIELD WITH BEFORE(ASSEMBLY) TESTS
    // ========================================

    [Test]
    public async Task BeforeAssembly_Static_Flags_Issue()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private static HttpClient? {|#0:_httpClient|};

                    [Before(HookType.Assembly)]
                    public static void Setup()
                    {
                        _httpClient = new HttpClient();
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """,

                Verifier.Diagnostic(Rules.Dispose_Member_In_Cleanup)
                    .WithLocation(0)
                    .WithArguments("_httpClient")
            );
    }

    [Test]
    public async Task BeforeAssembly_Static_No_Issue_When_Disposed_In_AfterAssembly()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private static HttpClient? _httpClient;

                    [Before(HookType.Assembly)]
                    public static void Setup()
                    {
                        _httpClient = new HttpClient();
                    }

                    [After(HookType.Assembly)]
                    public static void Cleanup()
                    {
                        _httpClient?.Dispose();
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    // ========================================
    // STATIC FIELD WITH BEFORE(TESTSESSION) TESTS
    // ========================================

    [Test]
    public async Task BeforeTestSession_Static_Flags_Issue()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private static HttpClient? {|#0:_httpClient|};

                    [Before(HookType.TestSession)]
                    public static void Setup()
                    {
                        _httpClient = new HttpClient();
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """,

                Verifier.Diagnostic(Rules.Dispose_Member_In_Cleanup)
                    .WithLocation(0)
                    .WithArguments("_httpClient")
            );
    }

    [Test]
    public async Task BeforeTestSession_Static_No_Issue_When_Disposed_In_AfterTestSession()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private static HttpClient? _httpClient;

                    [Before(HookType.TestSession)]
                    public static void Setup()
                    {
                        _httpClient = new HttpClient();
                    }

                    [After(HookType.TestSession)]
                    public static void Cleanup()
                    {
                        _httpClient?.Dispose();
                    }

                    [Test]
                    public void Test1()
                    {
                    }
                }
                """
            );
    }

    // ========================================
    // FUNC<IDISPOSABLE> SHOULD NOT BE FLAGGED
    // ========================================

    [Test]
    public async Task Func_Returning_Disposable_No_Issue()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System;
                using System.Net.Http;
                using TUnit.Core;

                public interface IMyInterface : IDisposable
                {
                }

                public class MyClass : IMyInterface
                {
                    public void Dispose()
                    {
                        Console.WriteLine("disposed");
                    }
                }

                public class ExampleTest
                {
                    private readonly Func<IMyInterface> _factory = () => new MyClass();

                    [Test]
                    public void Test1()
                    {
                        using var t = _factory();
                    }
                }
                """
            );
    }

    [Test]
    public async Task Func_Returning_HttpClient_No_Issue()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System;
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private readonly Func<HttpClient> _clientFactory = () => new HttpClient();

                    [Test]
                    public void Test1()
                    {
                        using var client = _clientFactory();
                    }
                }
                """
            );
    }

    [Test]
    public async Task Property_With_Func_Returning_Disposable_No_Issue()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System;
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private Func<HttpClient> ClientFactory { get; } = () => new HttpClient();

                    [Test]
                    public void Test1()
                    {
                        using var client = ClientFactory();
                    }
                }
                """
            );
    }

    [Test]
    public async Task Constructor_Func_Returning_Disposable_No_Issue()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System;
                using System.Net.Http;
                using TUnit.Core;

                public interface IMyInterface : IDisposable
                {
                }

                public class MyClass : IMyInterface
                {
                    public void Dispose()
                    {
                        Console.WriteLine("disposed");
                    }
                }

                public class ExampleTest
                {
                    private readonly Func<IMyInterface> _factory;

                    public ExampleTest()
                    {
                        _factory = () => new MyClass();
                    }

                    [Test]
                    public void Test1()
                    {
                        using var t = _factory();
                    }
                }
                """
            );
    }

    [Test]
    public async Task BeforeTest_Func_Returning_Disposable_No_Issue()
    {
        await Verifier
            .VerifyAnalyzerAsync(
                """
                using System;
                using System.Net.Http;
                using TUnit.Core;

                public class DisposableFieldTests
                {
                    private Func<HttpClient>? _clientFactory;

                    [Before(HookType.Test)]
                    public void Setup()
                    {
                        _clientFactory = () => new HttpClient();
                    }

                    [Test]
                    public void Test1()
                    {
                        using var client = _clientFactory!();
                    }
                }
                """
            );
    }

    [Test]
    public async Task Base_Class_In_Other_File_Flags_Undisposed_Member()
    {
        // The base class's hook lives in a different syntax tree from the analyzed test class.
        await Verifier.VerifyAnalyzerAsync(
            """
            using TUnit.Core;

            public class MyTest : BaseTest
            {
                [Test]
                public void Test() { }
            }
            """,
            test => test.TestState.Sources.Add(("BaseTest.cs", """
                using System.Net.Http;
                using TUnit.Core;

                public abstract class BaseTest
                {
                    protected HttpClient? {|#0:_client|};

                    [Before(HookType.Test)]
                    public void Setup()
                    {
                        _client = new HttpClient();
                    }
                }
                """)),
            Verifier.Diagnostic(Rules.Dispose_Member_In_Cleanup).WithLocation(0).WithArguments("_client"));
    }

    [Test]
    public async Task Base_Class_In_Other_File_No_Issue_When_Disposed_In_Derived_Class()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using TUnit.Core;

            public class MyTest : BaseTest
            {
                [After(HookType.Test)]
                public void Cleanup()
                {
                    System.Console.WriteLine();
                    _client?.Dispose();
                }

                [Test]
                public void Test() { }
            }
            """,
            test => test.TestState.Sources.Add(("BaseTest.cs", """
                using System.Net.Http;
                using TUnit.Core;

                public abstract class BaseTest
                {
                    protected HttpClient? _client;

                    [Before(HookType.Test)]
                    public void Setup()
                    {
                        var unrelated = System.Guid.NewGuid();
                        _client = new HttpClient();
                    }
                }
                """)));
    }
}
