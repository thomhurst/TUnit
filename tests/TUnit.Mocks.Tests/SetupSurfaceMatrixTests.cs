using System.Reflection;
using TUnit.Mocks.Arguments;

namespace TUnit.Mocks.Tests;

/// <summary>
/// Two interfaces declare members that C# may or may not let one method implement. For every shape, each
/// generated setup method has to configure and verify the slot it is generated for: through a mock of
/// both interfaces in either order, and through one interface that inherits both (#8217).
/// </summary>
public class SetupSurfaceMatrixTests
{
    private static readonly Type[] TypeArguments = [typeof(string), typeof(int)];

    public sealed record Shape(string Name, Type First, Type Second,
        Func<MockBehavior, object> FirstSecond, Func<MockBehavior, object> SecondFirst, Func<MockBehavior, object> Both)
    {
        public override string ToString() => Name;
    }

    public static IEnumerable<Shape> Shapes()
    {
        yield return new("IEnumerable<int> All(); + System.Collections.IEnumerable All();", typeof(IShape00A), typeof(IShape00B),
            behavior => Mock.Of<IShape00A, IShape00B>(behavior), behavior => Mock.Of<IShape00B, IShape00A>(behavior), behavior => Mock.Of<IShape00Both>(behavior));
        yield return new("IDisposable Open<T>(); + IDisposable Open<T>() where T : class;", typeof(IShape01A), typeof(IShape01B),
            behavior => Mock.Of<IShape01A, IShape01B>(behavior), behavior => Mock.Of<IShape01B, IShape01A>(behavior), behavior => Mock.Of<IShape01Both>(behavior));
        yield return new("void Open<T>(); + void Open<T>() where T : class;", typeof(IShape02A), typeof(IShape02B),
            behavior => Mock.Of<IShape02A, IShape02B>(behavior), behavior => Mock.Of<IShape02B, IShape02A>(behavior), behavior => Mock.Of<IShape02Both>(behavior));
        yield return new("string Open<T>(int id); + string Open<T>(int id) where T : struct;", typeof(IShape03A), typeof(IShape03B),
            behavior => Mock.Of<IShape03A, IShape03B>(behavior), behavior => Mock.Of<IShape03B, IShape03A>(behavior), behavior => Mock.Of<IShape03Both>(behavior));
        yield return new("T Open<T>(); + T Open<T>() where T : struct;", typeof(IShape04A), typeof(IShape04B),
            behavior => Mock.Of<IShape04A, IShape04B>(behavior), behavior => Mock.Of<IShape04B, IShape04A>(behavior), behavior => Mock.Of<IShape04Both>(behavior));
        yield return new("T Open<T>(); + U Open<U>() where U : struct;", typeof(IShape05A), typeof(IShape05B),
            behavior => Mock.Of<IShape05A, IShape05B>(behavior), behavior => Mock.Of<IShape05B, IShape05A>(behavior), behavior => Mock.Of<IShape05Both>(behavior));
        yield return new("T Open<T>(); + U Open<U>();", typeof(IShape06A), typeof(IShape06B),
            behavior => Mock.Of<IShape06A, IShape06B>(behavior), behavior => Mock.Of<IShape06B, IShape06A>(behavior), behavior => Mock.Of<IShape06Both>(behavior));
        yield return new("T Open<T>() where T : class; + T Open<T>() where T : struct;", typeof(IShape07A), typeof(IShape07B),
            behavior => Mock.Of<IShape07A, IShape07B>(behavior), behavior => Mock.Of<IShape07B, IShape07A>(behavior), behavior => Mock.Of<IShape07Both>(behavior));
        yield return new("T Echo<T>(T value); + U Echo<U>(U value);", typeof(IShape08A), typeof(IShape08B),
            behavior => Mock.Of<IShape08A, IShape08B>(behavior), behavior => Mock.Of<IShape08B, IShape08A>(behavior), behavior => Mock.Of<IShape08Both>(behavior));
        yield return new("T Echo<T>(T value) where T : class; + U Echo<U>(U value) where U : struct;", typeof(IShape09A), typeof(IShape09B),
            behavior => Mock.Of<IShape09A, IShape09B>(behavior), behavior => Mock.Of<IShape09B, IShape09A>(behavior), behavior => Mock.Of<IShape09Both>(behavior));
        yield return new("IEnumerable<T> All<T>() where T : class; + System.Collections.IEnumerable All<T>();", typeof(IShape10A), typeof(IShape10B),
            behavior => Mock.Of<IShape10A, IShape10B>(behavior), behavior => Mock.Of<IShape10B, IShape10A>(behavior), behavior => Mock.Of<IShape10Both>(behavior));
        yield return new("IEnumerable<T> All<T>(); + System.Collections.IEnumerable All<T>() where T : class;", typeof(IShape11A), typeof(IShape11B),
            behavior => Mock.Of<IShape11A, IShape11B>(behavior), behavior => Mock.Of<IShape11B, IShape11A>(behavior), behavior => Mock.Of<IShape11Both>(behavior));
        yield return new("IEnumerable<T> All<T>(); + IEnumerable<U> All<U>();", typeof(IShape12A), typeof(IShape12B),
            behavior => Mock.Of<IShape12A, IShape12B>(behavior), behavior => Mock.Of<IShape12B, IShape12A>(behavior), behavior => Mock.Of<IShape12Both>(behavior));
        yield return new("Task<string> Load<T>(); + Task<string> Load<T>() where T : class;", typeof(IShape13A), typeof(IShape13B),
            behavior => Mock.Of<IShape13A, IShape13B>(behavior), behavior => Mock.Of<IShape13B, IShape13A>(behavior), behavior => Mock.Of<IShape13Both>(behavior));
        yield return new("Task<string> Load(); + Task<int> Load();", typeof(IShape14A), typeof(IShape14B),
            behavior => Mock.Of<IShape14A, IShape14B>(behavior), behavior => Mock.Of<IShape14B, IShape14A>(behavior), behavior => Mock.Of<IShape14Both>(behavior));
        yield return new("string Find(int id); + string? Find(int id);", typeof(IShape15A), typeof(IShape15B),
            behavior => Mock.Of<IShape15A, IShape15B>(behavior), behavior => Mock.Of<IShape15B, IShape15A>(behavior), behavior => Mock.Of<IShape15Both>(behavior));
        yield return new("string Find(int id); + int Find(int id);", typeof(IShape16A), typeof(IShape16B),
            behavior => Mock.Of<IShape16A, IShape16B>(behavior), behavior => Mock.Of<IShape16B, IShape16A>(behavior), behavior => Mock.Of<IShape16Both>(behavior));
        yield return new("string Find(int id); + string Find(int id);", typeof(IShape17A), typeof(IShape17B),
            behavior => Mock.Of<IShape17A, IShape17B>(behavior), behavior => Mock.Of<IShape17B, IShape17A>(behavior), behavior => Mock.Of<IShape17Both>(behavior));
        yield return new("void Run(int id); + int Run(int id);", typeof(IShape18A), typeof(IShape18B),
            behavior => Mock.Of<IShape18A, IShape18B>(behavior), behavior => Mock.Of<IShape18B, IShape18A>(behavior), behavior => Mock.Of<IShape18Both>(behavior));
        yield return new("string Tag { get; } + int Tag { get; set; }", typeof(IShape19A), typeof(IShape19B),
            behavior => Mock.Of<IShape19A, IShape19B>(behavior), behavior => Mock.Of<IShape19B, IShape19A>(behavior), behavior => Mock.Of<IShape19Both>(behavior));
        yield return new("string Tag { get; } + string Tag { get; set; }", typeof(IShape20A), typeof(IShape20B),
            behavior => Mock.Of<IShape20A, IShape20B>(behavior), behavior => Mock.Of<IShape20B, IShape20A>(behavior), behavior => Mock.Of<IShape20Both>(behavior));
        yield return new("string? Tag { get; } + string Tag { get; set; }", typeof(IShape21A), typeof(IShape21B),
            behavior => Mock.Of<IShape21A, IShape21B>(behavior), behavior => Mock.Of<IShape21B, IShape21A>(behavior), behavior => Mock.Of<IShape21Both>(behavior));
        yield return new("string Tag { init; } + string Tag { get; set; }", typeof(IShape22A), typeof(IShape22B),
            behavior => Mock.Of<IShape22A, IShape22B>(behavior), behavior => Mock.Of<IShape22B, IShape22A>(behavior), behavior => Mock.Of<IShape22Both>(behavior));
        yield return new("string Tag { get; } + string Tag { set; }", typeof(IShape23A), typeof(IShape23B),
            behavior => Mock.Of<IShape23A, IShape23B>(behavior), behavior => Mock.Of<IShape23B, IShape23A>(behavior), behavior => Mock.Of<IShape23Both>(behavior));
        yield return new("string this[int id] { get; } + int this[int id] { get; set; }", typeof(IShape24A), typeof(IShape24B),
            behavior => Mock.Of<IShape24A, IShape24B>(behavior), behavior => Mock.Of<IShape24B, IShape24A>(behavior), behavior => Mock.Of<IShape24Both>(behavior));
        yield return new("string this[int id] { get; } + int this[int id] { set; }", typeof(IShape25A), typeof(IShape25B),
            behavior => Mock.Of<IShape25A, IShape25B>(behavior), behavior => Mock.Of<IShape25B, IShape25A>(behavior), behavior => Mock.Of<IShape25Both>(behavior));
        yield return new("string this[int id] { get; } + string? this[int id] { get; set; }", typeof(IShape26A), typeof(IShape26B),
            behavior => Mock.Of<IShape26A, IShape26B>(behavior), behavior => Mock.Of<IShape26B, IShape26A>(behavior), behavior => Mock.Of<IShape26Both>(behavior));
        yield return new("string this[int id] { init; } + string this[int id] { get; set; }", typeof(IShape27A), typeof(IShape27B),
            behavior => Mock.Of<IShape27A, IShape27B>(behavior), behavior => Mock.Of<IShape27B, IShape27A>(behavior), behavior => Mock.Of<IShape27Both>(behavior));
        yield return new("string this[int id] { get; } + string this[string id] { get; }", typeof(IShape28A), typeof(IShape28B),
            behavior => Mock.Of<IShape28A, IShape28B>(behavior), behavior => Mock.Of<IShape28B, IShape28A>(behavior), behavior => Mock.Of<IShape28Both>(behavior));
#if NET9_0_OR_GREATER
        yield return new("IDisposable Open<T>(); + IDisposable Open<T>() where T : allows ref struct;", typeof(IShape29A), typeof(IShape29B),
            behavior => Mock.Of<IShape29A, IShape29B>(behavior), behavior => Mock.Of<IShape29B, IShape29A>(behavior), behavior => Mock.Of<IShape29Both>(behavior));
#endif
#if NET9_0_OR_GREATER
        yield return new("IEnumerable<int> All<T>(); + System.Collections.IEnumerable All<T>() where T : allows ref struct;", typeof(IShape30A), typeof(IShape30B),
            behavior => Mock.Of<IShape30A, IShape30B>(behavior), behavior => Mock.Of<IShape30B, IShape30A>(behavior), behavior => Mock.Of<IShape30Both>(behavior));
#endif
#if NET9_0_OR_GREATER
        yield return new("void Open<T>() where T : allows ref struct; + void Open<T>();", typeof(IShape31A), typeof(IShape31B),
            behavior => Mock.Of<IShape31A, IShape31B>(behavior), behavior => Mock.Of<IShape31B, IShape31A>(behavior), behavior => Mock.Of<IShape31Both>(behavior));
#endif
    }

