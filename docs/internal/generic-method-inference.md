# Generic class and method inference policy

`GenericMethodInferencePolicy` is compiled into the generator (including its Roslyn variants) and the reflection engine. Its ordered table controls declared-source precedence, row scope, and fallback to explicit method types. A separate shared predicate controls duplicate joining from literal-row status and whether the adapter joins inferred sources. The adapters still extract types using Roslyn symbols or reflection; they do not share representations of types or attributes. Each adapter still switches on source kind, so adding a source requires updating both extraction switches.

| Order | Source | Inferred instantiation runs | Duplicate type arguments | Constraint violation beside explicit types |
| --- | --- | --- | --- | --- |
| 1 | Literal `[Arguments]` | Its literal rows | Join the existing instantiation | Report the literal row |
| 2 | Typed data source | Its own source | First source wins; typed `[Arguments<T>]` rows join | Defer source to explicit types |
| 3 | Parameter attribute implementing `IInfersType<T>` | All method sources | First source wins | No declared-source fallback |
| 4 | `[MethodDataSource]` | Its own source | First source wins | Defer source to explicit types |
| 5 | `[GenerateGenericTest]` | All method sources | Earlier inferred instantiation wins | Report invalid explicit types |

Literal arguments and explicit types are boundary phases. The generator handles them outside the declared-source loop because it also pairs class and method arguments. Reflection handles explicit types after its inferred-source loop. The middle three phases in both modes traverse the shared table. Moving either boundary phase requires changing the class/method pairing algorithm as well.

Within a phase, sources retain declaration order. An ordinary typed source or method source inferring an existing instantiation is dropped when explicit method types exist. Without explicit method types, method sources join that instantiation instead; class-source pairing uses `GenericClassInferencePolicy`, described below. Empty or wrongly sized explicit types fail independently; declared sources still defer to them. Literal rows always join. Deferred sources are restored in declaration order when their explicit instantiation already exists.

Without `[GenerateGenericTest]`, reflection closes declared typed sources first and leaves other sources to value-based runtime inference. The generator performs compile-time inference. This policy does not erase that distinction or promise parity for sources whose runtime values have more specific types than their declarations.

The parity matrix in `GenericMethodInferencePolicyTests` executes the same fixtures in both test modes. It covers each source kind, duplicate literal rows, duplicate non-literal sources, inferred types beside explicit types, and constraint fallback. The fixtures assert their inferred types and values; the matrix checks row counts so accidentally running a dropped source is observable.

`GenericClassInferencePolicy` is also compiled into both adapters. It owns row fallback and membership, type-free literal row classification, and the completeness requirement for combined class/method types. Class rows include literal `[Arguments]`, typed data sources and `[MethodDataSource]`; adapters extract their types and keep source declaration order. Equal class types share an instantiation while retaining their constructor rows.

| Order | Class source | Ownership and scope |
| --- | --- | --- |
| 1 | Class rows (literal, typed or member source) | Matching rows supply constructor arguments; duplicate class types retain each row |
| 2 | Method `[Arguments]` on a non-generic method | Infer class types; rows inferring different class types run on their own instantiation |
| 3 | Method data source | Its declared types may infer class types; extraction stays in the adapter |
| 4 | Parameter inference | Supplies remaining class types without owning one literal row |
| 5 | Class `[GenerateGenericTest]` | Supplies explicit class types; an existing class-row instantiation owns matching types |

Class-source traversal and duplicate ownership remain adapter responsibilities: the table above documents their existing selection priority rather than a shared executable ordering. The generator extracts method data sources before parameter inference in its class-only phase; reflection evaluates runtime sources while closing class instantiations. Literal and explicit class phases remain boundary phases, as with method inference. Both adapters retain constructor rows when explicit class types duplicate an inferred class instantiation.

