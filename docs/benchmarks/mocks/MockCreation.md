# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-29** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 28.25 ns    | 0.489 ns  | 0.433 ns  | 216 B     |
| Imposter        | 72.39 ns    | 0.610 ns  | 0.570 ns  | 360 B     |
| Mockolate       | 16.82 ns    | 0.283 ns  | 0.265 ns  | 136 B     |
| Moq             | 1,258.32 ns | 15.432 ns | 14.435 ns | 2040 B    |
| NSubstitute     | 1,760.63 ns | 33.636 ns | 29.817 ns | 4984 B    |
| FakeItEasy      | 1,514.27 ns | 18.382 ns | 17.194 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 28.15 ns    | 0.536 ns  | 0.476 ns  | 216 B     |
| Imposter        | 111.32 ns   | 1.090 ns  | 0.911 ns  | 568 B     |
| Mockolate       | 16.29 ns    | 0.203 ns  | 0.180 ns  | 136 B     |
| Moq             | 1,194.13 ns | 14.504 ns | 12.111 ns | 1904 B    |
| NSubstitute     | 1,732.40 ns | 14.913 ns | 13.220 ns | 4984 B    |
| FakeItEasy      | 1,470.89 ns | 8.694 ns  | 8.133 ns  | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-29T02:26:01.462Z*
