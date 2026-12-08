# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-08** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 254.5 ns    | 4.36 ns   | 4.08 ns   | 1216 B    |
| Imposter        | 167.8 ns    | 3.23 ns   | 4.63 ns   | 848 B     |
| Mockolate       | 149.6 ns    | 2.94 ns   | 5.23 ns   | 848 B     |
| Moq             | 61,435.9 ns | 563.11 ns | 526.73 ns | 13573 B   |
| NSubstitute     | 2,660.9 ns  | 45.37 ns  | 44.56 ns  | 8008 B    |
| FakeItEasy      | 2,686.5 ns  | 30.39 ns  | 26.94 ns  | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error       | StdDev      | Allocated |
| --------------- | ----------- | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 322.6 ns    | 6.45 ns     | 12.27 ns    | 1400 B    |
| Imposter        | 185.7 ns    | 3.61 ns     | 3.38 ns     | 896 B     |
| Mockolate       | 194.1 ns    | 3.83 ns     | 5.73 ns     | 912 B     |
| Moq             | 64,211.4 ns | 1,184.09 ns | 1,049.67 ns | 13989 B   |
| NSubstitute     | 2,975.3 ns  | 56.28 ns    | 55.27 ns    | 8584 B    |
| FakeItEasy      | 3,325.0 ns  | 64.52 ns    | 88.32 ns    | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-08T02:23:40.724Z*