A literal constructor row is type-free when its bound data parameters contain no class type parameter (an empty row with no bound parameters is also type-free). It supplies constructor values to a class inferred from method rows. A null method row infers `object` only when neither class sources nor explicit class types supply a type. Row membership includes rows matching the instantiation and, where requested, uninferred rows. If no class row matches, literal class rows produce a missing-constructor-row failure; runtime sources fall back to all rows. A matching class row takes precedence over both fallbacks. Reflection discovery passes its already-selected runtime rows to unmatched method instantiations directly (`allClassRows?.ToArray() ?? typeFreeClassRows`); the generator uses `SelectRowFallback` to encode the corresponding runtime fallback in its metadata.

A generic method on a generic class needs a complete pair of class and method type arguments. Each concrete class establishes the outer scope; method sources within it follow the same shared method-source table above, including parameter inference, duplicate joining and constraint fallback. The generator collects those sources in table order; reflection resolves methods on each closed class. Type substitution and constraint extraction remain adapter responsibilities.

The common `GenericMethodInferencePolicyTests` matrix covers class literal/typed/member sources, repeated class types, method-derived class types, inferred and uninferred rows, type-free and empty constructor rows, explicit class and method types, missing constructor rows, and combined class/method source selection. `ClassAndMethodParameterInference` also checks that parameter inference beside duplicate explicit method types preserves the cross product of constructor and matrix rows.

