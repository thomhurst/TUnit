# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-12** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 441.9 ns    | 1.58 ns   | 1.40 ns   | 1216 B    |
| Imposter        | 313.2 ns    | 1.13 ns   | 1.06 ns   | 848 B     |
| Mockolate       | 268.3 ns    | 1.66 ns   | 1.47 ns   | 848 B     |
| Moq             | 47,527.3 ns | 660.19 ns | 585.24 ns | 13564 B   |
| NSubstitute     | 4,726.2 ns  | 42.77 ns  | 40.01 ns  | 8008 B    |
| FakeItEasy      | 4,113.2 ns  | 16.58 ns  | 15.51 ns  | 7542 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 572.9 ns    | 1.46 ns   | 1.22 ns   | 1400 B    |
| Imposter        | 339.7 ns    | 1.28 ns   | 1.20 ns   | 896 B     |
| Mockolate       | 304.0 ns    | 1.44 ns   | 1.35 ns   | 912 B     |
| Moq             | 50,555.5 ns | 349.99 ns | 327.38 ns | 13980 B   |
| NSubstitute     | 5,397.5 ns  | 37.28 ns  | 33.05 ns  | 8584 B    |
| FakeItEasy      | 5,251.6 ns  | 27.82 ns  | 24.66 ns  | 9638 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-12T02:21:56.578Z*
