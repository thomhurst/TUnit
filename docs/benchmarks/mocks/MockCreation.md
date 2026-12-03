# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-03** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 28.94 ns    | 0.224 ns  | 0.210 ns  | 216 B     |
| Imposter        | 77.85 ns    | 0.577 ns  | 0.540 ns  | 360 B     |
| Mockolate       | 15.73 ns    | 0.301 ns  | 0.309 ns  | 136 B     |
| Moq             | 1,237.24 ns | 17.017 ns | 15.918 ns | 2040 B    |
| NSubstitute     | 1,693.77 ns | 33.308 ns | 60.906 ns | 4984 B    |
| FakeItEasy      | 1,605.67 ns | 26.217 ns | 24.524 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 28.30 ns    | 0.436 ns  | 0.408 ns  | 216 B     |
| Imposter        | 135.95 ns   | 1.182 ns  | 1.106 ns  | 568 B     |
| Mockolate       | 17.58 ns    | 0.176 ns  | 0.165 ns  | 136 B     |
| Moq             | 1,202.29 ns | 19.894 ns | 18.609 ns | 1904 B    |
| NSubstitute     | 1,747.61 ns | 32.742 ns | 30.627 ns | 4984 B    |
| FakeItEasy      | 1,581.05 ns | 23.192 ns | 20.559 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-03T02:26:00.215Z*