    [Test]
    [MethodDataSource(nameof(Shapes))]
    public async Task Every_Setup_Targets_The_Slot_It_Is_Generated_For(Shape shape)
    {
        var errors = new List<string>();
        foreach (var behavior in new[] { MockBehavior.Loose, MockBehavior.Strict })
        {
            Check(() => shape.FirstSecond(behavior), shape.First, shape.Second, errors);
            Check(() => shape.SecondFirst(behavior), shape.Second, shape.First, errors);
            Check(() => shape.Both(behavior), shape.First, shape.Second, errors);
        }

        await Assert.That(string.Join(Environment.NewLine, errors)).IsEmpty();
    }

    [Test]
    [Arguments(MockBehavior.Loose)]
    [Arguments(MockBehavior.Strict)]
    public async Task Inherited_Slot_That_Only_Adds_A_Constraint_Shares_The_Setup(MockBehavior behavior)
    {
        var mock = Mock.Of<IShape01Both>(behavior);
        mock.Open<string>().Returns(DisposableSample);

        await Assert.That(((IShape01A)mock.Object).Open<string>()).IsSameReferenceAs(DisposableSample);
        await Assert.That(((IShape01B)mock.Object).Open<string>()).IsSameReferenceAs(DisposableSample);
        mock.Open<string>().WasCalled(Times.Exactly(2));
        Mock.VerifyNoOtherCalls(mock);
    }

