# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-08** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 22.09 ns    | 0.193 ns  | 0.161 ns  | 216 B     |
| Imposter        | 60.00 ns    | 0.664 ns  | 0.621 ns  | 360 B     |
| Mockolate       | 13.63 ns    | 0.063 ns  | 0.059 ns  | 136 B     |
| Moq             | 950.50 ns   | 11.423 ns | 9.539 ns  | 2040 B    |
| NSubstitute     | 1,282.10 ns | 16.468 ns | 15.404 ns | 4984 B    |
| FakeItEasy      | 1,137.76 ns | 20.396 ns | 21.824 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 23.72 ns    | 0.234 ns  | 0.218 ns  | 216 B     |
| Imposter        | 91.41 ns    | 0.533 ns  | 0.498 ns  | 568 B     |
| Mockolate       | 13.30 ns    | 0.184 ns  | 0.172 ns  | 136 B     |
| Moq             | 933.90 ns   | 8.748 ns  | 8.183 ns  | 1904 B    |
| NSubstitute     | 1,335.96 ns | 8.067 ns  | 7.546 ns  | 4984 B    |
| FakeItEasy      | 1,202.60 ns | 18.941 ns | 17.718 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-08T02:23:40.724Z*
