# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-11-30** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 326.8 ns    | 5.83 ns   | 5.46 ns   | 1216 B    |
| Imposter        | 215.3 ns    | 2.30 ns   | 1.92 ns   | 848 B     |
| Mockolate       | 182.5 ns    | 3.03 ns   | 5.53 ns   | 832 B     |
| Moq             | 71,696.8 ns | 242.52 ns | 214.99 ns | 13565 B   |
| NSubstitute     | 3,526.4 ns  | 67.86 ns  | 80.79 ns  | 8008 B    |
| FakeItEasy      | 3,114.2 ns  | 55.48 ns  | 51.89 ns  | 7542 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 421.5 ns    | 4.72 ns   | 4.41 ns   | 1400 B    |
| Imposter        | 247.5 ns    | 4.40 ns   | 4.11 ns   | 896 B     |
| Mockolate       | 213.8 ns    | 4.27 ns   | 5.24 ns   | 896 B     |
| Moq             | 76,306.9 ns | 263.54 ns | 246.51 ns | 13980 B   |
| NSubstitute     | 3,943.0 ns  | 46.22 ns  | 43.23 ns  | 8584 B    |
| FakeItEasy      | 3,755.2 ns  | 75.04 ns  | 77.06 ns  | 9638 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-11-30T02:22:51.412Z*
