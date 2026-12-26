# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-26** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 207.7 ns    | 1.11 ns   | 0.93 ns   | 1216 B    |
| Imposter        | 152.6 ns    | 0.98 ns   | 0.91 ns   | 848 B     |
| Mockolate       | 124.8 ns    | 0.60 ns   | 0.50 ns   | 848 B     |
| Moq             | 22,987.1 ns | 255.03 ns | 226.08 ns | 13576 B   |
| NSubstitute     | 2,267.7 ns  | 22.71 ns  | 21.24 ns  | 8008 B    |
| FakeItEasy      | 2,263.7 ns  | 8.40 ns   | 7.86 ns   | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 275.5 ns    | 1.31 ns   | 1.22 ns   | 1400 B    |
| Imposter        | 173.7 ns    | 1.14 ns   | 1.01 ns   | 896 B     |
| Mockolate       | 148.7 ns    | 0.99 ns   | 0.92 ns   | 912 B     |
| Moq             | 25,109.2 ns | 351.63 ns | 328.92 ns | 14106 B   |
| NSubstitute     | 2,516.6 ns  | 8.58 ns   | 7.60 ns   | 8584 B    |
| FakeItEasy      | 2,822.4 ns  | 18.08 ns  | 16.91 ns  | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-26T02:20:13.965Z*
