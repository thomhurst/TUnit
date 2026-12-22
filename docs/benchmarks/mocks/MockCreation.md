# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-22** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 31.79 ns    | 0.633 ns  | 0.650 ns  | 216 B     |
| Imposter        | 83.67 ns    | 0.934 ns  | 0.874 ns  | 360 B     |
| Mockolate       | 18.86 ns    | 0.387 ns  | 1.140 ns  | 136 B     |
| Moq             | 1,317.17 ns | 16.760 ns | 15.678 ns | 2040 B    |
| NSubstitute     | 1,896.89 ns | 26.425 ns | 24.718 ns | 4984 B    |
| FakeItEasy      | 1,575.98 ns | 21.275 ns | 19.900 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 30.23 ns    | 0.604 ns  | 1.313 ns  | 216 B     |
| Imposter        | 126.32 ns   | 2.493 ns  | 2.449 ns  | 568 B     |
| Mockolate       | 19.09 ns    | 0.381 ns  | 0.860 ns  | 136 B     |
| Moq             | 1,280.65 ns | 8.442 ns  | 7.484 ns  | 1904 B    |
| NSubstitute     | 1,833.98 ns | 35.606 ns | 38.098 ns | 4984 B    |
| FakeItEasy      | 1,593.47 ns | 28.549 ns | 26.705 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-22T02:21:23.867Z*
