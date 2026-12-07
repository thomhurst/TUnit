# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-07** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 230.8 ns    | 2.88 ns   | 2.55 ns   | 1216 B    |
| Imposter        | 167.6 ns    | 2.93 ns   | 3.91 ns   | 848 B     |
| Mockolate       | 140.6 ns    | 2.78 ns   | 2.60 ns   | 848 B     |
| Moq             | 62,665.3 ns | 679.15 ns | 602.05 ns | 13573 B   |
| NSubstitute     | 2,617.9 ns  | 49.92 ns  | 61.31 ns  | 8008 B    |
| FakeItEasy      | 2,563.5 ns  | 48.56 ns  | 47.70 ns  | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error       | StdDev    | Allocated |
| --------------- | ----------- | ----------- | --------- | --------- |
| **TUnit.Mocks** | 321.0 ns    | 5.98 ns     | 5.59 ns   | 1400 B    |
| Imposter        | 188.1 ns    | 3.65 ns     | 3.42 ns   | 896 B     |
| Mockolate       | 172.7 ns    | 3.32 ns     | 4.20 ns   | 912 B     |
| Moq             | 65,822.2 ns | 1,006.10 ns | 891.88 ns | 13989 B   |
| NSubstitute     | 2,960.4 ns  | 59.16 ns    | 111.12 ns | 8584 B    |
| FakeItEasy      | 3,419.5 ns  | 66.86 ns    | 95.89 ns  | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-07T02:22:06.601Z*