    private static void Check(Func<object> createMock, Type first, Type second, List<string> errors)
    {
        var mockType = createMock().GetType();
        while (!mockType.IsGenericType) mockType = mockType.BaseType!; // The generated IFooMock derives from Mock<IFoo>.
        var isPair = mockType.GetGenericArguments()[0] == first;
        var surfaces = typeof(SetupSurfaceMatrixTests).Assembly.GetTypes()
            .Where(type => type.Namespace == "TUnit.Mocks.Generated" && type.Name.EndsWith("_MockMemberExtensions", StringComparison.Ordinal))
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(method => method.GetParameters() is [{ } mock, ..] && mock.ParameterType == mockType)
            .SelectMany(method => method.Name.StartsWith("get_", StringComparison.Ordinal)
                ? new[] { new Surface(method, IsSetter: false), new Surface(method, IsSetter: true) }
                : [new Surface(method, IsSetter: false)]);

        var configured = 0;
        foreach (var surface in surfaces)
        {
            var ownName = surface.SlotName.Replace(second.Name + "_", "");
            Type[] owners = !isPair ? [first, second]
                : surface.Method.DeclaringType!.Name.Contains(second.Name) ? [second]
                : [first];
            var results = owners.SelectMany(owner => owner.GetMethods())
                .Where(slot => slot.Name == ownName)
                .Select(slot => (Signature: DescribeSignature(slot), Error: CheckSlot(createMock(), surface, slot)!))
                .Where(result => result.Error is not null)
                .ToList();
            if (results.Count == 0) continue; // An instance-style helper such as mock.Reset(), or an accessor the property lacks.

            configured++;
            // An inherited slot that cannot share the first one's member has no setup, so there one match is
            // enough. Slots with the signature of one that works have to work too.
            var working = results.Where(result => result.Error.Length == 0).Select(result => result.Signature).ToHashSet();
            var failures = results.Where(result => result.Error.Length > 0
                && (isPair || working.Count == 0 || working.Contains(result.Signature))).ToList();
            if (failures.Count > 0)
            {
                errors.Add($"{surface.Method.DeclaringType!.Name}.{surface.SlotName}: {string.Join("; ", failures.Select(failure => failure.Error))}");
            }
        }

        if (configured == 0) errors.Add($"{mockType} has no setup");
    }

