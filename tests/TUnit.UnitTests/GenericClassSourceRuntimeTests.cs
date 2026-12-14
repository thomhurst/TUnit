using TUnit.Core.Enums;

namespace TUnit.UnitTests;

public class GenericClassSourceRuntimeTests
{
    // Mirrors generated metadata for C<T,U>(T[] first, U second = default!): the generated ArrayType
    // description and the shared lazy constructor resolver.
    public sealed class ArrayConstructor<T, U>
    {
        public ArrayConstructor(T[] first, U second = default!) { }
    }

    public sealed class MatrixConstructor<T, U>
    {
        public MatrixConstructor(T[,] first, U second = default!) { }
    }

    public sealed class NestedArrayConstructor<T, U>
    {
        public NestedArrayConstructor(T[][] first, U second = default!) { }
    }

    public sealed class NestedGenericConstructor<T, U>
    {
        public NestedGenericConstructor(IEnumerable<T[]> first, U second = default!) { }
    }

    public sealed class CollectingConstructor<T, U>
    {
        public CollectingConstructor(T[] first, params U[] rest) { }
    }

    public enum RowEnum { A = 1 }

    public sealed class ScalarCollectingConstructor<T, U>
    {
        public ScalarCollectingConstructor(T first, params U[] rest) { }
    }

    public sealed class OnlyCollectingConstructor<T, U>
    {
        public OnlyCollectingConstructor(params T[] items) { }
    }

    private sealed class DeferredParse : IParsable<DeferredParse>
    {
        public static DeferredParse Parse(string value, IFormatProvider? provider) => throw new InvalidOperationException("Partitioning must not invoke Parse");
        public static bool TryParse(string? value, IFormatProvider? provider, out DeferredParse result) => throw new InvalidOperationException("Partitioning must not invoke TryParse");
    }

    private sealed class ConvertedRowValue;

    private sealed class OperatorRow(bool throws)
    {
        public static implicit operator int(OperatorRow value)
            => value.throws ? throw new InvalidOperationException("Partitioning must not invoke operators") : 2;
        private readonly bool throws = throws;
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(true, true)]
    public async Task Partition_Preserves_Operators_And_Rejects_Unsupported_BuiltIns(bool generated, bool operators)
    {
        var target = operators ? typeof(int) : typeof(Guid);
        IMemberMetadata[] parameters =
        [
            new ParameterMetadata(target) { Name = "first", TypeInfo = generated ? new GenericParameter(0, false) : new ConcreteType(target), CachedIsOptional = false },
            new ParameterMetadata(typeof(string)) { Name = "second", TypeInfo = new GenericParameter(1, false), CachedIsOptional = true }
        ];
        object?[][] original = operators ? [[1], [new OperatorRow(false)], [new OperatorRow(true)]] : [[Guid.Empty], [1], [DateTime.MinValue]];
        var source = new MethodDataSourceAttribute("Rows") { Factory = _ => Rows() };
        var partition = GenericClassRowPartition.Create([target, typeof(string)], GenericClassRowFallback.AllRows, [source], 0);
        var metadata = new DataGeneratorMetadata
        {
            TestBuilderContext = null!, MembersToGenerate = parameters, TestInformation = null,
            Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
            TestClassInstance = null, ClassInstanceArguments = null
        };
        var rows = new List<object?[]?>();
        await foreach (var factory in partition[0].GetDataRowsAsync(metadata)) rows.Add(await factory());
        await Assert.That(rows.Count).IsEqualTo(operators ? 3 : 1);
        for (var i = 0; i < rows.Count; i++) await Assert.That(ReferenceEquals(rows[i], original[i])).IsTrue();
        if (operators) await Assert.That(TUnit.Core.Helpers.CastHelper.Cast<int>(original[1][0])).IsEqualTo(2);
        else await Assert.That(TUnit.Core.Helpers.CastHelper.Cast(typeof(Guid), 1) is Guid).IsFalse();

        async IAsyncEnumerable<Func<Task<object?[]?>>> Rows()
        {
            foreach (var row in original) yield return () => Task.FromResult<object?[]?>(row);
            await Task.CompletedTask;
        }
    }

