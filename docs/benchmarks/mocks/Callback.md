# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-27** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 319.4 ns    | 5.90 ns   | 5.52 ns   | 1216 B    |
| Imposter        | 240.5 ns    | 3.67 ns   | 3.44 ns   | 848 B     |
| Mockolate       | 199.8 ns    | 3.98 ns   | 4.89 ns   | 848 B     |
| Moq             | 34,381.6 ns | 535.51 ns | 500.91 ns | 13564 B   |
| NSubstitute     | 3,706.0 ns  | 26.92 ns  | 25.18 ns  | 8008 B    |
| FakeItEasy      | 3,083.8 ns  | 60.80 ns  | 98.17 ns  | 7542 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 417.6 ns    | 8.07 ns   | 7.93 ns   | 1400 B    |
| Imposter        | 233.8 ns    | 4.60 ns   | 5.82 ns   | 896 B     |
| Mockolate       | 220.6 ns    | 4.15 ns   | 4.61 ns   | 912 B     |
| Moq             | 38,445.4 ns | 434.10 ns | 406.06 ns | 13980 B   |
| NSubstitute     | 3,932.5 ns  | 75.73 ns  | 103.67 ns | 8584 B    |
| FakeItEasy      | 4,196.3 ns  | 53.71 ns  | 50.24 ns  | 9638 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-27T02:20:40.935Z*
