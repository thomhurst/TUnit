# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-15** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 27.13 ns    | 0.299 ns  | 0.280 ns  | 216 B     |
| Imposter        | 71.58 ns    | 0.749 ns  | 0.701 ns  | 360 B     |
| Mockolate       | 16.62 ns    | 0.171 ns  | 0.152 ns  | 136 B     |
| Moq             | 1,328.19 ns | 14.630 ns | 13.685 ns | 2040 B    |
| NSubstitute     | 1,787.69 ns | 13.931 ns | 13.031 ns | 4984 B    |
| FakeItEasy      | 1,440.46 ns | 9.811 ns  | 8.697 ns  | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 27.98 ns    | 0.252 ns  | 0.224 ns  | 216 B     |
| Imposter        | 110.70 ns   | 0.995 ns  | 0.930 ns  | 568 B     |
| Mockolate       | 16.55 ns    | 0.153 ns  | 0.128 ns  | 136 B     |
| Moq             | 1,307.68 ns | 13.693 ns | 12.809 ns | 1904 B    |
| NSubstitute     | 1,767.80 ns | 9.888 ns  | 9.249 ns  | 4984 B    |
| FakeItEasy      | 1,491.32 ns | 13.131 ns | 12.283 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-15T02:25:29.588Z*
