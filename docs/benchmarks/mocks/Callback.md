# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-14** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 372.3 ns     | 2.33 ns   | 2.18 ns   | 1216 B    |
| Imposter        | 256.6 ns     | 3.95 ns   | 3.70 ns   | 848 B     |
| Mockolate       | 235.4 ns     | 2.10 ns   | 1.97 ns   | 848 B     |
| Moq             | 121,689.8 ns | 813.36 ns | 760.82 ns | 13573 B   |
| NSubstitute     | 4,744.0 ns   | 58.13 ns  | 51.53 ns  | 8008 B    |
| FakeItEasy      | 4,779.1 ns   | 33.79 ns  | 29.96 ns  | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 486.0 ns     | 3.14 ns     | 2.45 ns     | 1400 B    |
| Imposter        | 271.5 ns     | 3.09 ns     | 2.74 ns     | 896 B     |
| Mockolate       | 279.3 ns     | 1.84 ns     | 1.63 ns     | 912 B     |
| Moq             | 127,532.5 ns | 1,253.03 ns | 1,172.09 ns | 13982 B   |
| NSubstitute     | 5,648.8 ns   | 49.05 ns    | 45.88 ns    | 8584 B    |
| FakeItEasy      | 6,067.2 ns   | 47.00 ns    | 41.66 ns    | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-14T02:24:27.783Z*
