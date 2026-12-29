# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-29** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 301.5 ns    | 5.74 ns   | 5.64 ns   | 1216 B    |
| Imposter        | 218.1 ns    | 2.49 ns   | 2.33 ns   | 848 B     |
| Mockolate       | 193.5 ns    | 3.28 ns   | 3.06 ns   | 848 B     |
| Moq             | 58,404.3 ns | 876.31 ns | 819.70 ns | 13577 B   |
| NSubstitute     | 3,717.0 ns  | 46.28 ns  | 43.29 ns  | 8008 B    |
| FakeItEasy      | 3,842.1 ns  | 40.48 ns  | 37.86 ns  | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 398.4 ns    | 6.83 ns   | 6.06 ns   | 1400 B    |
| Imposter        | 237.2 ns    | 2.34 ns   | 2.08 ns   | 896 B     |
| Mockolate       | 252.3 ns    | 3.93 ns   | 3.48 ns   | 912 B     |
| Moq             | 64,385.1 ns | 812.41 ns | 720.18 ns | 13990 B   |
| NSubstitute     | 4,061.0 ns  | 51.89 ns  | 46.00 ns  | 8584 B    |
| FakeItEasy      | 4,624.0 ns  | 91.17 ns  | 93.63 ns  | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-29T02:26:01.462Z*
