# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-11-29** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 26.60 ns    | 0.460 ns  | 0.473 ns  | 216 B     |
| Imposter        | 69.97 ns    | 0.831 ns  | 0.777 ns  | 360 B     |
| Mockolate       | 15.12 ns    | 0.289 ns  | 0.321 ns  | 136 B     |
| Moq             | 1,252.92 ns | 15.515 ns | 14.512 ns | 2040 B    |
| NSubstitute     | 1,785.97 ns | 21.888 ns | 20.474 ns | 4984 B    |
| FakeItEasy      | 1,553.93 ns | 12.515 ns | 11.706 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 27.00 ns    | 0.503 ns  | 0.470 ns  | 216 B     |
| Imposter        | 107.40 ns   | 1.075 ns  | 0.953 ns  | 568 B     |
| Mockolate       | 15.17 ns    | 0.291 ns  | 0.258 ns  | 136 B     |
| Moq             | 1,283.00 ns | 9.885 ns  | 9.246 ns  | 1904 B    |
| NSubstitute     | 1,796.13 ns | 17.458 ns | 15.476 ns | 4984 B    |
| FakeItEasy      | 1,501.78 ns | 14.317 ns | 13.392 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-11-29T02:20:26.215Z*
