# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-13** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 22.97 ns    | 0.094 ns  | 0.088 ns  | 216 B     |
| Imposter        | 62.10 ns    | 0.358 ns  | 0.279 ns  | 360 B     |
| Mockolate       | 14.42 ns    | 0.115 ns  | 0.102 ns  | 136 B     |
| Moq             | 925.53 ns   | 5.582 ns  | 4.949 ns  | 2040 B    |
| NSubstitute     | 1,303.65 ns | 15.272 ns | 13.538 ns | 4984 B    |
| FakeItEasy      | 1,136.64 ns | 18.475 ns | 17.281 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 23.05 ns    | 0.107 ns  | 0.100 ns  | 216 B     |
| Imposter        | 106.23 ns   | 2.084 ns  | 2.140 ns  | 568 B     |
| Mockolate       | 14.23 ns    | 0.096 ns  | 0.089 ns  | 136 B     |
| Moq             | 905.51 ns   | 4.722 ns  | 3.943 ns  | 1904 B    |
| NSubstitute     | 1,314.57 ns | 13.445 ns | 12.576 ns | 4984 B    |
| FakeItEasy      | 1,160.81 ns | 16.215 ns | 15.167 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-13T02:24:24.628Z*
