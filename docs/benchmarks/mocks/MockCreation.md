# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-05** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 25.75 ns    | 0.388 ns  | 0.344 ns  | 216 B     |
| Imposter        | 70.54 ns    | 0.864 ns  | 0.766 ns  | 360 B     |
| Mockolate       | 14.86 ns    | 0.293 ns  | 0.301 ns  | 136 B     |
| Moq             | 1,222.35 ns | 18.603 ns | 17.401 ns | 2040 B    |
| NSubstitute     | 1,694.72 ns | 15.797 ns | 14.004 ns | 4984 B    |
| FakeItEasy      | 1,408.96 ns | 9.969 ns  | 8.325 ns  | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 26.46 ns    | 0.313 ns  | 0.277 ns  | 216 B     |
| Imposter        | 104.83 ns   | 1.468 ns  | 1.301 ns  | 568 B     |
| Mockolate       | 14.77 ns    | 0.295 ns  | 0.328 ns  | 136 B     |
| Moq             | 1,174.52 ns | 10.258 ns | 9.595 ns  | 1904 B    |
| NSubstitute     | 1,737.62 ns | 12.389 ns | 11.588 ns | 4984 B    |
| FakeItEasy      | 1,521.65 ns | 22.018 ns | 19.518 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-05T02:21:06.912Z*
