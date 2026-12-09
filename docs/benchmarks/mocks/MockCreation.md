# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-09** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 27.39 ns    | 0.291 ns  | 0.258 ns  | 216 B     |
| Imposter        | 72.59 ns    | 0.950 ns  | 0.889 ns  | 360 B     |
| Mockolate       | 16.96 ns    | 0.203 ns  | 0.180 ns  | 136 B     |
| Moq             | 1,229.55 ns | 21.166 ns | 19.799 ns | 2040 B    |
| NSubstitute     | 1,794.00 ns | 18.948 ns | 17.724 ns | 4984 B    |
| FakeItEasy      | 1,569.96 ns | 13.627 ns | 12.747 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 27.46 ns    | 0.304 ns  | 0.284 ns  | 216 B     |
| Imposter        | 111.57 ns   | 0.948 ns  | 0.791 ns  | 568 B     |
| Mockolate       | 16.71 ns    | 0.214 ns  | 0.190 ns  | 136 B     |
| Moq             | 1,190.01 ns | 5.489 ns  | 4.866 ns  | 1904 B    |
| NSubstitute     | 1,697.38 ns | 22.486 ns | 21.034 ns | 4984 B    |
| FakeItEasy      | 1,532.92 ns | 15.287 ns | 12.765 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-09T02:28:32.293Z*
