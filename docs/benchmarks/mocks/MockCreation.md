# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2027-01-01** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 38.98 ns    | 0.749 ns  | 0.920 ns  | 216 B     |
| Imposter        | 95.13 ns    | 0.796 ns  | 0.744 ns  | 360 B     |
| Mockolate       | 21.15 ns    | 0.419 ns  | 1.012 ns  | 136 B     |
| Moq             | 1,072.31 ns | 20.847 ns | 19.500 ns | 2040 B    |
| NSubstitute     | 1,818.32 ns | 34.672 ns | 32.432 ns | 4984 B    |
| FakeItEasy      | 1,298.77 ns | 18.401 ns | 17.212 ns | 2701 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 32.99 ns    | 0.647 ns  | 0.818 ns  | 216 B     |
| Imposter        | 132.54 ns   | 2.645 ns  | 6.489 ns  | 568 B     |
| Mockolate       | 19.16 ns    | 0.333 ns  | 0.600 ns  | 136 B     |
| Moq             | 1,066.55 ns | 11.241 ns | 10.515 ns | 1904 B    |
| NSubstitute     | 1,782.76 ns | 34.763 ns | 40.034 ns | 4984 B    |
| FakeItEasy      | 1,306.74 ns | 18.283 ns | 17.102 ns | 2701 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2027-01-01T02:20:00.380Z*
