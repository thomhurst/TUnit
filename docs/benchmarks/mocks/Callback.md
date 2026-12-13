# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-13** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 436.6 ns    | 8.57 ns   | 9.53 ns   | 1216 B    |
| Imposter        | 291.0 ns    | 4.37 ns   | 4.09 ns   | 848 B     |
| Mockolate       | 281.5 ns    | 5.11 ns   | 4.53 ns   | 848 B     |
| Moq             | 81,489.1 ns | 763.34 ns | 714.03 ns | 13573 B   |
| NSubstitute     | 4,702.4 ns  | 23.10 ns  | 20.47 ns  | 8008 B    |
| FakeItEasy      | 4,851.3 ns  | 23.26 ns  | 21.76 ns  | 7537 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 584.2 ns    | 3.50 ns   | 3.27 ns   | 1400 B    |
| Imposter        | 327.8 ns    | 2.23 ns   | 1.74 ns   | 896 B     |
| Mockolate       | 329.8 ns    | 1.53 ns   | 1.28 ns   | 912 B     |
| Moq             | 87,786.0 ns | 934.41 ns | 874.05 ns | 13989 B   |
| NSubstitute     | 5,356.0 ns  | 28.35 ns  | 25.13 ns  | 8584 B    |
| FakeItEasy      | 6,188.8 ns  | 41.95 ns  | 39.24 ns  | 9631 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-13T02:24:24.628Z*