    private readonly record struct NullableBox<T>(T Value);
    private sealed class NullableBoxRow(bool throws)
    {
        public bool Throws { get; } = throws;
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Partition_Preserves_Registered_Structural_Nullable_Conversions(bool generated)
    {
        TUnit.Core.Converters.AotConverterRegistry.Register<NullableBoxRow, NullableBox<int>>(
            value => value.Throws ? throw new InvalidOperationException("Partitioning must not invoke converters") : new(42));
        TypeInfo description = generated
            ? new ConstructedGeneric(typeof(Nullable<>), [new ConstructedGeneric(typeof(NullableBox<>), [new GenericParameter(0, false)])])
            : new ConcreteType(typeof(NullableBox<int>?));
        IMemberMetadata[] parameters =
        [
            new ParameterMetadata(typeof(NullableBox<int>?)) { Name = "first", TypeInfo = description, CachedIsOptional = false },
            new ParameterMetadata(typeof(string)) { Name = "second", TypeInfo = new GenericParameter(1, false), CachedIsOptional = true }
        ];
        object?[][] original = [[new NullableBox<int>(1)], [new NullableBoxRow(false)], [new NullableBoxRow(true)], [null]];
        var source = new MethodDataSourceAttribute("Rows") { Factory = _ => Rows() };
        var partition = GenericClassRowPartition.Create([typeof(int), typeof(string)], GenericClassRowFallback.AllRows, [source], 0);
        var metadata = new DataGeneratorMetadata
        {
            TestBuilderContext = null!, MembersToGenerate = parameters, TestInformation = null,
            Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
            TestClassInstance = null, ClassInstanceArguments = null
        };
        var rows = new List<object?[]?>();
        await foreach (var factory in partition[0].GetDataRowsAsync(metadata)) rows.Add(await factory());
        await Assert.That(rows.Count).IsEqualTo(original.Length);
        for (var i = 0; i < rows.Count; i++) await Assert.That(ReferenceEquals(rows[i], original[i])).IsTrue();
        await Assert.That(TUnit.Core.Helpers.CastHelper.Cast<NullableBox<int>?>(original[1][0])).IsEqualTo(new NullableBox<int>(42));
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new object()], parameters, [typeof(int), typeof(string)])).IsFalse();

        async IAsyncEnumerable<Func<Task<object?[]?>>> Rows()
        {
            foreach (var row in original) yield return () => Task.FromResult<object?[]?>(row);
            await Task.CompletedTask;
        }
    }

    private sealed class TargetBoxRow;
    private sealed class Wrapper<T>;
    private sealed class Box<T>
    {
        public static implicit operator Box<T>(TargetBoxRow value) => new();
        public static implicit operator Box<T>(Wrapper<T> value) => new();
    }
    private sealed class BoxOperatorRow(bool throws)
    {
        private readonly bool throws = throws;
        public static implicit operator Box<int>(BoxOperatorRow value)
            => value.throws ? throw new InvalidOperationException("Partitioning must not invoke operators") : new();
    }
    private sealed class WrongBoxOperatorRow
    {
        public static implicit operator Box<string>(WrongBoxOperatorRow value) => new();
    }

    private sealed class BoxConvertible(bool throws) : DeferredConvertible(throws)
    {
        public override object ToType(Type conversionType, IFormatProvider? provider)
            => throws ? throw new InvalidOperationException("Partitioning must not invoke ToType") : new Box<int>();
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(true, true)]
    public async Task Partition_Preserves_Generic_Trailing_And_Structural_Operator_Rows(bool generated, bool operators)
    {
        Type[] arguments = operators ? [typeof(int), typeof(string)] : [typeof(int[]), typeof(string)];
        var target = operators ? typeof(Box<int>) : typeof(int[]);
        TypeInfo description = generated
            ? operators ? new ConstructedGeneric(typeof(Box<>), [new GenericParameter(0, false)]) : new GenericParameter(0, false)
            : new ConcreteType(target);
        IMemberMetadata[] parameters = operators
            ? [new ParameterMetadata(target) { Name = "first", TypeInfo = description, CachedIsOptional = false },
               new ParameterMetadata(typeof(string)) { Name = "second", TypeInfo = new GenericParameter(1, false), CachedIsOptional = true }]
            : [new ParameterMetadata(target) { Name = "items", TypeInfo = description, CachedIsOptional = false }];
        object?[][] original = operators
            ? [[new Box<int>()], [new BoxOperatorRow(false)], [new BoxOperatorRow(true)], [new TargetBoxRow()], [new Wrapper<int>()], [new BoxConvertible(false)], [new BoxConvertible(true)]]
            : [[new int[] { 1 }], [2, 3], []];
        foreach (var row in original)
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow(row, parameters, arguments)).IsTrue();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow(
            operators ? [new WrongBoxOperatorRow()] : [new object(), new object()], parameters, arguments)).IsFalse();
        if (operators)
        {
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new Wrapper<string>()], parameters, arguments)).IsFalse();
            await Assert.That(TUnit.Core.Helpers.CastHelper.Cast(typeof(Box<int>), new Wrapper<string>()) is Box<int>).IsFalse();
        }
        var source = new MethodDataSourceAttribute("Rows") { Factory = _ => Rows() };
        var partition = GenericClassRowPartition.Create(arguments, GenericClassRowFallback.AllRows, [source], 0);
        var metadata = new DataGeneratorMetadata
        {
            TestBuilderContext = null!, MembersToGenerate = parameters, TestInformation = null,
            Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
            TestClassInstance = null, ClassInstanceArguments = null
        };
        var rows = new List<object?[]?>();
        await foreach (var factory in partition[0].GetDataRowsAsync(metadata)) rows.Add(await factory());
        await Assert.That(rows.Count).IsEqualTo(original.Length);
        for (var i = 0; i < rows.Count; i++) await Assert.That(ReferenceEquals(rows[i], original[i])).IsTrue();
        if (operators)
        {
            await Assert.That(TUnit.Core.Helpers.CastHelper.Cast<Box<int>>(original[1][0]) is Box<int>).IsTrue();
            await Assert.That(TUnit.Core.Helpers.CastHelper.Cast<Box<int>>(original[3][0]) is Box<int>).IsTrue();
            await Assert.That(TUnit.Core.Helpers.CastHelper.Cast<Box<int>>(original[4][0]) is Box<int>).IsTrue();
            await Assert.That(TUnit.Core.Helpers.CastHelper.Cast<Box<int>>(original[5][0]) is Box<int>).IsTrue();
        }
        else await Assert.That(TUnit.Core.Helpers.CastHelper.ToTrailingArray<int>(new object[] { 2, 3 }).Length).IsEqualTo(2);

        async IAsyncEnumerable<Func<Task<object?[]?>>> Rows()
        {
            foreach (var row in original) yield return () => Task.FromResult<object?[]?>(row);
            await Task.CompletedTask;
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Generic_Parameter_Params_Interface_Collects_Expanded_Rows(bool generated)
    {
        IMemberMetadata[] parameters = [new ParameterMetadata(typeof(IEnumerable<int>))
        {
            Name = "items", CachedIsParams = true, CachedIsOptional = false,
            TypeInfo = generated ? new GenericParameter(0, false) : new ConcreteType(typeof(IEnumerable<int>))
        }];
        Type[] arguments = [typeof(IEnumerable<int>), typeof(string)];
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([1, 2], parameters, arguments)).IsTrue();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([], parameters, arguments)).IsTrue();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new object(), new object()], parameters, arguments)).IsFalse();
        parameters = [new ParameterMetadata(typeof(IEnumerable<int>))
        {
            Name = "items", CachedIsParams = false, CachedIsOptional = false,
            TypeInfo = generated ? new GenericParameter(0, false) : new ConcreteType(typeof(IEnumerable<int>))
        }];
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([1, 2], parameters, arguments)).IsFalse();
    }

    private sealed class DeferredEnumerable : System.Collections.IEnumerable
    {
        public System.Collections.IEnumerator GetEnumerator()
            => throw new InvalidOperationException("Partitioning must not enumerate user data");
    }

    private class DeferredConvertible(bool throws) : IConvertible
    {
        public TypeCode GetTypeCode() => TypeCode.Object;
        public int ToInt32(IFormatProvider? provider) => throws ? throw new InvalidOperationException("Partitioning must not convert user values") : 2;
        public virtual object ToType(Type conversionType, IFormatProvider? provider) => ToInt32(provider);
        public bool ToBoolean(IFormatProvider? provider) => throw new NotSupportedException();
        public byte ToByte(IFormatProvider? provider) => throw new NotSupportedException();
        public char ToChar(IFormatProvider? provider) => throw new NotSupportedException();
        public DateTime ToDateTime(IFormatProvider? provider) => throws ? throw new InvalidOperationException("Partitioning must not convert user values") : DateTime.MinValue;
        public decimal ToDecimal(IFormatProvider? provider) => throw new NotSupportedException();
        public double ToDouble(IFormatProvider? provider) => throw new NotSupportedException();
        public short ToInt16(IFormatProvider? provider) => throw new NotSupportedException();
        public long ToInt64(IFormatProvider? provider) => throw new NotSupportedException();
        public sbyte ToSByte(IFormatProvider? provider) => throw new NotSupportedException();
        public float ToSingle(IFormatProvider? provider) => throw new NotSupportedException();
        public string ToString(IFormatProvider? provider) => throw new NotSupportedException();
        public ushort ToUInt16(IFormatProvider? provider) => throw new NotSupportedException();
        public uint ToUInt32(IFormatProvider? provider) => throw new NotSupportedException();
        public ulong ToUInt64(IFormatProvider? provider) => throw new NotSupportedException();
    }

    public sealed class Parsed<T> : IParsable<Parsed<T>>
    {
        public static Parsed<T> Parse(string value, IFormatProvider? provider)
            => value == "throw" ? throw new InvalidOperationException("Partitioning must not parse user values") : new();
        public static bool TryParse(string? value, IFormatProvider? provider, out Parsed<T> result)
            => throw new InvalidOperationException("Partitioning must not parse user values");
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(true, true)]
    public async Task Partition_Retains_NonPrimitive_And_Constructed_Parsing_Conversions(bool generated, bool parsing)
    {
        var target = parsing ? typeof(Parsed<int>) : typeof(DateTime);
        IMemberMetadata[] parameters =
        [
            new ParameterMetadata(target) { Name = "first", TypeInfo = generated
                ? parsing ? new ConstructedGeneric(typeof(Parsed<>), [new GenericParameter(0, false)]) : new GenericParameter(0, false)
                : new ConcreteType(target), CachedIsOptional = false },
            new ParameterMetadata(typeof(string)) { Name = "second", TypeInfo = new GenericParameter(1, false), CachedIsOptional = true }
        ];
        object?[][] original = parsing ? [[new Parsed<int>()], ["valid"], ["throw"]]
            : [[DateTime.MinValue], [new DeferredConvertible(false)], [new DeferredConvertible(true)]];
        var source = new MethodDataSourceAttribute("Rows") { Factory = _ => Rows() };
        var partition = GenericClassRowPartition.Create([parsing ? typeof(int) : target, typeof(string)], GenericClassRowFallback.AllRows, [source], 0);
        var metadata = new DataGeneratorMetadata
        {
            TestBuilderContext = null!, MembersToGenerate = parameters, TestInformation = null,
            Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
            TestClassInstance = null, ClassInstanceArguments = null
        };
        var rows = new List<object?[]?>();
        await foreach (var factory in partition[0].GetDataRowsAsync(metadata)) rows.Add(await factory());
        await Assert.That(rows.Count).IsEqualTo(original.Length);
        for (var i = 0; i < rows.Count; i++) await Assert.That(ReferenceEquals(rows[i], original[i])).IsTrue();
        if (parsing) await Assert.That(TUnit.Core.Helpers.CastHelper.Cast<Parsed<int>>(original[1][0])).IsNotNull();
        else await Assert.That(TUnit.Core.Helpers.CastHelper.Cast<DateTime>(original[1][0])).IsEqualTo(DateTime.MinValue);

        async IAsyncEnumerable<Func<Task<object?[]?>>> Rows()
        {
            foreach (var row in original) yield return () => Task.FromResult<object?[]?>(row);
            await Task.CompletedTask;
        }
    }

    [Test]
    public async Task Constructor_Conversion_Does_Not_Override_Declared_Source_Mapping()
    {
        var source = new MethodDataSourceAttribute("Rows") { Factory = _ => OneRow(() => Task.FromResult<object?[]?>([2])) };
        GenericClassRowPartition.ConfigureInferredSource(source, false, typeof(int));
        var coordinator = new GenericClassRowPartition.Coordinator([typeof(string)], GenericClassRowFallback.None, [source], [0]);
        var evaluation = await coordinator.EvaluateAsync(new DataGeneratorMetadata
        {
            TestBuilderContext = null!, MembersToGenerate = [new ParameterMetadata(typeof(string)) { Name = "value", TypeInfo = new GenericParameter(0, false) }],
            TestInformation = null, Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
            TestClassInstance = null, ClassInstanceArguments = null
        });
        await Assert.That(evaluation.AnyRowInfers).IsFalse();
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task Partition_Retains_Array_And_Custom_Convertible_Rows(bool generated, bool array)
    {
        var constructor = (generated ? typeof(ArrayConstructor<,>) : typeof(ArrayConstructor<int, string>)).GetConstructors()[0];
        IMemberMetadata[] parameters =
        [
            array
                ? new ParameterMetadata(typeof(object)) { Name = "first", TypeInfo = generated ? new ArrayType(new GenericParameter(0, false, "T")) : new ConcreteType(typeof(int[])), ReflectionInfo = constructor.GetParameters()[0], CachedIsOptional = false }
                : new ParameterMetadata(typeof(int)) { Name = "first", TypeInfo = generated ? new GenericParameter(0, false) : new ConcreteType(typeof(int)), CachedIsOptional = false },
            new ParameterMetadata(typeof(string)) { Name = "second", TypeInfo = generated ? new GenericParameter(1, false) : new ConcreteType(typeof(string)), CachedIsOptional = true }
        ];
        if (generated && array)
        {
            parameters = ParameterMetadataFactory.ForConstructor(typeof(ArrayConstructor<,>), true, parameters.Cast<ParameterMetadata>().ToArray());
        }
        object?[][] original = array ? [[new int[] { 1 }], [new long[] { 2 }], [new object[] { new DeferredConvertible(true) }]] : [[1], [new DeferredConvertible(false)], [new DeferredConvertible(true)]];
        var source = new MethodDataSourceAttribute("Rows") { Factory = _ => Rows() };
        var partition = GenericClassRowPartition.Create([typeof(int), typeof(string)], GenericClassRowFallback.AllRows, [source], 0);
        var metadata = new DataGeneratorMetadata
        {
            TestBuilderContext = null!, MembersToGenerate = parameters, TestInformation = null,
            Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
            TestClassInstance = null, ClassInstanceArguments = null
        };
        var rows = new List<object?[]?>();
        await foreach (var factory in partition[0].GetDataRowsAsync(metadata)) rows.Add(await factory());
        await Assert.That(rows.Count).IsEqualTo(original.Length);
        for (var i = 0; i < rows.Count; i++) await Assert.That(ReferenceEquals(rows[i], original[i])).IsTrue();
        if (array) await Assert.That(TUnit.Core.Helpers.CastHelper.Cast<int[]>(original[1][0])![0]).IsEqualTo(2);
        else await Assert.That(TUnit.Core.Helpers.CastHelper.Cast<int>(original[1][0])).IsEqualTo(2);

        async IAsyncEnumerable<Func<Task<object?[]?>>> Rows()
        {
            foreach (var row in original) yield return () => Task.FromResult<object?[]?>(row);
            await Task.CompletedTask;
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Partition_Retains_Conversions_To_Array_Valued_Generic_Parameters(bool generated)
    {
        IMemberMetadata[] parameters =
        [
            new ParameterMetadata(typeof(int[])) { Name = "first", TypeInfo = generated ? new GenericParameter(0, false) : new ConcreteType(typeof(int[])), CachedIsOptional = false },
            new ParameterMetadata(typeof(string)) { Name = "second", TypeInfo = generated ? new GenericParameter(1, false) : new ConcreteType(typeof(string)), CachedIsOptional = true }
        ];
        object?[][] original = [[new int[] { 1 }], [new long[] { 2 }], [new object[] { new DeferredConvertible(true) }], [3]];
        var source = new MethodDataSourceAttribute("Rows") { Factory = _ => Rows() };
        var partition = GenericClassRowPartition.Create([typeof(int[]), typeof(string)], GenericClassRowFallback.AllRows, [source], 0);
        var metadata = new DataGeneratorMetadata
        {
            TestBuilderContext = null!, MembersToGenerate = parameters, TestInformation = null,
            Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
            TestClassInstance = null, ClassInstanceArguments = null
        };
        var rows = new List<object?[]?>();
        await foreach (var factory in partition[0].GetDataRowsAsync(metadata)) rows.Add(await factory());
        await Assert.That(rows.Count).IsEqualTo(original.Length);
        for (var i = 0; i < rows.Count; i++) await Assert.That(ReferenceEquals(rows[i], original[i])).IsTrue();
        await Assert.That(TUnit.Core.Helpers.CastHelper.Cast<int[]>(original[1][0])![0]).IsEqualTo(2);
        await Assert.That(TUnit.Core.Helpers.CastHelper.Cast<int[]>(original[3][0])![0]).IsEqualTo(3);
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new string[] { "invalid" }], parameters, [typeof(int[]), typeof(string)])).IsFalse();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new long[,] { { 2 } }], parameters, [typeof(int[]), typeof(string)])).IsFalse();

        async IAsyncEnumerable<Func<Task<object?[]?>>> Rows()
        {
            foreach (var row in original) yield return () => Task.FromResult<object?[]?>(row);
            await Task.CompletedTask;
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Partition_Retains_Enumerable_Scalar_Rows_Without_Enumeration(bool generated)
    {
        IMemberMetadata[] parameters =
        [
            new ParameterMetadata(typeof(int)) { Name = "first", TypeInfo = generated ? new GenericParameter(0, false) : new ConcreteType(typeof(int)), CachedIsOptional = false },
            new ParameterMetadata(typeof(string)) { Name = "second", TypeInfo = generated ? new GenericParameter(1, false) : new ConcreteType(typeof(string)), CachedIsOptional = true }
        ];
        object?[][] original = [[1], [new List<int> { 2 }], [new DeferredEnumerable()]];
        var source = new MethodDataSourceAttribute("Rows") { Factory = _ => Rows() };
        var partition = GenericClassRowPartition.Create([typeof(int), typeof(string)], GenericClassRowFallback.AllRows, [source], 0);
        var metadata = new DataGeneratorMetadata
        {
            TestBuilderContext = null!, MembersToGenerate = parameters, TestInformation = null,
            Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
            TestClassInstance = null, ClassInstanceArguments = null
        };
        var rows = new List<object?[]?>();
        await foreach (var factory in partition[0].GetDataRowsAsync(metadata)) rows.Add(await factory());
        await Assert.That(rows.Count).IsEqualTo(original.Length);
        for (var i = 0; i < rows.Count; i++) await Assert.That(ReferenceEquals(rows[i], original[i])).IsTrue();
        await Assert.That(TUnit.Core.Helpers.CastHelper.Cast<int>(original[1][0])).IsEqualTo(2);
        // CastHelper does not unwrap arrays, and does not unwrap into enumerable targets.
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new int[] { 2 }], parameters, [typeof(int), typeof(string)])).IsFalse();
        parameters[0] = new ParameterMetadata(typeof(List<int>)) { Name = "first", TypeInfo = new ConcreteType(typeof(List<int>)), CachedIsOptional = false };
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new DeferredEnumerable()], parameters, [typeof(int), typeof(string)])).IsFalse();

        async IAsyncEnumerable<Func<Task<object?[]?>>> Rows()
        {
            foreach (var row in original) yield return () => Task.FromResult<object?[]?>(row);
            await Task.CompletedTask;
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Partition_Retains_Convertible_String_Rows(bool generated)
    {
        IMemberMetadata[] parameters =
        [
            new ParameterMetadata(typeof(string)) { Name = "first", TypeInfo = generated ? new GenericParameter(0, false) : new ConcreteType(typeof(string)), CachedIsOptional = false },
            new ParameterMetadata(typeof(int)) { Name = "second", TypeInfo = generated ? new GenericParameter(1, false) : new ConcreteType(typeof(int)), CachedIsOptional = true }
        ];
        object?[][] original = [["a"], [123], [1.5m], [true], ['x'], [RowEnum.A], [new DateTime(2026, 1, 2)]];
        var source = new MethodDataSourceAttribute("Rows") { Factory = _ => Rows() };
        var partition = GenericClassRowPartition.Create([typeof(string), typeof(int)], GenericClassRowFallback.AllRows, [source], 0);
        var metadata = new DataGeneratorMetadata
        {
            TestBuilderContext = null!, MembersToGenerate = parameters, TestInformation = null,
            Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
            TestClassInstance = null, ClassInstanceArguments = null
        };
        var rows = new List<object?[]?>();
        await foreach (var factory in partition[0].GetDataRowsAsync(metadata)) rows.Add(await factory());
        await Assert.That(rows.Count).IsEqualTo(original.Length);
        for (var i = 0; i < rows.Count; i++)
        {
            await Assert.That(ReferenceEquals(rows[i], original[i])).IsTrue();
            await Assert.That(TUnit.Core.Helpers.CastHelper.Cast<string>(rows[i]![0]))
                .IsEqualTo(Convert.ChangeType(original[i][0], typeof(string), System.Globalization.CultureInfo.InvariantCulture) as string);
        }
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new object()], parameters, [typeof(string), typeof(int)])).IsFalse();

        async IAsyncEnumerable<Func<Task<object?[]?>>> Rows()
        {
            foreach (var row in original) yield return () => Task.FromResult<object?[]?>(row);
            await Task.CompletedTask;
        }
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task Partition_Retains_Enum_And_Registered_Constructed_Conversions(bool generated, bool constructed)
    {
        TUnit.Core.Converters.AotConverterRegistry.Register<ConvertedRowValue, List<int>>(
            _ => throw new InvalidOperationException("Partitioning must not invoke converters"));
        TypeInfo first = constructed
            ? generated ? new ConstructedGeneric(typeof(List<>), [new GenericParameter(0, false)]) : new ConcreteType(typeof(List<int>))
            : generated ? new GenericParameter(0, false) : new ConcreteType(typeof(int));
        IMemberMetadata[] parameters =
        [
            new ParameterMetadata(constructed ? typeof(List<int>) : typeof(int)) { Name = "first", TypeInfo = first, CachedIsOptional = false },
            new ParameterMetadata(typeof(string)) { Name = "second", TypeInfo = generated ? new GenericParameter(1, false) : new ConcreteType(typeof(string)), CachedIsOptional = true }
        ];
        object?[][] original = constructed ? [[new List<int>()], [new ConvertedRowValue()]] : [[1], [RowEnum.A]];
        var source = new MethodDataSourceAttribute("Rows") { Factory = _ => Rows() };
        var partition = GenericClassRowPartition.Create([typeof(int), typeof(string)], GenericClassRowFallback.AllRows, [source], 0);
        var metadata = new DataGeneratorMetadata
        {
            TestBuilderContext = null!, MembersToGenerate = parameters, TestInformation = null,
            Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
            TestClassInstance = null, ClassInstanceArguments = null
        };
        var rows = new List<object?[]?>();
        await foreach (var factory in partition[0].GetDataRowsAsync(metadata)) rows.Add(await factory());
        await Assert.That(rows.Count).IsEqualTo(original.Length);
        for (var i = 0; i < rows.Count; i++) await Assert.That(ReferenceEquals(rows[i], original[i])).IsTrue();
        if (constructed)
        {
            // A registered List<int> target must not admit an unrelated closed instantiation.
            parameters[0] = new ParameterMetadata(typeof(List<string>)) { Name = "first", TypeInfo = generated
                ? new ConstructedGeneric(typeof(List<>), [new GenericParameter(1, false)]) : new ConcreteType(typeof(List<string>)), CachedIsOptional = false };
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new ConvertedRowValue()], parameters, [typeof(int), typeof(string)])).IsFalse();
        }
        else
        {
            await Assert.That(TUnit.Core.Helpers.CastHelper.Cast<int>(RowEnum.A)).IsEqualTo(1);
        }

        async IAsyncEnumerable<Func<Task<object?[]?>>> Rows()
        {
            foreach (var row in original) yield return () => Task.FromResult<object?[]?>(row);
            await Task.CompletedTask;
        }
    }

    [Test]
    public async Task Parseable_Candidates_Do_Not_Invoke_User_Parsing()
    {
        IMemberMetadata[] parameters = [new ParameterMetadata(typeof(DeferredParse))
        {
            Name = "value", TypeInfo = new GenericParameter(0, false), CachedIsOptional = false
        }];
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow(["value"], parameters, [typeof(DeferredParse)])).IsTrue();
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task Partition_Retains_Empty_And_Parseable_Rows(bool generated, bool collecting)
    {
        Type[] arguments = collecting ? [typeof(int), typeof(string)] : [typeof(Guid), typeof(int)];
        IMemberMetadata[] parameters = collecting
            ? generated
                ? ParameterMetadataFactory.ForConstructor(typeof(OnlyCollectingConstructor<,>), true,
                    new ParameterMetadata(typeof(object)) { Name = "items", TypeInfo = new ArrayType(new GenericParameter(0, false, "T")), CachedIsOptional = false, CachedIsParams = true })
                : [new ParameterMetadata(typeof(int[])) { Name = "items", TypeInfo = new ConcreteType(typeof(int[])), CachedIsOptional = false, CachedIsParams = true }]
            : [new ParameterMetadata(typeof(Guid)) { Name = "first", TypeInfo = generated ? new GenericParameter(0, false) : new ConcreteType(typeof(Guid)), CachedIsOptional = false },
               new ParameterMetadata(typeof(int)) { Name = "second", TypeInfo = generated ? new GenericParameter(1, false) : new ConcreteType(typeof(int)), CachedIsOptional = true }];
        object?[][] original = collecting ? [[], [new int[] { 1 }]] : [[Guid.Empty], ["00112233-4455-6677-8899-aabbccddeeff"]];
        var source = new MethodDataSourceAttribute("Rows") { Factory = _ => Rows() };
        var partition = GenericClassRowPartition.Create(arguments, GenericClassRowFallback.AllRows, [source], 0);
        var metadata = new DataGeneratorMetadata
        {
            TestBuilderContext = null!, MembersToGenerate = parameters, TestInformation = null,
            Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
            TestClassInstance = null, ClassInstanceArguments = null
        };
        var rows = new List<object?[]?>();
        await foreach (var factory in partition[0].GetDataRowsAsync(metadata)) rows.Add(await factory());
        await Assert.That(rows.Count).IsEqualTo(original.Length);
        for (var i = 0; i < rows.Count; i++) await Assert.That(ReferenceEquals(rows[i], original[i])).IsTrue();
        if (collecting)
        {
            IMemberMetadata[] required = [new ParameterMetadata(typeof(int)) { Name = "first", TypeInfo = new ConcreteType(typeof(int)), CachedIsOptional = false }];
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow([], required, arguments)).IsFalse();
        }
        else
        {
            await Assert.That(TUnit.Core.Helpers.CastHelper.Cast<Guid>(original[1][0])).IsEqualTo(Guid.Parse((string)original[1][0]!));
        }

        async IAsyncEnumerable<Func<Task<object?[]?>>> Rows()
        {
            foreach (var row in original) yield return () => Task.FromResult<object?[]?>(row);
            await Task.CompletedTask;
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Trailing_Arrays_Convert_Each_Element(bool generated)
    {
        IMemberMetadata[] parameters = generated
            ? ParameterMetadataFactory.ForConstructor(typeof(ScalarCollectingConstructor<,>), true,
                new ParameterMetadata(typeof(object)) { Name = "first", TypeInfo = new GenericParameter(0, false), CachedIsOptional = false },
                new ParameterMetadata(typeof(object)) { Name = "rest", TypeInfo = new ArrayType(new GenericParameter(1, false, "U")), CachedIsOptional = false, CachedIsParams = true })
            : typeof(ScalarCollectingConstructor<long, int>).GetConstructors()[0].GetParameters().Select(p => (IMemberMetadata)new ParameterMetadata(p.ParameterType)
                { Name = p.Name!, TypeInfo = new ConcreteType(p.ParameterType), ReflectionInfo = p }).ToArray();
        object?[][] original = [[1L, new int[] { 1 }], [2L, new object?[] { 2, null, "3" }], [3L, Array.CreateInstance(typeof(object), [1], [1])]];
        ((Array)original[2][1]!).SetValue(4, 1);
        var source = new MethodDataSourceAttribute("Rows") { Factory = _ => Rows() };
        var coordinator = new GenericClassRowPartition.Coordinator([typeof(long), typeof(int)], GenericClassRowFallback.AllRows, [source], [0]);
        var evaluation = await coordinator.EvaluateAsync(new DataGeneratorMetadata
        {
            TestBuilderContext = null!, MembersToGenerate = parameters, TestInformation = null,
            Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
            TestClassInstance = null, ClassInstanceArguments = null
        });
        await Assert.That(evaluation.AnyRowInfers).IsTrue();
        foreach (var row in evaluation.RowsByIndex[0]!)
        {
            await Assert.That(row.InfersTypeArguments).IsTrue();
        }
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([1L, new object[] { new object() }], parameters, [typeof(long), typeof(int)])).IsFalse();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([1L, new int[1, 1]], parameters, [typeof(long), typeof(int)])).IsFalse();

        async IAsyncEnumerable<Func<Task<object?[]?>>> Rows()
        {
            foreach (var row in original) yield return () => Task.FromResult<object?[]?>(row);
            await Task.CompletedTask;
        }
    }

    [Test]
    [Arguments(typeof(IEnumerable<>))]
    [Arguments(typeof(ICollection<>))]
    [Arguments(typeof(IList<>))]
    [Arguments(typeof(IReadOnlyCollection<>))]
    [Arguments(typeof(IReadOnlyList<>))]
    public async Task Vector_Array_Covariance_Matches_Closed_Collection_Parameters(Type definition)
    {
        IMemberMetadata[] parameters =
        [
            new ParameterMetadata(typeof(object)) { Name = "first", TypeInfo = new ConstructedGeneric(definition, [new GenericParameter(0, false)]), CachedIsOptional = false },
            new ParameterMetadata(typeof(int)) { Name = "second", TypeInfo = new ConcreteType(typeof(int)), CachedIsOptional = true }
        ];
        foreach (object value in new object[] { new string[1], new int[1], new string[1, 1], Array.CreateInstance(typeof(string), [1], [1]) })
        {
            var expected = definition.MakeGenericType(typeof(object)).IsInstanceOfType(value);
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow([value], parameters, [typeof(object)])).IsEqualTo(expected);
        }
    }

    [Test]
    public async Task Constructor_Partition_Preserves_Params_Interface_Elements()
    {
        IMemberMetadata[] parameters =
        [
            new ParameterMetadata(typeof(int[])) { Name = "first", TypeInfo = new ConcreteType(typeof(int[])), CachedIsOptional = false },
            new ParameterMetadata(typeof(IEnumerable<string>)) { Name = "rest", TypeInfo = new ConstructedGeneric(typeof(IEnumerable<>), [new GenericParameter(1, false)]), CachedIsOptional = false, CachedIsParams = true }
        ];
        foreach (object?[] row in new object?[][] { [new int[] { 1 }], [new int[] { 1 }, "a"], [new int[] { 1 }, "a", "b"], [new int[] { 1 }, new List<string>()] })
        {
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow(row, parameters, [typeof(int), typeof(string)])).IsTrue();
        }
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new int[] { 1 }, new object()], parameters, [typeof(int), typeof(string)])).IsFalse();
        parameters[0] = new ParameterMetadata(typeof(long)) { Name = "first", TypeInfo = new ConcreteType(typeof(long)), CachedIsOptional = false };
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([2, "b", "c"], parameters, [typeof(long), typeof(string)])).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Partition_Preserves_Trailing_Collections_And_Enum_Conversions(bool generated)
    {
        foreach (var collection in new[] { false, true })
        {
            Type[] arguments = collection ? [typeof(int), typeof(string)] : [typeof(RowEnum), typeof(int)];
            var closed = collection ? typeof(CollectingConstructor<int, string>) : null;
            IMemberMetadata[] parameters = collection
                ? generated
                    ? ParameterMetadataFactory.ForConstructor(typeof(CollectingConstructor<,>), true,
                        new ParameterMetadata(typeof(object)) { Name = "first", TypeInfo = new ArrayType(new GenericParameter(0, false, "T")), CachedIsOptional = false, CachedIsParams = false },
                        new ParameterMetadata(typeof(object)) { Name = "rest", TypeInfo = new ArrayType(new GenericParameter(1, false, "U")), CachedIsOptional = false, CachedIsParams = true })
                    : closed!.GetConstructors()[0].GetParameters().Select(p => (IMemberMetadata)new ParameterMetadata(p.ParameterType)
                        { Name = p.Name!, TypeInfo = new ConcreteType(p.ParameterType), ReflectionInfo = p }).ToArray()
                : [new ParameterMetadata(typeof(RowEnum)) { Name = "first", TypeInfo = generated ? new GenericParameter(0, false) : new ConcreteType(typeof(RowEnum)), CachedIsOptional = false },
                   new ParameterMetadata(typeof(int)) { Name = "second", TypeInfo = generated ? new GenericParameter(1, false) : new ConcreteType(typeof(int)), CachedIsOptional = true }];
            object?[][] original = collection
                ? [[new int[] { 1 }, new string[] { "a" }], [new int[] { 2 }, "b", "c"], [new int[] { 3 }], [new int[] { 4 }, "d"]]
                : [[RowEnum.A], [1], [1, 2]];
            foreach (var row in original)
            {
                await Assert.That(GenericClassRowPartition.MatchesConstructorRow(row, parameters, arguments)).IsTrue();
            }
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow(collection ? [new int[] { 1 }, new object()] : [new object()], parameters, arguments)).IsFalse();
            var source = new MethodDataSourceAttribute("Rows") { Factory = _ => Rows() };
            var partition = GenericClassRowPartition.Create(arguments, GenericClassRowFallback.AllRows, [source], 0);
            var metadata = new DataGeneratorMetadata
            {
                TestBuilderContext = null!, MembersToGenerate = parameters, TestInformation = null,
                Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
                TestClassInstance = null, ClassInstanceArguments = null
            };
            var rows = new List<object?[]?>();
            await foreach (var factory in partition[0].GetDataRowsAsync(metadata))
            {
                rows.Add(await factory());
            }
            await Assert.That(rows.Count).IsEqualTo(original.Length);
            for (var i = 0; i < rows.Count; i++)
            {
                await Assert.That(ReferenceEquals(rows[i], original[i])).IsTrue();
            }

            async IAsyncEnumerable<Func<Task<object?[]?>>> Rows()
            {
                foreach (var row in original)
                {
                    yield return () => Task.FromResult<object?[]?>(row);
                }
                await Task.CompletedTask;
            }
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Optional_Partition_Retains_Full_Null_And_Convertible_Rows(bool generated)
    {
        foreach (var numeric in new[] { false, true })
        {
            Type[] arguments = numeric ? [typeof(long), typeof(int)] : [typeof(int), typeof(string)];
            IMemberMetadata[] parameters =
            [
                new ParameterMetadata(arguments[0]) { Name = "first", TypeInfo = generated ? new GenericParameter(0, false) : new ConcreteType(arguments[0]), CachedIsOptional = false },
                new ParameterMetadata(arguments[1]) { Name = "second", TypeInfo = generated ? new GenericParameter(1, false) : new ConcreteType(arguments[1]), CachedIsOptional = true }
            ];
            object?[][] original = numeric ? [[1L], [1], [2, 3]] : [[1], [null], [2, null]];
            var source = new MethodDataSourceAttribute("Rows") { Factory = _ => Rows() };
            var partition = GenericClassRowPartition.Create(arguments, GenericClassRowFallback.AllRows, [source], 0);
            var metadata = new DataGeneratorMetadata
            {
                TestBuilderContext = null!, MembersToGenerate = parameters, TestInformation = null,
                Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
                TestClassInstance = null, ClassInstanceArguments = null
            };
            var rows = new List<object?[]?>();
            await foreach (var factory in partition[0].GetDataRowsAsync(metadata))
            {
                rows.Add(await factory());
            }
            await Assert.That(rows.Count).IsEqualTo(original.Length);
            for (var i = 0; i < rows.Count; i++)
            {
                await Assert.That(ReferenceEquals(rows[i], original[i])).IsTrue();
            }

            async IAsyncEnumerable<Func<Task<object?[]?>>> Rows()
            {
                foreach (var row in original)
                {
                    yield return () => Task.FromResult<object?[]?>(row);
                }
                await Task.CompletedTask;
            }
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Partition_Preserves_Supplied_And_Omitted_Optional_Values(bool supplied)
    {
        object?[] original = supplied ? [7, "supplied"] : [7];
        var source = new MethodDataSourceAttribute("Rows") { Factory = _ => OneRow(() => Task.FromResult<object?[]?>(original)) };
        var partition = GenericClassRowPartition.Create([typeof(int)], GenericClassRowFallback.None, [source], 0);
        var factories = await ReadFactories(partition[0]);
        await Assert.That(factories.Count).IsEqualTo(1);
        var row = await factories.Single()();
        await Assert.That(ReferenceEquals(row, original)).IsTrue();
        await Assert.That(row!.Length).IsEqualTo(supplied ? 2 : 1);
        if (supplied)
        {
            await Assert.That(row[1]).IsEqualTo("supplied");
        }
    }

    [Test]
    public async Task Nested_Generic_Constructor_Arguments_Preserve_Covariance()
    {
        IMemberMetadata[] parameters =
        [
            new ParameterMetadata(typeof(object))
            {
                Name = "first", CachedIsOptional = false,
                TypeInfo = new ConstructedGeneric(typeof(IEnumerable<>),
                    [new ConstructedGeneric(typeof(IEnumerable<>), [new ConcreteType(typeof(object))])])
            },
            new ParameterMetadata(typeof(int)) { Name = "second", TypeInfo = new ConcreteType(typeof(int)), CachedIsOptional = true }
        ];
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new List<List<string>>()], parameters, [])).IsTrue();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new List<List<int>>()], parameters, [])).IsFalse();
    }

    [Test]
    [Arguments(typeof(ArrayConstructor<,>), typeof(ArrayConstructor<int, int>), 0)]
    [Arguments(typeof(MatrixConstructor<,>), typeof(MatrixConstructor<int, int>), 1)]
    [Arguments(typeof(NestedArrayConstructor<,>), typeof(NestedArrayConstructor<int, int>), 2)]
    [Arguments(typeof(NestedGenericConstructor<,>), typeof(NestedGenericConstructor<int, int>), 3)]
    public async Task Constructor_Array_Filter_Preserves_Element_Type_And_Rank(Type open, Type closed, int shape)
    {
        // Generated metadata describes the array shape itself, so the filter needs no reflection to recover it.
        IMemberMetadata[] GeneratedParameters() =>
        [
            new ParameterMetadata(typeof(object)) { Name = "first", TypeInfo = GeneratedArrayShape(shape), CachedIsOptional = false },
            new ParameterMetadata(typeof(object)) { Name = "second", TypeInfo = new GenericParameter(1, false, "U"), CachedIsOptional = true }
        ];
        var generated = ParameterMetadataFactory.ForConstructor(open, true, GeneratedParameters().Cast<ParameterMetadata>().ToArray());
        var withoutReflection = GeneratedParameters();
        // Reflection describes the open constructor parameter with the same shape as generated metadata.
        var openFirst = open.GetConstructors()[0].GetParameters()[0].ParameterType;
        await Assert.That(SameShape(TypeInfoDescriber.Describe(openFirst), GeneratedArrayShape(shape))).IsTrue();
        await Assert.That(TypeInfoDescriber.Describe(openFirst).ToString()).IsEqualTo(GeneratedArrayShape(shape).ToString());
        var reflected = closed.GetConstructors()[0].GetParameters().Select(p => (IMemberMetadata)new ParameterMetadata(p.ParameterType)
        {
            Name = p.Name!, TypeInfo = new ConcreteType(p.ParameterType), ReflectionInfo = p
        }).ToArray();
        object valid = shape switch { 1 => new int[1, 1], 2 => new[] { new[] { 1 } }, 3 => new List<int[]> { new[] { 1 } }, _ => new[] { 1 } };
        object invalid = shape switch { 1 => new string[1, 1], 2 => new[] { new[] { "bad" } }, 3 => new List<string[]> { new[] { "bad" } }, _ => new[] { "bad" } };
        foreach (var parameters in new IMemberMetadata[][] { generated, withoutReflection, reflected })
        {
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow([valid], parameters, [typeof(int), typeof(int)])).IsTrue();
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow([invalid], parameters, [typeof(int), typeof(int)])).IsFalse();
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new int[1, 1, 1]], parameters, [typeof(int), typeof(int)])).IsFalse();
            var source = new MethodDataSourceAttribute("Rows")
            {
                Factory = _ => OneRow(() => Task.FromResult<object?[]?>([invalid]))
            };
            var coordinator = new GenericClassRowPartition.Coordinator([typeof(int), typeof(int)], GenericClassRowFallback.None, [source], [0]);
            var evaluation = await coordinator.EvaluateAsync(new DataGeneratorMetadata
            {
                TestBuilderContext = null!, MembersToGenerate = parameters, TestInformation = null,
                Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
                TestClassInstance = null, ClassInstanceArguments = null
            });
            await Assert.That(evaluation.AnyRowInfers).IsFalse();
            await Assert.That(evaluation.RowsByIndex[0]!.Single().InfersTypeArguments).IsFalse();
        }

        // An own-class TestDataRow<string[][]> spreads to a string[] constructor value.
        var (values, _) = TUnit.Core.Helpers.TestDataRowUnwrapper.UnwrapArray([new TestDataRow<string[][]>([["bad"]])]);
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow(values, generated, [typeof(int), typeof(int)])).IsFalse();
    }

    // The description the source generator emits for the first parameter of each constructor shape.
    private static TypeInfo GeneratedArrayShape(int shape)
    {
        TypeInfo element = new GenericParameter(0, false, "T");
        return shape switch
        {
            1 => new ArrayType(element, 2),
            2 => new ArrayType(new ArrayType(element)),
            3 => new ConstructedGeneric(typeof(IEnumerable<>), [new ArrayType(element)]),
            _ => new ArrayType(element),
        };
    }

    // Record equality compares ConstructedGeneric.TypeArguments by reference, so compare structurally.
    private static bool SameShape(TypeInfo left, TypeInfo right) => (left, right) switch
    {
        (ArrayType a, ArrayType b) => a.Rank == b.Rank && a.IsVector == b.IsVector && SameShape(a.ElementType, b.ElementType),
        (ConstructedGeneric a, ConstructedGeneric b) => a.GenericDefinition == b.GenericDefinition
            && a.TypeArguments.Length == b.TypeArguments.Length
            && a.TypeArguments.Zip(b.TypeArguments, SameShape).All(same => same),
        _ => Equals(left, right)
    };

    [Test]
    public async Task Array_Descriptions_Distinguish_Vectors_From_Rank_One_Multidimensional_Arrays()
    {
        TypeInfo element = new GenericParameter(0, false, "T");
        var vector = new ArrayType(element);
        var rankOne = new ArrayType(element) { IsVector = false };
        await Assert.That(vector.IsVector).IsTrue();
        await Assert.That(rankOne.IsVector).IsFalse();
        await Assert.That(new ArrayType(element, 2) { IsVector = true }.IsVector).IsFalse();
        await Assert.That(new ArrayType(element, 2) { IsVector = true }).IsEqualTo(new ArrayType(element, 2));
        await Assert.That(vector).IsNotEqualTo(rankOne);
        await Assert.That(vector.ToString()).IsEqualTo("T[]");
        await Assert.That(rankOne.ToString()).IsEqualTo("T[*]");
        await Assert.That(new ArrayType(new ArrayType(element, 3)).ToString()).IsEqualTo("T[,,][]");

        // Reflection describes open arrays with the same shape, and closed types as concrete types.
        var t = typeof(ArrayConstructor<,>).GetGenericArguments()[0];
        await Assert.That(TypeInfoDescriber.Describe(t.MakeArrayType())).IsEqualTo(vector);
        await Assert.That(TypeInfoDescriber.Describe(t.MakeArrayType(1))).IsEqualTo(rankOne);
        await Assert.That(TypeInfoDescriber.Describe(typeof(int[]))).IsEqualTo(new ConcreteType(typeof(int[])));
        await Assert.That(TypeInfoDescriber.Describe(typeof(int).MakeArrayType(1))).IsEqualTo(new ConcreteType(typeof(int).MakeArrayType(1)));
        var method = typeof(GenericClassSourceRuntimeTests).GetMethod(nameof(MethodArray), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        await Assert.That(TypeInfoDescriber.Describe(method.GetParameters()[0].ParameterType))
            .IsEqualTo(new ArrayType(new GenericParameter(0, true, "TMethod"), 2));

        // The filter keeps the two shapes apart: a vector is never a rank-one multidimensional array.
        var multidimensional = Array.CreateInstance(typeof(int), [1], [1]);
        IMemberMetadata[] Parameters(TypeInfo first) =>
        [
            new ParameterMetadata(typeof(object)) { Name = "first", TypeInfo = first, CachedIsOptional = false },
            new ParameterMetadata(typeof(object)) { Name = "second", TypeInfo = new GenericParameter(1, false, "U"), CachedIsOptional = true }
        ];
        Type[] arguments = [typeof(int), typeof(string)];
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new[] { 1 }], Parameters(vector), arguments)).IsTrue();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([multidimensional], Parameters(vector), arguments)).IsFalse();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([multidimensional], Parameters(rankOne), arguments)).IsTrue();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new[] { 1 }], Parameters(rankOne), arguments)).IsFalse();
    }

    private static void MethodArray<TMethod>(TMethod[,] values) { }

    public sealed class ArrayComparerConstructor<T, U>
    {
        public ArrayComparerConstructor(IComparer<T[]> first, U second = default!) { }
    }

    public sealed class MatrixComparerConstructor<T, U>
    {
        public MatrixComparerConstructor(IComparer<T[,]> first, U second = default!) { }
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(true, true)]
    public async Task Optional_Partition_Preserves_Array_Supertype_Comparers(bool matrix, bool referenceElement)
    {
        var open = matrix ? typeof(MatrixComparerConstructor<,>) : typeof(ArrayComparerConstructor<,>);
        var element = referenceElement ? typeof(string) : typeof(int);
        var closed = referenceElement
            ? (matrix ? typeof(MatrixComparerConstructor<string, int>) : typeof(ArrayComparerConstructor<string, int>))
            : (matrix ? typeof(MatrixComparerConstructor<int, int>) : typeof(ArrayComparerConstructor<int, int>));
        var generated = ParameterMetadataFactory.ForConstructor(open, true,
            new ParameterMetadata(typeof(object)) { Name = "first", TypeInfo = new ConstructedGeneric(typeof(IComparer<>), [new ArrayType(new GenericParameter(0, false, "T"), matrix ? 2 : 1)]), CachedIsOptional = false },
            new ParameterMetadata(typeof(object)) { Name = "second", TypeInfo = new GenericParameter(1, false), CachedIsOptional = true });
        var reflected = closed.GetConstructors()[0].GetParameters().Select(p => (IMemberMetadata)new ParameterMetadata(p.ParameterType)
        {
            Name = p.Name!, TypeInfo = new ConcreteType(p.ParameterType), ReflectionInfo = p
        }).ToArray();
        object[] candidates = [Comparer<object>.Default, Comparer<Array>.Default,
            Comparer<System.Collections.IEnumerable>.Default, Comparer<IEnumerable<int>>.Default,
            Comparer<IList<int>>.Default, Comparer<IReadOnlyList<int>>.Default,
            Comparer<ICollection<int>>.Default, Comparer<IReadOnlyCollection<int>>.Default,
            Comparer<IEnumerable<object>>.Default, Comparer<IList<object>>.Default,
            Comparer<IEnumerable<string>>.Default, Comparer<IList<string>>.Default, Comparer<string>.Default];
        foreach (var parameters in new IMemberMetadata[][] { generated, reflected })
        {
            var source = new MethodDataSourceAttribute("Rows") { Factory = _ => Rows() };
            var partition = GenericClassRowPartition.Create([element, typeof(int)], GenericClassRowFallback.AllRows, [source], 0);
            var metadata = new DataGeneratorMetadata
            {
                TestBuilderContext = null!, MembersToGenerate = parameters, TestInformation = null,
                Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
                TestClassInstance = null, ClassInstanceArguments = null
            };
            var rows = new List<object?[]?>();
            await foreach (var factory in partition[0].GetDataRowsAsync(metadata))
            {
                rows.Add(await factory());
            }
            var expectedType = closed.GetConstructors()[0].GetParameters()[0].ParameterType;
            var accepted = candidates.Where(expectedType.IsInstanceOfType).ToArray();
            await Assert.That(rows.Count).IsEqualTo(accepted.Length + 1);
            await Assert.That(rows[0]![0]).IsNull();
            for (var i = 0; i < accepted.Length; i++)
            {
                await Assert.That(ReferenceEquals(rows[i + 1]![0], accepted[i])).IsTrue();
            }
        }

        async IAsyncEnumerable<Func<Task<object?[]?>>> Rows()
        {
            yield return () => Task.FromResult<object?[]?>([null]);
            foreach (var candidate in candidates)
            {
                yield return () => Task.FromResult<object?[]?>([candidate]);
            }
            await Task.CompletedTask;
        }
    }

    [Test]
    [Arguments(true, false, false)]
    [Arguments(false, false, true)]
    [Arguments(false, true, false)]
    public async Task Omitted_Optional_Rows_Use_Reference_Type_Variance_Only(bool valueTypeElement, bool invariant, bool expectedMatch)
    {
        object first = valueTypeElement ? new List<int>() : new List<string>();
        IMemberMetadata[] parameters =
        [
            new ParameterMetadata(typeof(object))
            {
                Name = "first",
                TypeInfo = new ConstructedGeneric(invariant ? typeof(List<>) : typeof(IEnumerable<>), [new ConcreteType(typeof(object))]),
                CachedIsOptional = false
            },
            new ParameterMetadata(typeof(int))
            {
                Name = "second",
                TypeInfo = new ConcreteType(typeof(int)),
                CachedIsOptional = true
            }
        ];

        var matches = GenericClassRowPartition.MatchesConstructorRow([first], parameters, []);
        await Assert.That(matches).IsEqualTo(expectedMatch);

        // Reflection metadata contains the closed type, while generated metadata describes its structure.
        var closedType = invariant ? typeof(List<object>) : typeof(IEnumerable<object>);
        parameters[0] = new ParameterMetadata(closedType)
        {
            Name = "first",
            TypeInfo = new ConcreteType(closedType),
            CachedIsOptional = false
        };
        var reflectionMatches = GenericClassRowPartition.MatchesConstructorRow([first], parameters, []);
        await Assert.That(reflectionMatches).IsEqualTo(expectedMatch);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Optional_Partition_Preserves_Boxed_Nullable_And_Contravariant_Rows(bool nullable)
    {
        TypeInfo generated = nullable
            ? new ConstructedGeneric(typeof(Nullable<>), [new GenericParameter(0, false)])
            : new ConstructedGeneric(typeof(IComparer<>),
                [new ConstructedGeneric(typeof(IEnumerable<>), [new GenericParameter(0, false)])]);
        var closed = nullable ? typeof(int?) : typeof(IComparer<IEnumerable<int>>);
        object valid = nullable ? 1 : Comparer<object>.Default;
        object invalid = nullable ? "wrong" : Comparer<string>.Default;
        foreach (var description in new[] { generated, new ConcreteType(closed) })
        {
            IMemberMetadata[] parameters =
            [
                new ParameterMetadata(closed) { Name = "first", TypeInfo = description, CachedIsOptional = false },
                new ParameterMetadata(typeof(int)) { Name = "second", TypeInfo = new GenericParameter(1, false), CachedIsOptional = true }
            ];
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow([valid], parameters, [typeof(int), typeof(int)])).IsTrue();
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow([invalid], parameters, [typeof(int), typeof(int)])).IsFalse();
            var source = new MethodDataSourceAttribute("Rows") { Factory = _ => Rows() };
            var partition = GenericClassRowPartition.Create([typeof(int), typeof(int)], GenericClassRowFallback.AllRows, [source], 0);
            var metadata = new DataGeneratorMetadata
            {
                TestBuilderContext = null!, MembersToGenerate = parameters, TestInformation = null,
                Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
                TestClassInstance = null, ClassInstanceArguments = null
            };
            var rows = new List<object?[]?>();
            await foreach (var factory in partition[0].GetDataRowsAsync(metadata))
            {
                rows.Add(await factory());
            }
            await Assert.That(rows.Count).IsEqualTo(2);
            await Assert.That(rows[0]![0]).IsNull();
            await Assert.That(ReferenceEquals(rows[1]![0], valid)).IsTrue();
        }

        async IAsyncEnumerable<Func<Task<object?[]?>>> Rows()
        {
            yield return () => Task.FromResult<object?[]?>([null]);
            yield return () => Task.FromResult<object?[]?>([valid]);
            yield return () => Task.FromResult<object?[]?>([invalid]);
            await Task.CompletedTask;
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Contravariance_Substitutes_Generic_Supertypes(bool inheritedInterface)
    {
        TypeInfo element = new GenericParameter(0, false);
        TypeInfo nested = new ConstructedGeneric(inheritedInterface ? typeof(IReadOnlyList<>) : typeof(List<>), [element]);
        var closed = inheritedInterface ? typeof(IComparer<IReadOnlyList<string>>) : typeof(IComparer<List<string>>);
        foreach (var description in new TypeInfo[] { new ConstructedGeneric(typeof(IComparer<>), [nested]), new ConcreteType(closed) })
        {
            IMemberMetadata[] parameters =
            [
                new ParameterMetadata(closed) { Name = "first", TypeInfo = description, CachedIsOptional = false },
                new ParameterMetadata(typeof(int)) { Name = "second", TypeInfo = new ConcreteType(typeof(int)), CachedIsOptional = true }
            ];
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow([Comparer<IEnumerable<object>>.Default], parameters, [typeof(string)])).IsTrue();
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow([Comparer<IEnumerable<int>>.Default], parameters, [typeof(string)])).IsFalse();
        }
    }

    [Test]
    public async Task Null_Evaluated_Row_Uses_Original_Factory()
    {
        var calls = 0;
        var state = new EvaluatedDataRow(null, () =>
        {
            calls++;
            return Task.FromResult<object?[]?>(null);
        });

        await Assert.That(await state.FetchAsync()).IsNull();
        await Assert.That(await state.FetchAsync()).IsNull();
        await Assert.That(calls).IsEqualTo(2);
    }

    [Test]
    public async Task Partitions_Consume_Shared_Evaluated_Row_Once_Across_Enumerations()
    {
        var original = new object?[] { new object() };
        var calls = 0;
        var state = new EvaluatedDataRow(original, () =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult<object?[]?>([new object()]);
        });
        var raw = new StaticDataSourceAttribute(original) { EvaluatedRows = [state] };
        var grouped = new StaticDataSourceAttribute(original) { EvaluatedRows = [state] };

        var rawFactories = await ReadFactories(raw);
        var groupedFactories = await ReadFactories(grouped);
        var repeatedFactories = await ReadFactories(grouped);
        var rows = await Task.WhenAll(rawFactories[0](), groupedFactories[0](), repeatedFactories[0]());

        await Assert.That(rows.Count(row => ReferenceEquals(row, original))).IsEqualTo(1);
        await Assert.That(calls).IsEqualTo(2);
        await Assert.That(ReferenceEquals(rows[1]![0], rows[2]![0])).IsFalse();
    }

    [Test]
    public async Task Instance_Conversion_Preserves_Inferred_Source_Settings()
    {
        var source = new MethodDataSourceAttribute(typeof(GenericClassSourceRuntimeTests), "Rows");
        GenericClassRowPartition.ConfigureInferredSource(source, true, typeof(string));

        var converted = source.ToInstanceVariant();
        await Assert.That(converted.FilterClassRows).IsTrue();
        await Assert.That(converted.InferredClassTypeArguments).IsEquivalentTo(new[] { typeof(string) });
        await Assert.That(converted.SkipIfEmpty).IsFalse();

        // The converted external source must still discard an all-null inferred row.
        converted.Factory = _ => OneRow(() => Task.FromResult<object?[]?>([null]));
        await Assert.That((await ReadFactories(converted)).Count).IsEqualTo(0);
    }

    [Test]
    [Arguments(false, 1)]
    [Arguments(true, 0)]
    public async Task Inferred_Null_Row_Is_Retained_Only_For_Own_Class(bool external, int expectedCount)
    {
        var source = external
            ? new MethodDataSourceAttribute(typeof(GenericClassSourceRuntimeTests), "Rows")
            : new MethodDataSourceAttribute("Rows");
        source.Factory = _ => OneRow(() => Task.FromResult<object?[]?>([null]));
        GenericClassRowPartition.ConfigureInferredSource(source, true, typeof(string));

        var rows = await ReadFactories(source);
        await Assert.That(rows.Count).IsEqualTo(expectedCount);
        if (rows.Count > 0)
        {
            await Assert.That((await rows[0]())![0]).IsNull();
        }
    }

    [Test]
    public async Task Inferred_Filter_Reuses_First_Fetch_Then_Creates_Fresh_Objects()
    {
        var calls = 0;
        var source = new MethodDataSourceAttribute("Rows")
        {
            Factory = _ => OneRow(() =>
            {
                calls++;
                return Task.FromResult<object?[]?>([new object()]);
            })
        };
        GenericClassRowPartition.ConfigureInferredSource(source, true, typeof(object));

        var factories = await ReadFactories(source);
        await Assert.That(calls).IsEqualTo(1);
        var first = await factories[0]();
        await Assert.That(calls).IsEqualTo(1);
        var second = await factories[0]();
        await Assert.That(calls).IsEqualTo(2);
        await Assert.That(ReferenceEquals(first![0], second![0])).IsFalse();
    }

    [Test]
    [Arguments(false, 1)]
    [Arguments(true, 0)]
    public async Task Empty_Inferred_Source_Has_No_Explicit_Fallback(bool inferred, int expectedCount)
    {
        var source = new MethodDataSourceAttribute("Rows") { Factory = _ => EmptyRows() };
        GenericClassRowPartition.ConfigureInferredSource(source, inferred, typeof(string));

        var factories = await ReadFactories(source);
        await Assert.That(factories.Count).IsEqualTo(expectedCount);
        if (factories.Count > 0)
        {
            await Assert.That((await factories[0]())!.Length).IsEqualTo(0);
        }
    }

    [Test]
    public async Task Declared_Constructor_Mapping_Overrides_Leading_Runtime_Value()
    {
        var source = new ArgumentsAttribute(7, "constructor-value");
        GenericClassRowPartition.ConfigureInferredSource(source, false, typeof(string));
        var partition = GenericClassRowPartition.Create([typeof(string)], GenericClassRowFallback.None, [source], 0);
        var rows = await ReadFactories(partition[0]);
        await Assert.That(rows.Count).IsEqualTo(1);
        await Assert.That((await rows[0]())![1]).IsEqualTo("constructor-value");
    }

    [Test]
    [Arguments(false, 0)]
    [Arguments(true, 1)]
    public async Task Constraint_Violations_Report_Only_Actual_Source_Rows(bool populated, int expectedCount)
    {
        var source = new MethodDataSourceAttribute("Rows")
        {
            Factory = _ => populated ? OneRow(() => Task.FromResult<object?[]?>(["invalid"])) : EmptyRows(),
        };
        GenericClassRowPartition.ConfigureInferredSource(source, true, typeof(string));
        var entry = new GenericConstraintViolationEntry
        {
            MethodName = "Test", FilePath = "test.cs", LineNumber = 1,
            MethodMetadata = null!, Messages = ["constraint violated"],
            DataSources = [GenericConstraintViolationDataSource.Create("constraint violated", source)],
        };
        var metadata = entry.ToTestMetadata(typeof(ConstraintSubject<>), "session");
        var rows = await ReadFactories(metadata.DataSources.Single());
        await Assert.That(rows.Count).IsEqualTo(expectedCount);
        await Assert.That(metadata.DataSources.Single().SkipIfEmpty).IsFalse();
        if (populated)
        {
            await Assert.That(async () => { await rows[0](); }).Throws<Exception>();
        }
    }

    private static IMemberMetadata[] OptionalSecondParameter(Type firstType, TypeInfo first) =>
    [
        new ParameterMetadata(firstType) { Name = "first", TypeInfo = first, CachedIsOptional = false, CachedIsParams = false },
        new ParameterMetadata(typeof(object)) { Name = "second", TypeInfo = new GenericParameter(1, false), CachedIsOptional = true, CachedIsParams = false },
    ];

    private static async Task<List<object?[]?>> ReadPartition(Type[] arguments, GenericClassRowFallback fallback, IMemberMetadata[] parameters, object?[][] original)
    {
        var source = new MethodDataSourceAttribute("Rows") { Factory = _ => Rows() };
        var partition = GenericClassRowPartition.Create(arguments, fallback, [source], 0);
        var metadata = new DataGeneratorMetadata
        {
            TestBuilderContext = null!, MembersToGenerate = parameters, TestInformation = null,
            Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
            TestClassInstance = null, ClassInstanceArguments = null
        };
        var rows = new List<object?[]?>();
        await foreach (var factory in partition[0].GetDataRowsAsync(metadata))
        {
            rows.Add(await factory());
        }
        return rows;

        async IAsyncEnumerable<Func<Task<object?[]?>>> Rows()
        {
            foreach (var row in original)
            {
                yield return () => Task.FromResult<object?[]?>(row);
            }
            await Task.CompletedTask;
        }
    }

    [Test]
    public async Task Compile_Time_Row_Keeps_Rows_Inferring_Another_Instantiation_Off_This_One()
    {
        // CastHelper could convert 2 to "2", but reflection groups the row on C<int>, its own instantiation.
        IMemberMetadata[] parameters = [new ParameterMetadata(typeof(object)) { Name = "value", TypeInfo = new GenericParameter(0, false), CachedIsOptional = false, CachedIsParams = false }];
        object?[][] original = [[2], ["x"]];

        var onString = await ReadPartition([typeof(string)], GenericClassRowFallback.None, parameters, original);
        await Assert.That(onString.Count).IsEqualTo(1);
        await Assert.That(ReferenceEquals(onString[0], original[1])).IsTrue();

        var onInt = await ReadPartition([typeof(int)], GenericClassRowFallback.None, parameters, original);
        await Assert.That(onInt.Count).IsEqualTo(1);
        await Assert.That(ReferenceEquals(onInt[0], original[0])).IsTrue();
    }

    [Test]
    public async Task Compile_Time_Row_Retains_Rows_That_Infer_No_Instantiation()
    {
        var parameters = OptionalSecondParameter(typeof(object), new GenericParameter(0, false));
        object?[][] original = [[1, "a"], [1], [new object()]];

        var rows = await ReadPartition([typeof(int), typeof(string)], GenericClassRowFallback.None, parameters, original);

        await Assert.That(rows.Count).IsEqualTo(2);
        await Assert.That(ReferenceEquals(rows[0], original[0])).IsTrue();
        await Assert.That(ReferenceEquals(rows[1], original[1])).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Enum_Targets_Defer_Custom_Convertibles_And_Reject_Invalid_Scalars(bool generated)
    {
        var parameters = OptionalSecondParameter(typeof(RowEnum), generated ? new GenericParameter(0, false) : new ConcreteType(typeof(RowEnum)));
        Type[] arguments = [typeof(RowEnum), typeof(string)];

        // Throwing proves the partition leaves the conversion to the binder.
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new DeferredConvertible(throws: true)], parameters, arguments)).IsTrue();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([RowEnum.A], parameters, arguments)).IsTrue();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([1], parameters, arguments)).IsTrue();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow(["A"], parameters, arguments)).IsFalse();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([1.5m], parameters, arguments)).IsFalse();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new object()], parameters, arguments)).IsFalse();
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    public async Task Wrapped_Tuples_Stay_Whole_For_A_Tuple_Parameter(int shape)
    {
        // Concrete, closed through a type argument, and generated metadata that erases the type to object
        var (firstType, first, firstArgument) = shape switch
        {
            0 => (typeof(Tuple<int>), (TypeInfo)new ConcreteType(typeof(Tuple<int>)), typeof(int)),
            1 => (typeof(object), new GenericParameter(0, false), typeof(Tuple<int>)),
            _ => (typeof(object), new ConstructedGeneric(typeof(Tuple<>), [new GenericParameter(0, false)]), typeof(int)),
        };
        var parameters = OptionalSecondParameter(firstType, first);
        Type[] arguments = [firstArgument, typeof(string)];
        object?[] wrapped = [new TestDataRow<Tuple<int>>(Tuple.Create(1))];

        await Assert.That(GenericClassRowPartition.MatchesConstructorRow(wrapped, parameters, arguments)).IsTrue();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new TestDataRow<Tuple<string>>(Tuple.Create("a"))], parameters, arguments)).IsFalse();

        // A null row turns filtering on, which must not cost the tuple row.
        var rows = await ReadPartition(arguments, GenericClassRowFallback.AllRows, parameters, [wrapped, [null]]);
        await Assert.That(rows.Count).IsEqualTo(2);
    }

    [Test]
    public async Task Wrapped_Tuples_Stay_Whole_Beside_An_Omittable_Array_Tail()
    {
        // C((int, string) pair, int[] rest): the plain trailing array may be omitted, so the wrapped pair stays whole.
        IMemberMetadata[] parameters =
        [
            new ParameterMetadata(typeof((int, string))) { Name = "pair", TypeInfo = new ConcreteType(typeof((int, string))), CachedIsOptional = false, CachedIsParams = false },
            new ParameterMetadata(typeof(int[])) { Name = "rest", TypeInfo = new ConcreteType(typeof(int[])), CachedIsOptional = false, CachedIsParams = false },
        ];

        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new TestDataRow<(int, string)>((1, "a"))], parameters, [])).IsTrue();
    }

    public class BaseInput;

    public sealed class DerivedInput : BaseInput;

    public sealed class InputBox<TValue>
    {
        public static implicit operator InputBox<TValue>(BaseInput input) => new();
    }

    [Test]
    public async Task Target_Declared_Operators_Need_The_Exact_Input_Type()
    {
        // CastHelper's operator lookup requires the operator's input to be exactly the value's type, so only a BaseInput
        // reaches InputBox<T>'s operator; a DerivedInput would fail in the binder.
        IMemberMetadata[] parameters =
        [
            new ParameterMetadata(typeof(object)) { Name = "box", TypeInfo = new ConstructedGeneric(typeof(InputBox<>), [new GenericParameter(0, false)]), CachedIsOptional = false, CachedIsParams = false },
        ];

        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new BaseInput()], parameters, [typeof(int)])).IsTrue();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new DerivedInput()], parameters, [typeof(int)])).IsFalse();
    }

    [Test]
    public async Task Wrapped_Tuples_Spread_When_A_Later_Parameter_Is_Required()
    {
        IMemberMetadata[] parameters =
        [
            new ParameterMetadata(typeof(object)) { Name = "first", TypeInfo = new GenericParameter(0, false), CachedIsOptional = false, CachedIsParams = false },
            new ParameterMetadata(typeof(object)) { Name = "second", TypeInfo = new GenericParameter(1, false), CachedIsOptional = false, CachedIsParams = false },
        ];

        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new TestDataRow<Tuple<int, string>>(Tuple.Create(1, "a"))], parameters, [typeof(int), typeof(string)])).IsTrue();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new TestDataRow<Tuple<int, string>>(Tuple.Create(1, "a"))], parameters, [typeof(Tuple<int, string>), typeof(string)])).IsFalse();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Ordinary_Arrays_Follow_The_Binders_Element_Rule(bool generated)
    {
        var parameters = OptionalSecondParameter(typeof(object), generated ? new GenericParameter(0, false) : new ConcreteType(typeof(Guid[])));
        Type[] guids = [typeof(Guid[]), typeof(int)];

        // Convert.ChangeType cannot parse, so the Cast<T> parsing of trailing arrays does not apply.
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new[] { Guid.Empty.ToString() }], parameters, guids)).IsFalse();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([Guid.Empty.ToString()], parameters, guids)).IsFalse();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new object?[] { Guid.Empty.ToString() }], parameters, guids)).IsFalse();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new object?[] { Guid.Empty, null }], parameters, guids)).IsTrue();
        await Assert.That(TUnit.Core.Helpers.CastHelper.Cast<Guid[]>(new object?[] { Guid.Empty, null })!.Length).IsEqualTo(2);

        parameters = OptionalSecondParameter(typeof(object), generated ? new GenericParameter(0, false) : new ConcreteType(typeof(int[])));
        Type[] integers = [typeof(int[]), typeof(string)];
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new long[] { 1 }], parameters, integers)).IsTrue();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new object?[] { new DeferredConvertible(throws: true) }], parameters, integers)).IsTrue();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new long[] { long.MaxValue }], parameters, integers)).IsFalse();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new object?[] { new object() }], parameters, integers)).IsFalse();

        // The CLR assigns int[] to an int-backed enum array. Other element types need Enum.ToObject,
        // which only trailing arrays reach through Cast<T>.
        parameters = OptionalSecondParameter(typeof(object), generated ? new GenericParameter(0, false) : new ConcreteType(typeof(RowEnum[])));
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new int[] { 1 }], parameters, [typeof(RowEnum[]), typeof(string)])).IsTrue();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new long[] { 1 }], parameters, [typeof(RowEnum[]), typeof(string)])).IsFalse();
    }

    public sealed class InvariantArrayConstructor<T, U>
    {
        public InvariantArrayConstructor(List<T[]> first, U second = default!) { }
    }

    [Test]
    [Arguments(typeof(ArrayConstructor<,>), typeof(ArrayConstructor<RowEnum, string>))]
    [Arguments(typeof(NestedArrayConstructor<,>), typeof(NestedArrayConstructor<RowEnum, string>))]
    [Arguments(typeof(InvariantArrayConstructor<,>), typeof(InvariantArrayConstructor<RowEnum, string>))]
    public async Task Generated_Generic_Arrays_Follow_Clr_Enum_Array_Assignment(Type open, Type closed)
    {
        var shape = open == typeof(ArrayConstructor<,>) ? 0 : open == typeof(NestedArrayConstructor<,>) ? 1 : 2;
        TypeInfo array = new ArrayType(new GenericParameter(0, false));
        IMemberMetadata[] Generated(TypeInfo first) => ParameterMetadataFactory.ForConstructor(open, true,
            new ParameterMetadata(typeof(object)) { Name = "first", TypeInfo = first, CachedIsOptional = false },
            new ParameterMetadata(typeof(object)) { Name = "second", TypeInfo = new GenericParameter(1, false), CachedIsOptional = true });
        var generated = Generated(shape switch { 0 => array, 1 => new ArrayType(array), _ => new ConstructedGeneric(typeof(List<>), [array]) });
        var reflected = closed.GetConstructors()[0].GetParameters().Select(p => (IMemberMetadata)new ParameterMetadata(p.ParameterType)
        {
            Name = p.Name!, TypeInfo = new ConcreteType(p.ParameterType), ReflectionInfo = p
        }).ToArray();
        object enums = shape switch { 0 => new[] { RowEnum.A }, 1 => new[] { new[] { RowEnum.A } }, _ => new List<RowEnum[]>() };
        object integers = shape switch { 0 => new[] { 1 }, 1 => new[] { new[] { 1 } }, _ => new List<int[]>() };
        object longs = shape switch { 0 => new[] { 1L }, 1 => new[] { new[] { 1L } }, _ => new List<long[]>() };
        // The CLR assigns int[] to an int-backed enum array, but List<int[]> stays distinct from List<RowEnum[]>.
        var acceptsIntegers = shape != 2;
        Type[] arguments = [typeof(RowEnum), typeof(string)];

        await Assert.That(closed.GetConstructors()[0].GetParameters()[0].ParameterType.IsInstanceOfType(integers)).IsEqualTo(acceptsIntegers);
        foreach (var parameters in new IMemberMetadata[][] { generated, reflected })
        {
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow([enums], parameters, arguments)).IsTrue();
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow([integers], parameters, arguments)).IsEqualTo(acceptsIntegers);
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow([longs], parameters, arguments)).IsFalse();
        }
    }

    [Test]
    [Arguments(typeof(ArrayConstructor<,>), typeof(ArrayConstructor<uint, string>))]
    [Arguments(typeof(NestedArrayConstructor<,>), typeof(NestedArrayConstructor<uint, string>))]
    [Arguments(typeof(NestedGenericConstructor<,>), typeof(NestedGenericConstructor<uint, string>))]
    [Arguments(typeof(InvariantArrayConstructor<,>), typeof(InvariantArrayConstructor<uint, string>))]
    public async Task Generated_Generic_Arrays_Follow_Clr_Signed_Unsigned_Array_Assignment(Type open, Type closed)
    {
        var shape = open == typeof(ArrayConstructor<,>) ? 0
            : open == typeof(NestedArrayConstructor<,>) ? 1
            : open == typeof(NestedGenericConstructor<,>) ? 2 : 3;
        TypeInfo array = new ArrayType(new GenericParameter(0, false));
        var generated = ParameterMetadataFactory.ForConstructor(open, true,
            new ParameterMetadata(typeof(object))
            {
                Name = "first", CachedIsOptional = false, TypeInfo = shape switch
                {
                    0 => array,
                    1 => new ArrayType(array),
                    2 => new ConstructedGeneric(typeof(IEnumerable<>), [array]),
                    _ => new ConstructedGeneric(typeof(List<>), [array]),
                }
            },
            new ParameterMetadata(typeof(object)) { Name = "second", TypeInfo = new GenericParameter(1, false), CachedIsOptional = true });
        var reflected = closed.GetConstructors()[0].GetParameters().Select(p => (IMemberMetadata)new ParameterMetadata(p.ParameterType)
        {
            Name = p.Name!, TypeInfo = new ConcreteType(p.ParameterType), ReflectionInfo = p
        }).ToArray();
        object signed = shape switch { 0 => new[] { 1 }, 1 => new[] { new[] { 1 } }, _ => new List<int[]>() };
        // A long that fits converts element by element; one that does not fit must be rejected.
        object wider = shape switch { 0 => new[] { long.MaxValue }, 1 => new[] { new[] { long.MaxValue } }, _ => new List<long[]>() };
        // The CLR assigns int[] to uint[] (and IEnumerable<T> is covariant over it), but List<int[]> stays
        // distinct from List<uint[]>, and long[] never becomes uint[].
        var acceptsSigned = shape != 3;
        Type[] arguments = [typeof(uint), typeof(string)];

        await Assert.That(closed.GetConstructors()[0].GetParameters()[0].ParameterType.IsInstanceOfType(signed)).IsEqualTo(acceptsSigned);
        foreach (var parameters in new[] { generated, reflected })
        {
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow([signed], parameters, arguments)).IsEqualTo(acceptsSigned);
            await Assert.That(GenericClassRowPartition.MatchesConstructorRow([wider], parameters, arguments)).IsFalse();

            // A null row turns filtering on, which must not cost the compatible row.
            var rows = await ReadPartition(arguments, GenericClassRowFallback.AllRows, parameters, [[null], [signed]]);
            await Assert.That(rows.Count).IsEqualTo(acceptsSigned ? 2 : 1);
        }
    }

    [Test]
    public async Task Bool_And_Char_Arrays_Match_Only_Themselves()
    {
        await Assert.That(typeof(byte[]).IsInstanceOfType(new bool[1])).IsFalse();
        await Assert.That(typeof(ushort[]).IsInstanceOfType(new char[1])).IsFalse();
        await Assert.That(typeof(byte[]).IsInstanceOfType(new sbyte[1])).IsTrue();

        // Values that cannot convert element by element, so only CLR array assignment could accept them.
        var parameters = ParameterMetadataFactory.ForConstructor(typeof(NestedArrayConstructor<,>), true,
            new ParameterMetadata(typeof(object)) { Name = "first", TypeInfo = new ArrayType(new ArrayType(new GenericParameter(0, false))), CachedIsOptional = false },
            new ParameterMetadata(typeof(object)) { Name = "second", TypeInfo = new GenericParameter(1, false), CachedIsOptional = true });
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new[] { new bool[] { true } }], parameters, [typeof(byte), typeof(string)])).IsFalse();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new[] { new char[] { 'a' } }], parameters, [typeof(ushort), typeof(string)])).IsFalse();
        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new[] { new sbyte[] { -1 } }], parameters, [typeof(byte), typeof(string)])).IsTrue();
    }

    [Test]
    public async Task Trailing_Arrays_Keep_Their_Cast_Element_Rule()
    {
        IMemberMetadata[] parameters = [new ParameterMetadata(typeof(object)) { Name = "items", TypeInfo = new ConcreteType(typeof(Guid[])), CachedIsOptional = false, CachedIsParams = true }];

        await Assert.That(GenericClassRowPartition.MatchesConstructorRow([new[] { Guid.Empty.ToString() }], parameters, [])).IsTrue();
        await Assert.That(TUnit.Core.Helpers.CastHelper.ToTrailingArray<Guid>(new[] { Guid.Empty.ToString() })[0]).IsEqualTo(Guid.Empty);
    }

    private class ConstraintSubject<T> where T : struct;

    private static async IAsyncEnumerable<Func<Task<object?[]?>>> OneRow(Func<Task<object?[]?>> factory)
    {
        await Task.CompletedTask;
        yield return factory;
    }

    private static async IAsyncEnumerable<Func<Task<object?[]?>>> EmptyRows()
    {
        await Task.CompletedTask;
        yield break;
    }

    private static async Task<List<Func<Task<object?[]?>>>> ReadFactories(IDataSourceAttribute source)
    {
        var factories = new List<Func<Task<object?[]?>>>();
        await foreach (var factory in source.GetDataRowsAsync(new DataGeneratorMetadata
        {
            TestBuilderContext = null!, MembersToGenerate = [], TestInformation = null,
            Type = DataGeneratorType.ClassParameters, TestSessionId = string.Empty,
            TestClassInstance = null, ClassInstanceArguments = null
        }))
        {
            factories.Add(factory);
        }
        return factories;
    }
}
