# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-04** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 22.02 ns    | 0.058 ns  | 0.048 ns  | 216 B     |
| Imposter        | 58.99 ns    | 0.238 ns  | 0.211 ns  | 360 B     |
| Mockolate       | 12.47 ns    | 0.153 ns  | 0.128 ns  | 136 B     |
| Moq             | 977.04 ns   | 15.674 ns | 14.662 ns | 2040 B    |
| NSubstitute     | 1,331.42 ns | 9.754 ns  | 8.647 ns  | 4984 B    |
| FakeItEasy      | 1,158.40 ns | 22.311 ns | 21.912 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 21.65 ns    | 0.148 ns  | 0.132 ns  | 216 B     |
| Imposter        | 92.03 ns    | 0.548 ns  | 0.512 ns  | 568 B     |
| Mockolate       | 12.28 ns    | 0.094 ns  | 0.084 ns  | 136 B     |
| Moq             | 929.95 ns   | 16.669 ns | 15.592 ns | 1904 B    |
| NSubstitute     | 1,257.40 ns | 17.006 ns | 15.075 ns | 4984 B    |
| FakeItEasy      | 1,140.37 ns | 22.433 ns | 29.947 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-04T02:23:58.320Z*
