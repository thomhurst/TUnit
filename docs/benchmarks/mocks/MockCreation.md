# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-10** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 21.91 ns    | 0.274 ns  | 0.256 ns  | 216 B     |
| Imposter        | 55.31 ns    | 0.619 ns  | 0.579 ns  | 360 B     |
| Mockolate       | 12.41 ns    | 0.186 ns  | 0.174 ns  | 136 B     |
| Moq             | 904.12 ns   | 16.754 ns | 15.672 ns | 2040 B    |
| NSubstitute     | 1,153.48 ns | 22.230 ns | 31.163 ns | 4984 B    |
| FakeItEasy      | 1,036.37 ns | 13.736 ns | 11.470 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 21.10 ns    | 0.313 ns  | 0.293 ns  | 216 B     |
| Imposter        | 84.02 ns    | 1.573 ns  | 1.872 ns  | 568 B     |
| Mockolate       | 12.52 ns    | 0.206 ns  | 0.192 ns  | 136 B     |
| Moq             | 876.36 ns   | 15.598 ns | 14.591 ns | 1904 B    |
| NSubstitute     | 1,183.67 ns | 22.285 ns | 37.233 ns | 4984 B    |
| FakeItEasy      | 1,093.48 ns | 21.828 ns | 42.056 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-10T02:24:46.224Z*
