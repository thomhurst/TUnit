# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-11** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 21.38 ns    | 0.205 ns  | 0.182 ns  | 216 B     |
| Imposter        | 58.60 ns    | 0.400 ns  | 0.374 ns  | 360 B     |
| Mockolate       | 12.98 ns    | 0.218 ns  | 0.204 ns  | 136 B     |
| Moq             | 930.37 ns   | 10.647 ns | 9.959 ns  | 2040 B    |
| NSubstitute     | 1,232.38 ns | 24.290 ns | 23.856 ns | 4984 B    |
| FakeItEasy      | 1,059.51 ns | 20.952 ns | 27.244 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 22.26 ns    | 0.379 ns  | 0.355 ns  | 216 B     |
| Imposter        | 88.13 ns    | 1.733 ns  | 1.996 ns  | 568 B     |
| Mockolate       | 13.08 ns    | 0.258 ns  | 0.515 ns  | 136 B     |
| Moq             | 886.95 ns   | 12.270 ns | 11.478 ns | 1904 B    |
| NSubstitute     | 1,306.52 ns | 18.502 ns | 17.307 ns | 4984 B    |
| FakeItEasy      | 1,129.31 ns | 15.877 ns | 14.851 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-11T02:22:39.513Z*
