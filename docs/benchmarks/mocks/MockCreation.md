# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-28** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 28.59 ns    | 0.260 ns  | 0.230 ns  | 216 B     |
| Imposter        | 76.73 ns    | 1.460 ns  | 2.047 ns  | 360 B     |
| Mockolate       | 16.46 ns    | 0.263 ns  | 0.233 ns  | 136 B     |
| Moq             | 997.04 ns   | 19.352 ns | 19.006 ns | 2040 B    |
| NSubstitute     | 1,577.20 ns | 30.878 ns | 47.154 ns | 4984 B    |
| FakeItEasy      | 1,235.73 ns | 21.228 ns | 19.856 ns | 2701 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 28.60 ns    | 0.567 ns  | 0.979 ns  | 216 B     |
| Imposter        | 116.12 ns   | 2.229 ns  | 2.385 ns  | 568 B     |
| Mockolate       | 16.73 ns    | 0.297 ns  | 0.278 ns  | 136 B     |
| Moq             | 990.85 ns   | 19.282 ns | 24.386 ns | 1904 B    |
| NSubstitute     | 1,567.11 ns | 31.219 ns | 30.661 ns | 4984 B    |
| FakeItEasy      | 1,202.18 ns | 23.310 ns | 19.465 ns | 2701 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-28T02:21:14.960Z*
