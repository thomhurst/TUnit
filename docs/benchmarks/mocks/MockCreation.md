# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-21** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 38.84 ns    | 0.556 ns  | 0.493 ns  | 216 B     |
| Imposter        | 88.39 ns    | 0.369 ns  | 0.327 ns  | 360 B     |
| Mockolate       | 24.48 ns    | 0.205 ns  | 0.191 ns  | 136 B     |
| Moq             | 943.41 ns   | 11.568 ns | 10.255 ns | 2040 B    |
| NSubstitute     | 1,636.19 ns | 16.274 ns | 15.223 ns | 4984 B    |
| FakeItEasy      | 1,189.00 ns | 16.813 ns | 15.727 ns | 2701 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 40.70 ns    | 0.630 ns  | 0.589 ns  | 216 B     |
| Imposter        | 140.54 ns   | 0.750 ns  | 0.702 ns  | 568 B     |
| Mockolate       | 25.25 ns    | 0.157 ns  | 0.139 ns  | 136 B     |
| Moq             | 914.43 ns   | 2.755 ns  | 2.577 ns  | 1904 B    |
| NSubstitute     | 1,645.49 ns | 7.111 ns  | 5.938 ns  | 4984 B    |
| FakeItEasy      | 1,218.18 ns | 21.465 ns | 20.079 ns | 2701 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-21T02:21:43.398Z*
