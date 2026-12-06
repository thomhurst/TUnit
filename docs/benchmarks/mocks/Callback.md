# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-06** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 272.3 ns     | 2.10 ns   | 1.97 ns   | 1216 B    |
| Imposter        | 195.4 ns     | 0.77 ns   | 0.68 ns   | 848 B     |
| Mockolate       | 183.7 ns     | 1.88 ns   | 1.76 ns   | 848 B     |
| Moq             | 116,551.9 ns | 568.46 ns | 503.92 ns | 13685 B   |
| NSubstitute     | 3,377.1 ns   | 49.18 ns  | 41.07 ns  | 8008 B    |
| FakeItEasy      | 3,414.6 ns   | 12.68 ns  | 11.24 ns  | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 441.1 ns     | 1.62 ns   | 1.52 ns   | 1400 B    |
| Imposter        | 217.9 ns     | 3.03 ns   | 2.83 ns   | 896 B     |
| Mockolate       | 229.8 ns     | 0.96 ns   | 0.85 ns   | 912 B     |
| Moq             | 123,609.4 ns | 628.65 ns | 588.04 ns | 13987 B   |
| NSubstitute     | 3,723.9 ns   | 14.60 ns  | 12.94 ns  | 8584 B    |
| FakeItEasy      | 4,198.0 ns   | 33.38 ns  | 29.59 ns  | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-06T02:21:14.180Z*
