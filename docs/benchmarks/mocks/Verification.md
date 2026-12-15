# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-15** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock verification workflows, including creation, setup and invocation where applicable:

| Library         | Mean         | Error      | StdDev       | Allocated |
| --------------- | ------------ | ---------- | ------------ | --------- |
| **TUnit.Mocks** | 290.68 ns    | 4.744 ns   | 4.206 ns     | 1512 B    |
| Imposter        | 187.67 ns    | 3.563 ns   | 3.333 ns     | 1096 B    |
| Mockolate       | 122.48 ns    | 2.413 ns   | 4.097 ns     | 728 B     |
| Moq             | 49,487.95 ns | 982.188 ns | 1,892.344 ns | 24328 B   |
| NSubstitute     | 3,943.04 ns  | 77.531 ns  | 95.215 ns    | 10024 B   |
| FakeItEasy      | 3,912.61 ns  | 69.300 ns  | 61.432 ns    | 10506 B   |

<!-- -->

***

### Never[​](#never "Direct link to Never")

| Library         | Mean         | Error      | StdDev     | Allocated |
| --------------- | ------------ | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 36.48 ns     | 0.691 ns   | 0.740 ns   | 360 B     |
| Imposter        | 94.56 ns     | 1.771 ns   | 3.239 ns   | 616 B     |
| Mockolate       | 48.73 ns     | 0.968 ns   | 1.036 ns   | 384 B     |
| Moq             | 13,598.34 ns | 315.602 ns | 930.561 ns | 6920 B    |
| NSubstitute     | 1,954.11 ns  | 20.525 ns  | 19.199 ns  | 7056 B    |
| FakeItEasy      | 1,741.37 ns  | 24.632 ns  | 20.569 ns  | 5105 B    |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean         | Error        | StdDev       | Allocated |
| --------------- | ------------ | ------------ | ------------ | --------- |
| **TUnit.Mocks** | 501.20 ns    | 5.943 ns     | 5.268 ns     | 2528 B    |
| Imposter        | 361.63 ns    | 4.838 ns     | 4.289 ns     | 2288 B    |
| Mockolate       | 248.72 ns    | 4.667 ns     | 4.137 ns     | 1376 B    |
| Moq             | 70,877.90 ns | 1,413.891 ns | 2,585.380 ns | 35008 B   |
| NSubstitute     | 6,619.40 ns  | 99.153 ns    | 92.748 ns    | 16633 B   |
| FakeItEasy      | 6,513.40 ns  | 123.784 ns   | 109.731 ns   | 18703 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-15T02:25:29.588Z*
