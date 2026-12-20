# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-20** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 18.44 ns    | 0.342 ns  | 0.303 ns  | 216 B     |
| Imposter        | 47.83 ns    | 0.871 ns  | 1.037 ns  | 360 B     |
| Mockolate       | 11.12 ns    | 0.220 ns  | 0.551 ns  | 136 B     |
| Moq             | 806.59 ns   | 13.497 ns | 13.255 ns | 2040 B    |
| NSubstitute     | 1,167.07 ns | 12.140 ns | 11.355 ns | 4984 B    |
| FakeItEasy      | 981.61 ns   | 19.287 ns | 18.942 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 19.22 ns    | 0.335 ns  | 0.469 ns  | 216 B     |
| Imposter        | 80.84 ns    | 1.614 ns  | 1.585 ns  | 568 B     |
| Mockolate       | 11.43 ns    | 0.207 ns  | 0.284 ns  | 136 B     |
| Moq             | 782.45 ns   | 4.035 ns  | 3.369 ns  | 1904 B    |
| NSubstitute     | 1,163.82 ns | 16.304 ns | 14.453 ns | 4984 B    |
| FakeItEasy      | 985.56 ns   | 14.946 ns | 13.250 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-20T02:49:41.584Z*
