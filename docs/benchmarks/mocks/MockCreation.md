# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-30** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error    | StdDev   | Allocated |
| --------------- | ----------- | -------- | -------- | --------- |
| **TUnit.Mocks** | 22.54 ns    | 0.347 ns | 0.324 ns | 216 B     |
| Imposter        | 69.44 ns    | 0.393 ns | 0.348 ns | 360 B     |
| Mockolate       | 13.56 ns    | 0.033 ns | 0.026 ns | 136 B     |
| Moq             | 946.34 ns   | 6.408 ns | 5.994 ns | 2040 B    |
| NSubstitute     | 1,272.22 ns | 8.902 ns | 7.891 ns | 4984 B    |
| FakeItEasy      | 1,125.28 ns | 8.409 ns | 7.866 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 22.28 ns    | 0.081 ns  | 0.072 ns  | 216 B     |
| Imposter        | 104.45 ns   | 1.986 ns  | 2.040 ns  | 568 B     |
| Mockolate       | 13.83 ns    | 0.108 ns  | 0.096 ns  | 136 B     |
| Moq             | 922.52 ns   | 3.340 ns  | 2.961 ns  | 1904 B    |
| NSubstitute     | 1,311.92 ns | 15.406 ns | 14.411 ns | 4984 B    |
| FakeItEasy      | 1,108.80 ns | 5.842 ns  | 4.561 ns  | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-30T02:19:23.348Z*
