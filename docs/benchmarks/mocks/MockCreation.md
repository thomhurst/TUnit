# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-23** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 29.85 ns    | 0.387 ns  | 0.362 ns  | 216 B     |
| Imposter        | 77.16 ns    | 0.567 ns  | 0.502 ns  | 360 B     |
| Mockolate       | 18.56 ns    | 0.145 ns  | 0.128 ns  | 136 B     |
| Moq             | 1,062.84 ns | 19.223 ns | 17.981 ns | 2040 B    |
| NSubstitute     | 1,639.27 ns | 22.754 ns | 21.285 ns | 4984 B    |
| FakeItEasy      | 1,228.33 ns | 17.818 ns | 15.795 ns | 2701 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 30.08 ns    | 0.492 ns  | 0.460 ns  | 216 B     |
| Imposter        | 121.98 ns   | 1.435 ns  | 1.342 ns  | 568 B     |
| Mockolate       | 18.17 ns    | 0.176 ns  | 0.147 ns  | 136 B     |
| Moq             | 1,048.33 ns | 12.549 ns | 11.124 ns | 1904 B    |
| NSubstitute     | 1,660.27 ns | 30.550 ns | 28.576 ns | 4984 B    |
| FakeItEasy      | 1,196.31 ns | 23.070 ns | 21.580 ns | 2701 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-23T02:21:15.608Z*
