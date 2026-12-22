# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-22** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 372.9 ns     | 2.47 ns   | 2.19 ns   | 1216 B    |
| Imposter        | 245.9 ns     | 2.11 ns   | 1.97 ns   | 848 B     |
| Mockolate       | 237.7 ns     | 3.25 ns   | 3.04 ns   | 848 B     |
| Moq             | 121,929.9 ns | 479.73 ns | 425.27 ns | 13573 B   |
| NSubstitute     | 4,661.4 ns   | 25.81 ns  | 24.14 ns  | 8008 B    |
| FakeItEasy      | 4,740.5 ns   | 83.64 ns  | 78.24 ns  | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 481.3 ns     | 6.24 ns   | 5.84 ns   | 1400 B    |
| Imposter        | 275.9 ns     | 3.03 ns   | 2.37 ns   | 896 B     |
| Mockolate       | 266.8 ns     | 2.58 ns   | 2.41 ns   | 912 B     |
| Moq             | 128,976.5 ns | 940.44 ns | 879.69 ns | 13990 B   |
| NSubstitute     | 5,357.1 ns   | 39.54 ns  | 36.99 ns  | 8584 B    |
| FakeItEasy      | 5,934.0 ns   | 46.58 ns  | 43.57 ns  | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-22T02:21:23.867Z*
