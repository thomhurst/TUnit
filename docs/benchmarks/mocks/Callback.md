# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-18** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 399.9 ns     | 6.16 ns   | 5.76 ns   | 1216 B    |
| Imposter        | 263.5 ns     | 5.24 ns   | 6.44 ns   | 848 B     |
| Mockolate       | 239.3 ns     | 4.75 ns   | 6.81 ns   | 848 B     |
| Moq             | 122,171.7 ns | 766.76 ns | 717.23 ns | 13573 B   |
| NSubstitute     | 5,041.9 ns   | 52.60 ns  | 49.20 ns  | 8008 B    |
| FakeItEasy      | 5,025.2 ns   | 40.29 ns  | 37.68 ns  | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 502.0 ns     | 7.30 ns   | 6.47 ns   | 1400 B    |
| Imposter        | 283.2 ns     | 5.53 ns   | 5.17 ns   | 896 B     |
| Mockolate       | 277.4 ns     | 3.04 ns   | 2.85 ns   | 912 B     |
| Moq             | 127,090.3 ns | 967.24 ns | 904.76 ns | 13990 B   |
| NSubstitute     | 5,591.8 ns   | 52.09 ns  | 43.50 ns  | 8584 B    |
| FakeItEasy      | 5,874.5 ns   | 57.56 ns  | 48.06 ns  | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-18T02:21:10.858Z*