    /// <summary>What C# compares to decide whether one method can implement both slots.</summary>
    private static string DescribeSignature(MethodInfo slot)
    {
        return $"{Describe(slot.ReturnType)}({string.Join(",", slot.GetParameters().Select(p => Describe(p.ParameterType)))})"
            + string.Concat(slot.GetGenericArguments().Select(argument => $" {argument.GenericParameterAttributes} "
                + string.Join(",", argument.GetGenericParameterConstraints().Select(Describe))));

        static string Describe(Type type)
            => type.IsGenericMethodParameter ? $"!!{type.GenericParameterPosition}"
                : type.IsGenericType ? $"{type.GetGenericTypeDefinition()}<{string.Join(",", type.GetGenericArguments().Select(Describe))}>"
                : type.ToString();
    }

    /// <returns>Null if the setup is not for this slot, the empty string if it works, otherwise what is wrong.</returns>
    private static string? CheckSlot(object mock, Surface surface, MethodInfo slot)
    {
        if (Close(surface, slot) is not var (method, closedSlot)) return null;

        var returnType = closedSlot.ReturnType is { IsGenericType: true } task && task.GetGenericTypeDefinition() == typeof(Task<>)
            ? task.GetGenericArguments()[0]
            : closedSlot.ReturnType;
        var expected = Sample(returnType);
        try
        {
            if (Configure() is not { } setup) return null;

            var returns = setup.GetType().GetMethods().Where(m => m.Name == "Returns" && m.GetParameters().Length == 1).ToList();
            if (returnType == typeof(void))
            {
                if (returns.Count > 0) return null;
                setup.GetType().GetMethod("Callback", [typeof(Action)])!.Invoke(setup, [() => { }]);
            }
            else
            {
                if (returns.FirstOrDefault(m => m.GetParameters()[0].ParameterType == returnType) is not { } configure) return null;
                configure.Invoke(setup, [expected]);
            }

            var target = ((IMock)mock).ObjectInstance;
            var actual = closedSlot.Invoke(target, closedSlot.GetParameters().Select(p => Sample(p.ParameterType)).ToArray());
            if (returnType != closedSlot.ReturnType)
            {
                // The mock returns a completed task.
                actual = closedSlot.ReturnType.GetProperty("Result")!.GetValue(actual);
            }
            if (!Equals(actual, expected)) return $"{slot.DeclaringType!.Name}.{slot.Name} returned {actual ?? "null"} instead of {expected ?? "null"}";

            var verification = Configure()!;
            verification.GetType().GetMethod("WasCalled", [typeof(Times)])!.Invoke(verification, [Times.Once]);
            return "";
        }
        catch (TargetInvocationException exception)
        {
            return $"{slot.DeclaringType!.Name}.{slot.Name}: {exception.InnerException!.Message}";
        }

        object? Configure()
        {
            var call = method.Invoke(null, [mock, .. method.GetParameters().Skip(1).Select(p => AnyArgument(p.ParameterType))])!;
            if (!surface.Method.Name.StartsWith("get_", StringComparison.Ordinal)) return call;

            // Returns null for an accessor that the setup does not offer.
            var accessor = call.GetType().GetProperty(surface.IsSetter ? "Setter" : "Getter")!;
            try
            {
                accessor.GetValue(call);
                if (!surface.IsSetter) return call;
            }
            catch (TargetInvocationException exception) when (exception.InnerException is InvalidOperationException)
            {
                return null;
            }

            var set = call.GetType().GetMethod("Set")!;
            return set.GetParameters()[0].ParameterType == typeof(Arg<>).MakeGenericType(closedSlot.GetParameters()[0].ParameterType)
                ? set.Invoke(call, [AnyArgument(set.GetParameters()[0].ParameterType)])
                : null;
        }
    }

