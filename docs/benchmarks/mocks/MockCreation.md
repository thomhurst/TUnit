# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-19** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 22.80 ns    | 0.222 ns  | 0.197 ns  | 216 B     |
| Imposter        | 62.26 ns    | 0.524 ns  | 0.464 ns  | 360 B     |
| Mockolate       | 13.95 ns    | 0.205 ns  | 0.191 ns  | 136 B     |
| Moq             | 960.40 ns   | 13.304 ns | 12.445 ns | 2040 B    |
| NSubstitute     | 1,349.55 ns | 25.986 ns | 35.570 ns | 4984 B    |
| FakeItEasy      | 1,157.93 ns | 22.429 ns | 30.702 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 22.52 ns    | 0.188 ns  | 0.167 ns  | 216 B     |
| Imposter        | 95.25 ns    | 1.006 ns  | 0.941 ns  | 568 B     |
| Mockolate       | 13.99 ns    | 0.179 ns  | 0.167 ns  | 136 B     |
| Moq             | 938.78 ns   | 9.790 ns  | 8.678 ns  | 1904 B    |
| NSubstitute     | 1,326.79 ns | 26.382 ns | 36.984 ns | 4984 B    |
| FakeItEasy      | 1,127.21 ns | 22.088 ns | 27.934 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-19T02:23:47.089Z*