Reflection separates type-free class rows when every class source is an argument row or another type-free source (#7358, #7390); beside a class source whose rows can supply the types, they stay grouped with it. Runtime-value inference can also discover types unavailable to the generator. The shared policy does not make those extraction capabilities identical.

## Class rows and row shape

Generic type unification and constructor selection are shared code, not mirrored adapters. `src/TUnit.Core.SourceGenerator/Helpers/Inference/` is compiled into the generator (all Roslyn variants), the analyzers and `TUnit.Core`. It sees types only through `ITypeModel<TType>`. The generator and analyzers use `RoslynTypeModel` (`ITypeSymbol`), and the engine and generated factories use `ReflectionTypeModel` (`System.Type`). Both adapters classify implicit conversions the same way: no user-defined or tuple conversions.

`GenericTypeUnifier` follows C# method type inference:

- A bare value, or a value bound to `T?`, gives a lower bound. A type argument of a constructed generic, or an array element, gives an exact bound.
- A type parameter takes its exact bound when it has one. All exact bounds must agree, and every lower bound must convert to that type.
- Otherwise a type parameter takes the lower bound every other lower bound converts to: `(T a, T b)` with `(1, 2L)` infers `long` in both modes, whatever the order. Loose `params T[]` values are lower bounds too. An explicitly supplied `T[]` fixes `T` exactly.
- Without such a type, the row does not unify.

`ConstructorRowInference` selects the constructor a class row binds to:

- The public constructor marked `[TestConstructor]` always wins. A row that does not fit it is reported.
- Otherwise it is the first public constructor, in declaration order, whose parameters suit the row's value count. Optional parameters may be omitted, and a trailing single-dimensional array or `params` collection collects loose trailing values.
- The values' types never change the choice, so the generator, reflection mode and both argument binders always pick the same constructor. Constructors with the same arity therefore resolve to the first declared, as before rows chose a constructor. Choosing among them by value type would need every mode to predict three different binders' conversions identically, and review of #7883 kept finding cases where they differed.
- The selected constructor alone infers the class type arguments from the values.

The same rule picks the constructor everywhere:

- **Reflection.** Discovery uses `ReflectionGenericTypeResolver.FindRowConstructor`, and instance creation uses `CreateInstanceFactory`.
- **Generated instance factories.** A class with several public constructors and no `[TestConstructor]` dispatches on `args.Length` in declaration order.
- **TUnit0001.** A class row is checked against each candidate constructor and is reported only when it fits none of them.
- A row no constructor takes fails with a message naming its value count, instead of losing values.

Declared rows (own-class `[MethodDataSource]` members and typed class sources) bind the same way, with two differences:

- A declared `object` element, or one naming the class's own type parameters, is unknown. It neither infers nor rules out a type.
- A tuple row fills a single tuple parameter whole. Otherwise it spreads one element per parameter.

An own-class member whose declared rows infer a complete class instantiation closes the class in both modes. Its rows are not re-partitioned on that instantiation. A member that joins an instantiation an `[Arguments]` row already closed stays partitioned at run time.

Class rows are unwrapped against the constructor's parameters, as method rows are against the method's. A tuple row therefore stays whole for a sole tuple constructor parameter, including one that generated metadata erases to `object` on an open generic class.

## Declared rows of member and typed sources

`DeclaredRowInference` (`src/TUnit.Core.SourceGenerator/Helpers/Inference/`) reads a data source member's declared row type the way the row reader does, and binds it through `ConstructorRowInference.Infer`. Each adapter resolves the member exactly as invocation does (the test class, a `typeof(Provider)` or `[MethodDataSource<Provider>]`, overloads chosen by `Arguments`; methods, properties and fields; `Task`/`ValueTask`, arrays, `IEnumerable` and `IAsyncEnumerable`; one `Func`, one `TestDataRow` and the `Func` inside it) and passes the result as a `DeclaredRow`. Both modes use it for:

- class type arguments from a method-level `[MethodDataSource]` on a non-generic test method of a generic class (#7224, #7597);
- the constructor an own-class class-level member binds to, and the class types it infers (#7333);
- generic method type arguments, for the rows the reader reshapes only: a reference array spread out of a `TestDataRow`, and a bare singleton tuple holding a `TestDataRow`. Other generic-method rows keep their existing rules (#7639).

Reading rules:

- A declared `object`, or a type naming the generic class's own type parameters, is unknown: it neither infers nor rules out a type.
- A tuple stays whole for a first tuple parameter that is the only one, or that the tuple fits; otherwise it spreads. A bare singleton tuple that the parameter cannot take passes the `TestDataRow` it holds, which is then unwrapped.
- A reference array inside a `TestDataRow` spreads into values of its element type whose number is known only at run time. For a method, the shortest reading that fills the required parameters comes first, and longer ones fill optional parameters and a trailing collection; loose values always bind to a trailing collection as elements. For a constructor, only the shortest reading counts: an own-class member's inferred types close the class for every row, so it may not infer through a value only some rows supply.

## Class sources beside method sources

- A class source that no public constructor parameter can take a class type from (`C<T>(int number)`) supplies only constructor values, like a type-free `[Arguments]` row, whatever its kind (#7358).
- A typed class source (`DataSourceGeneratorAttribute<string, int>`, declared or inherited) closes the class through the constructor its declared types bind to (#7543).
- When every class source that supplies class types declares them at compile time (a literal row, a typed source or an own-class member whose declared rows infer them), method member and typed sources join those instantiations and create none of their own. A class source whose rows only run time reveals is partitioned on every instantiation, so method sources still create theirs.
- An instantiation a typed or member method source inferred runs that source alone; a literal row's runs its rows with the sources that infer no class types; one inferred by an `IInfersType<T>` parameter attribute, or listed by `[GenerateGenericTest]`, runs every method source (#7390).
- An instantiation with class rows that no method row infers yields no test when every method source is a literal row inferring another instantiation; an explicit instantiation without class rows still runs every method row.
- A non-generic test whose parameters use a class type parameter and whose data sources are `[MethodDataSource]` members (optionally beside `[Arguments]` rows), whose rows leave the class types unknown with no class source or `[GenerateGenericTest]` to supply them, fails with `GenericClassInferencePolicy.UninferredClassTypesMessage` in both modes instead of disappearing. Each overload is reported on its own. An open template whose parameters do not use a class type parameter (`C<T>.Run(int value)` with a member source) still registers no test, and other source kinds keep their run-time resolution. Member rows whose declared types break the class's constraints are reported like literal rows (#7885).
- A type generated code in the test assembly cannot name (a private nested row type of a base class) closes no instantiation in either mode.