    /// <summary>Closes both methods over the same type arguments, if the setup's arguments are those of the slot.</summary>
    private static (MethodInfo Surface, MethodInfo Slot)? Close(Surface surface, MethodInfo slot)
    {
        var arity = slot.GetGenericArguments().Length;
        if (surface.Method.GetGenericArguments().Length != arity) return null;
        if (arity == 0) return ArgumentsMatch(surface, surface.Method, slot) ? (surface.Method, slot) : null;

        foreach (var argument in TypeArguments)
        {
            try
            {
                var closed = (surface.Method.MakeGenericMethod(argument), slot.MakeGenericMethod(argument));
                if (ArgumentsMatch(surface, closed.Item1, closed.Item2)) return closed;
            }
            catch (ArgumentException)
            {
                // The type argument violates a constraint of one of them.
            }
        }

        return null;
    }

    private static bool ArgumentsMatch(Surface surface, MethodInfo method, MethodInfo slot)
        => surface.Method.Name.StartsWith("get_", StringComparison.Ordinal)
            || method.GetParameters().Skip(1).Select(p => p.ParameterType)
                .SequenceEqual(slot.GetParameters().Select(p => typeof(Arg<>).MakeGenericType(p.ParameterType)));

    private static object AnyArgument(Type argument)
        => typeof(Arg).GetMethods().Single(m => m is { Name: "Any", IsGenericMethod: true })
            .MakeGenericMethod(argument.GetGenericArguments()).Invoke(null, null)!;

