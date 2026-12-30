# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-30** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 384.6 ns    | 3.64 ns   | 3.41 ns   | 1216 B    |
| Imposter        | 259.5 ns    | 0.99 ns   | 0.93 ns   | 848 B     |
| Mockolate       | 246.8 ns    | 3.16 ns   | 2.96 ns   | 848 B     |
| Moq             | 79,202.8 ns | 642.36 ns | 600.86 ns | 13573 B   |
| NSubstitute     | 4,383.3 ns  | 45.32 ns  | 40.18 ns  | 8008 B    |
| FakeItEasy      | 4,663.8 ns  | 43.89 ns  | 36.65 ns  | 7537 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 522.2 ns    | 3.99 ns   | 3.73 ns   | 1400 B    |
| Imposter        | 291.4 ns    | 1.70 ns   | 1.51 ns   | 896 B     |
| Mockolate       | 291.1 ns    | 3.47 ns   | 3.25 ns   | 912 B     |
| Moq             | 86,306.4 ns | 733.00 ns | 612.09 ns | 13989 B   |
| NSubstitute     | 5,439.9 ns  | 41.22 ns  | 38.56 ns  | 8584 B    |
| FakeItEasy      | 5,542.5 ns  | 39.04 ns  | 36.52 ns  | 9631 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-30T02:19:23.348Z*
