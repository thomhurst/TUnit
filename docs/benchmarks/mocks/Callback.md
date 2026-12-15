# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-15** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 320.1 ns    | 6.27 ns   | 8.79 ns   | 1216 B    |
| Imposter        | 230.0 ns    | 3.98 ns   | 3.72 ns   | 848 B     |
| Mockolate       | 196.5 ns    | 3.00 ns   | 2.81 ns   | 848 B     |
| Moq             | 35,158.8 ns | 374.94 ns | 350.72 ns | 13684 B   |
| NSubstitute     | 3,641.0 ns  | 15.20 ns  | 14.22 ns  | 8008 B    |
| FakeItEasy      | 3,274.3 ns  | 32.74 ns  | 30.63 ns  | 7542 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 413.1 ns    | 8.15 ns   | 12.92 ns  | 1400 B    |
| Imposter        | 250.4 ns    | 5.00 ns   | 6.50 ns   | 896 B     |
| Mockolate       | 221.4 ns    | 1.94 ns   | 1.72 ns   | 912 B     |
| Moq             | 37,205.8 ns | 315.82 ns | 295.42 ns | 13980 B   |
| NSubstitute     | 4,020.2 ns  | 51.10 ns  | 42.67 ns  | 8584 B    |
| FakeItEasy      | 4,168.8 ns  | 81.18 ns  | 86.87 ns  | 9638 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-15T02:25:29.588Z*
