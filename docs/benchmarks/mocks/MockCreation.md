# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-07** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 33.99 ns    | 0.663 ns  | 1.230 ns  | 216 B     |
| Imposter        | 79.86 ns    | 0.586 ns  | 0.520 ns  | 360 B     |
| Mockolate       | 22.31 ns    | 0.276 ns  | 0.245 ns  | 136 B     |
| Moq             | 883.42 ns   | 17.658 ns | 25.324 ns | 2040 B    |
| NSubstitute     | 1,474.84 ns | 28.162 ns | 34.586 ns | 4984 B    |
| FakeItEasy      | 1,087.62 ns | 19.352 ns | 17.155 ns | 2701 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 33.28 ns    | 0.915 ns  | 2.697 ns  | 216 B     |
| Imposter        | 119.18 ns   | 2.293 ns  | 2.145 ns  | 568 B     |
| Mockolate       | 19.93 ns    | 0.385 ns  | 1.117 ns  | 136 B     |
| Moq             | 807.10 ns   | 6.916 ns  | 5.775 ns  | 1904 B    |
| NSubstitute     | 1,416.49 ns | 25.325 ns | 23.689 ns | 4984 B    |
| FakeItEasy      | 1,023.35 ns | 16.787 ns | 15.703 ns | 2701 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-07T02:22:06.601Z*
