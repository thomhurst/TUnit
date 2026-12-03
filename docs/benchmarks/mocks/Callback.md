# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-03** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 376.0 ns     | 6.80 ns     | 6.36 ns     | 1216 B    |
| Imposter        | 259.8 ns     | 5.03 ns     | 4.94 ns     | 848 B     |
| Mockolate       | 239.1 ns     | 2.54 ns     | 2.38 ns     | 832 B     |
| Moq             | 208,421.9 ns | 1,361.80 ns | 1,273.83 ns | 13519 B   |
| NSubstitute     | 4,937.3 ns   | 95.58 ns    | 106.24 ns   | 8008 B    |
| FakeItEasy      | 5,042.6 ns   | 49.16 ns    | 45.98 ns    | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 549.7 ns     | 5.68 ns     | 5.31 ns     | 1400 B    |
| Imposter        | 280.7 ns     | 4.00 ns     | 3.74 ns     | 896 B     |
| Mockolate       | 281.1 ns     | 5.50 ns     | 6.55 ns     | 896 B     |
| Moq             | 213,468.6 ns | 1,440.92 ns | 1,347.84 ns | 13990 B   |
| NSubstitute     | 5,701.4 ns   | 71.03 ns    | 59.31 ns    | 8584 B    |
| FakeItEasy      | 5,889.4 ns   | 113.11 ns   | 116.16 ns   | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-03T02:26:00.215Z*
