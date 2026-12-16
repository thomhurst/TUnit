# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-16** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 26.62 ns    | 0.415 ns  | 0.389 ns  | 216 B     |
| Imposter        | 64.64 ns    | 1.271 ns  | 1.305 ns  | 360 B     |
| Mockolate       | 16.87 ns    | 0.334 ns  | 0.371 ns  | 136 B     |
| Moq             | 836.37 ns   | 5.934 ns  | 5.551 ns  | 2040 B    |
| NSubstitute     | 1,352.69 ns | 20.781 ns | 19.439 ns | 4984 B    |
| FakeItEasy      | 1,010.78 ns | 19.503 ns | 18.243 ns | 2701 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 27.37 ns    | 0.531 ns  | 0.590 ns  | 216 B     |
| Imposter        | 108.79 ns   | 2.147 ns  | 4.033 ns  | 568 B     |
| Mockolate       | 16.06 ns    | 0.319 ns  | 0.392 ns  | 136 B     |
| Moq             | 818.01 ns   | 8.832 ns  | 8.262 ns  | 1904 B    |
| NSubstitute     | 1,342.74 ns | 21.355 ns | 19.975 ns | 4984 B    |
| FakeItEasy      | 973.08 ns   | 15.990 ns | 14.957 ns | 2701 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-16T02:20:13.572Z*
