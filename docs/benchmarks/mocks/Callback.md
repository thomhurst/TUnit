# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-21** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 384.0 ns     | 4.01 ns   | 3.56 ns   | 1216 B    |
| Imposter        | 261.6 ns     | 2.95 ns   | 2.76 ns   | 848 B     |
| Mockolate       | 251.1 ns     | 2.93 ns   | 2.60 ns   | 848 B     |
| Moq             | 122,544.5 ns | 701.44 ns | 656.13 ns | 13519 B   |
| NSubstitute     | 4,999.0 ns   | 76.30 ns  | 71.37 ns  | 8008 B    |
| FakeItEasy      | 4,935.9 ns   | 53.55 ns  | 50.09 ns  | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 509.7 ns     | 9.10 ns   | 8.07 ns   | 1400 B    |
| Imposter        | 293.6 ns     | 3.95 ns   | 3.69 ns   | 896 B     |
| Mockolate       | 290.8 ns     | 3.26 ns   | 2.89 ns   | 912 B     |
| Moq             | 125,175.9 ns | 694.72 ns | 580.12 ns | 13982 B   |
| NSubstitute     | 5,508.6 ns   | 41.69 ns  | 39.00 ns  | 8584 B    |
| FakeItEasy      | 6,002.7 ns   | 61.18 ns  | 54.23 ns  | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-21T02:21:43.398Z*
