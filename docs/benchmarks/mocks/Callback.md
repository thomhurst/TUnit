# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-28** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 352.4 ns    | 0.96 ns   | 0.90 ns   | 1216 B    |
| Imposter        | 264.6 ns    | 2.43 ns   | 2.15 ns   | 848 B     |
| Mockolate       | 224.8 ns    | 1.24 ns   | 1.10 ns   | 848 B     |
| Moq             | 68,492.2 ns | 520.59 ns | 486.96 ns | 13573 B   |
| NSubstitute     | 4,391.1 ns  | 17.59 ns  | 14.69 ns  | 8008 B    |
| FakeItEasy      | 4,473.8 ns  | 27.00 ns  | 23.93 ns  | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 478.2 ns    | 2.21 ns   | 1.85 ns   | 1400 B    |
| Imposter        | 293.4 ns    | 2.28 ns   | 2.13 ns   | 896 B     |
| Mockolate       | 269.3 ns    | 2.08 ns   | 1.95 ns   | 912 B     |
| Moq             | 77,769.9 ns | 755.02 ns | 630.48 ns | 13990 B   |
| NSubstitute     | 4,919.1 ns  | 21.39 ns  | 18.96 ns  | 8584 B    |
| FakeItEasy      | 5,538.8 ns  | 42.87 ns  | 40.10 ns  | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-28T02:21:14.960Z*