    private static object? Sample(Type type)
        => type == typeof(void) ? null
            : type == typeof(string) ? "sample"
            : type == typeof(int) ? 42
            : type == typeof(IDisposable) ? DisposableSample
            : type.IsAssignableFrom(typeof(int[])) ? NumbersSample
            : TextSample;

    private static readonly IDisposable DisposableSample = new CancellationTokenSource();
    private static readonly int[] NumbersSample = [1];
    private static readonly string[] TextSample = ["a"];

    /// <param name="Method">The generated extension method, or the getter of an extension property.</param>
    private sealed record Surface(MethodInfo Method, bool IsSetter)
    {
        public string SlotName => (IsSetter ? "set_" + Method.Name.Substring("get_".Length) : Method.Name)
            .Replace("SetItem", "set_Item") switch
        {
            var name when name.EndsWith("Item", StringComparison.Ordinal) && !name.EndsWith("set_Item", StringComparison.Ordinal)
                => name.Substring(0, name.Length - "Item".Length) + "get_Item",
            var name => name
        };
    }
}

public interface IShape00A { IEnumerable<int> All(); }

public interface IShape00B { System.Collections.IEnumerable All(); }

public interface IShape00Both : IShape00A, IShape00B;

public interface IShape01A { IDisposable Open<T>(); }

public interface IShape01B { IDisposable Open<T>() where T : class; }

public interface IShape01Both : IShape01A, IShape01B;

public interface IShape02A { void Open<T>(); }

public interface IShape02B { void Open<T>() where T : class; }

public interface IShape02Both : IShape02A, IShape02B;

public interface IShape03A { string Open<T>(int id); }

public interface IShape03B { string Open<T>(int id) where T : struct; }

public interface IShape03Both : IShape03A, IShape03B;

public interface IShape04A { T Open<T>(); }

public interface IShape04B { T Open<T>() where T : struct; }

public interface IShape04Both : IShape04A, IShape04B;

public interface IShape05A { T Open<T>(); }

public interface IShape05B { U Open<U>() where U : struct; }

public interface IShape05Both : IShape05A, IShape05B;

public interface IShape06A { T Open<T>(); }

public interface IShape06B { U Open<U>(); }

public interface IShape06Both : IShape06A, IShape06B;

public interface IShape07A { T Open<T>() where T : class; }

public interface IShape07B { T Open<T>() where T : struct; }

public interface IShape07Both : IShape07A, IShape07B;

public interface IShape08A { T Echo<T>(T value); }

public interface IShape08B { U Echo<U>(U value); }

public interface IShape08Both : IShape08A, IShape08B;

public interface IShape09A { T Echo<T>(T value) where T : class; }

public interface IShape09B { U Echo<U>(U value) where U : struct; }

public interface IShape09Both : IShape09A, IShape09B;

