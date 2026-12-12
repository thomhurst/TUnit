# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-12** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 28.14 ns    | 0.491 ns  | 0.410 ns  | 216 B     |
| Imposter        | 76.85 ns    | 1.481 ns  | 1.763 ns  | 360 B     |
| Mockolate       | 17.37 ns    | 0.194 ns  | 0.152 ns  | 136 B     |
| Moq             | 1,251.94 ns | 16.667 ns | 15.590 ns | 2040 B    |
| NSubstitute     | 1,838.94 ns | 15.231 ns | 14.247 ns | 4984 B    |
| FakeItEasy      | 1,595.86 ns | 14.291 ns | 13.368 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 28.78 ns    | 0.466 ns  | 0.389 ns  | 216 B     |
| Imposter        | 121.78 ns   | 2.320 ns  | 2.278 ns  | 568 B     |
| Mockolate       | 17.77 ns    | 0.333 ns  | 0.295 ns  | 136 B     |
| Moq             | 1,278.53 ns | 7.989 ns  | 7.082 ns  | 1904 B    |
| NSubstitute     | 1,782.11 ns | 12.455 ns | 11.651 ns | 4984 B    |
| FakeItEasy      | 1,539.11 ns | 17.292 ns | 15.329 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-12T02:21:56.578Z*
