# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-24** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 25.98 ns    | 0.509 ns  | 0.917 ns  | 216 B     |
| Imposter        | 67.08 ns    | 1.315 ns  | 2.685 ns  | 360 B     |
| Mockolate       | 16.47 ns    | 0.329 ns  | 0.482 ns  | 136 B     |
| Moq             | 861.03 ns   | 6.461 ns  | 6.043 ns  | 2040 B    |
| NSubstitute     | 1,420.58 ns | 22.797 ns | 21.325 ns | 4984 B    |
| FakeItEasy      | 1,010.45 ns | 19.931 ns | 36.944 ns | 2701 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 24.61 ns    | 0.482 ns  | 0.495 ns  | 216 B     |
| Imposter        | 92.42 ns    | 0.986 ns  | 0.824 ns  | 568 B     |
| Mockolate       | 14.34 ns    | 0.175 ns  | 0.163 ns  | 136 B     |
| Moq             | 778.64 ns   | 13.175 ns | 11.680 ns | 1904 B    |
| NSubstitute     | 1,406.65 ns | 28.075 ns | 72.971 ns | 4984 B    |
| FakeItEasy      | 1,038.31 ns | 18.659 ns | 17.454 ns | 2701 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-24T02:20:00.069Z*
