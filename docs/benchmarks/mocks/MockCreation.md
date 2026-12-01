# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-01** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 22.32 ns    | 0.051 ns  | 0.045 ns  | 216 B     |
| Imposter        | 60.16 ns    | 0.542 ns  | 0.507 ns  | 360 B     |
| Mockolate       | 12.48 ns    | 0.053 ns  | 0.049 ns  | 136 B     |
| Moq             | 980.20 ns   | 10.220 ns | 9.060 ns  | 2040 B    |
| NSubstitute     | 1,322.23 ns | 20.512 ns | 19.187 ns | 4984 B    |
| FakeItEasy      | 1,172.25 ns | 13.766 ns | 12.203 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 21.90 ns    | 0.107 ns  | 0.095 ns  | 216 B     |
| Imposter        | 92.72 ns    | 0.475 ns  | 0.445 ns  | 568 B     |
| Mockolate       | 12.30 ns    | 0.049 ns  | 0.046 ns  | 136 B     |
| Moq             | 932.89 ns   | 11.020 ns | 9.202 ns  | 1904 B    |
| NSubstitute     | 1,335.60 ns | 18.614 ns | 17.412 ns | 4984 B    |
| FakeItEasy      | 1,160.21 ns | 12.002 ns | 9.371 ns  | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-01T02:25:53.443Z*
