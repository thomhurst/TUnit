# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-04** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error       | StdDev      | Allocated |
| --------------- | ----------- | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 211.5 ns    | 4.18 ns     | 4.11 ns     | 1216 B    |
| Imposter        | 151.2 ns    | 2.92 ns     | 3.00 ns     | 848 B     |
| Mockolate       | 123.7 ns    | 1.40 ns     | 1.17 ns     | 832 B     |
| Moq             | 59,825.4 ns | 1,171.53 ns | 1,150.60 ns | 13577 B   |
| NSubstitute     | 2,610.9 ns  | 51.21 ns    | 78.20 ns    | 8008 B    |
| FakeItEasy      | 2,694.6 ns  | 52.73 ns    | 51.79 ns    | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error       | StdDev      | Allocated |
| --------------- | ----------- | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 321.4 ns    | 4.76 ns     | 4.46 ns     | 1400 B    |
| Imposter        | 183.4 ns    | 2.82 ns     | 2.63 ns     | 896 B     |
| Mockolate       | 166.0 ns    | 3.05 ns     | 2.54 ns     | 896 B     |
| Moq             | 62,773.9 ns | 1,193.81 ns | 1,116.69 ns | 13993 B   |
| NSubstitute     | 2,579.4 ns  | 46.71 ns    | 59.08 ns    | 8584 B    |
| FakeItEasy      | 2,881.0 ns  | 40.09 ns    | 35.54 ns    | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-04T02:23:58.320Z*
