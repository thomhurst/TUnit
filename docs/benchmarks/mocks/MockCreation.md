# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-26** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 30.38 ns    | 0.600 ns  | 0.561 ns  | 216 B     |
| Imposter        | 77.36 ns    | 1.371 ns  | 1.215 ns  | 360 B     |
| Mockolate       | 18.63 ns    | 0.370 ns  | 0.455 ns  | 136 B     |
| Moq             | 1,239.50 ns | 24.691 ns | 39.163 ns | 2040 B    |
| NSubstitute     | 1,774.37 ns | 20.733 ns | 19.394 ns | 4984 B    |
| FakeItEasy      | 1,529.59 ns | 11.424 ns | 10.686 ns | 2715 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 34.20 ns    | 0.638 ns  | 0.565 ns  | 216 B     |
| Imposter        | 123.33 ns   | 1.545 ns  | 1.445 ns  | 568 B     |
| Mockolate       | 19.00 ns    | 0.356 ns  | 0.365 ns  | 136 B     |
| Moq             | 1,202.59 ns | 10.055 ns | 9.405 ns  | 1904 B    |
| NSubstitute     | 1,771.08 ns | 14.111 ns | 13.200 ns | 4984 B    |
| FakeItEasy      | 1,538.12 ns | 7.414 ns  | 6.573 ns  | 2715 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-26T02:20:13.965Z*