public interface IShape10A { IEnumerable<T> All<T>() where T : class; }

public interface IShape10B { System.Collections.IEnumerable All<T>(); }

public interface IShape10Both : IShape10A, IShape10B;

public interface IShape11A { IEnumerable<T> All<T>(); }

public interface IShape11B { System.Collections.IEnumerable All<T>() where T : class; }

public interface IShape11Both : IShape11A, IShape11B;

public interface IShape12A { IEnumerable<T> All<T>(); }

public interface IShape12B { IEnumerable<U> All<U>(); }

public interface IShape12Both : IShape12A, IShape12B;

public interface IShape13A { Task<string> Load<T>(); }

public interface IShape13B { Task<string> Load<T>() where T : class; }

public interface IShape13Both : IShape13A, IShape13B;

public interface IShape14A { Task<string> Load(); }

public interface IShape14B { Task<int> Load(); }

public interface IShape14Both : IShape14A, IShape14B;

public interface IShape15A { string Find(int id); }

public interface IShape15B { string? Find(int id); }

public interface IShape15Both : IShape15A, IShape15B;

public interface IShape16A { string Find(int id); }

public interface IShape16B { int Find(int id); }

public interface IShape16Both : IShape16A, IShape16B;

public interface IShape17A { string Find(int id); }

public interface IShape17B { string Find(int id); }

public interface IShape17Both : IShape17A, IShape17B;

public interface IShape18A { void Run(int id); }

public interface IShape18B { int Run(int id); }

public interface IShape18Both : IShape18A, IShape18B;

public interface IShape19A { string Tag { get; } }

public interface IShape19B { int Tag { get; set; } }

public interface IShape19Both : IShape19A, IShape19B;

public interface IShape20A { string Tag { get; } }

public interface IShape20B { string Tag { get; set; } }

public interface IShape20Both : IShape20A, IShape20B;

public interface IShape21A { string? Tag { get; } }

public interface IShape21B { string Tag { get; set; } }

public interface IShape21Both : IShape21A, IShape21B;

public interface IShape22A { string Tag { init; } }

public interface IShape22B { string Tag { get; set; } }

public interface IShape22Both : IShape22A, IShape22B;

public interface IShape23A { string Tag { get; } }

public interface IShape23B { string Tag { set; } }

public interface IShape23Both : IShape23A, IShape23B;

public interface IShape24A { string this[int id] { get; } }

public interface IShape24B { int this[int id] { get; set; } }

public interface IShape24Both : IShape24A, IShape24B;

public interface IShape25A { string this[int id] { get; } }

public interface IShape25B { int this[int id] { set; } }

public interface IShape25Both : IShape25A, IShape25B;

public interface IShape26A { string this[int id] { get; } }

public interface IShape26B { string? this[int id] { get; set; } }

public interface IShape26Both : IShape26A, IShape26B;

public interface IShape27A { string this[int id] { init; } }

public interface IShape27B { string this[int id] { get; set; } }

public interface IShape27Both : IShape27A, IShape27B;

public interface IShape28A { string this[int id] { get; } }

public interface IShape28B { string this[string id] { get; } }

public interface IShape28Both : IShape28A, IShape28B;

#if NET9_0_OR_GREATER
public interface IShape29A { IDisposable Open<T>(); }

public interface IShape29B { IDisposable Open<T>() where T : allows ref struct; }

public interface IShape29Both : IShape29A, IShape29B;
#endif

#if NET9_0_OR_GREATER
public interface IShape30A { IEnumerable<int> All<T>(); }

public interface IShape30B { System.Collections.IEnumerable All<T>() where T : allows ref struct; }

public interface IShape30Both : IShape30A, IShape30B;
#endif

#if NET9_0_OR_GREATER
public interface IShape31A { void Open<T>() where T : allows ref struct; }

public interface IShape31B { void Open<T>(); }

public interface IShape31Both : IShape31A, IShape31B;
#endif
