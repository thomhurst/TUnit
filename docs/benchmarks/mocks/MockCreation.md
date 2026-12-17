# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-17** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean      | Error     | StdDev    | Allocated |
| --------------- | --------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 17.80 ns  | 0.355 ns  | 0.462 ns  | 216 B     |
| Imposter        | 46.90 ns  | 0.723 ns  | 0.677 ns  | 360 B     |
| Mockolate       | 10.37 ns  | 0.133 ns  | 0.118 ns  | 136 B     |
| Moq             | 732.27 ns | 14.158 ns | 20.305 ns | 2040 B    |
| NSubstitute     | 969.57 ns | 16.526 ns | 15.458 ns | 4984 B    |
| FakeItEasy      | 906.32 ns | 17.839 ns | 25.008 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 17.44 ns    | 0.344 ns  | 0.338 ns  | 216 B     |
| Imposter        | 71.91 ns    | 0.753 ns  | 0.629 ns  | 568 B     |
| Mockolate       | 10.09 ns    | 0.192 ns  | 0.206 ns  | 136 B     |
| Moq             | 733.75 ns   | 14.295 ns | 23.083 ns | 1904 B    |
| NSubstitute     | 1,047.32 ns | 20.599 ns | 38.182 ns | 4984 B    |
| FakeItEasy      | 932.70 ns   | 16.999 ns | 16.695 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-17T02:19:17.479Z*
