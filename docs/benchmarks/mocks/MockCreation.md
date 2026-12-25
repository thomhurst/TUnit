# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-25** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 22.86 ns    | 0.273 ns  | 0.256 ns  | 216 B     |
| Imposter        | 63.45 ns    | 0.808 ns  | 0.717 ns  | 360 B     |
| Mockolate       | 14.09 ns    | 0.276 ns  | 0.258 ns  | 136 B     |
| Moq             | 958.73 ns   | 13.927 ns | 13.027 ns | 2040 B    |
| NSubstitute     | 1,421.82 ns | 22.281 ns | 20.842 ns | 4984 B    |
| FakeItEasy      | 1,255.15 ns | 24.774 ns | 23.173 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 23.41 ns    | 0.268 ns  | 0.251 ns  | 216 B     |
| Imposter        | 96.98 ns    | 1.012 ns  | 0.897 ns  | 568 B     |
| Mockolate       | 14.14 ns    | 0.178 ns  | 0.167 ns  | 136 B     |
| Moq             | 957.69 ns   | 15.033 ns | 13.327 ns | 1904 B    |
| NSubstitute     | 1,391.74 ns | 23.549 ns | 22.027 ns | 4984 B    |
| FakeItEasy      | 1,230.74 ns | 24.592 ns | 50.788 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-25T02:19:46.868Z*
