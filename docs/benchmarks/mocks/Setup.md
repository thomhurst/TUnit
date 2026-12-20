# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-20** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 241.2 ns     | 3.42 ns     | 3.03 ns     | 1264 B    |
| Imposter        | 308.2 ns     | 2.90 ns     | 2.71 ns     | 1360 B    |
| Mockolate       | 170.5 ns     | 1.56 ns     | 1.30 ns     | 608 B     |
| Moq             | 258,379.0 ns | 1,721.40 ns | 1,610.20 ns | 29209 B   |
| NSubstitute     | 6,124.3 ns   | 36.74 ns    | 34.37 ns    | 9184 B    |
| FakeItEasy      | 7,350.5 ns   | 53.88 ns    | 47.76 ns    | 10386 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 470.9 ns    | 2.03 ns   | 1.80 ns   | 2032 B    |
| Imposter        | 566.8 ns    | 6.12 ns   | 5.43 ns   | 2536 B    |
| Mockolate       | 277.5 ns    | 1.74 ns   | 1.63 ns   | 1032 B    |
| Moq             | 69,383.9 ns | 367.38 ns | 343.65 ns | 16271 B   |
| NSubstitute     | 11,999.5 ns | 77.13 ns  | 72.15 ns  | 20652 B   |
| FakeItEasy      | 7,254.3 ns  | 76.09 ns  | 71.18 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-20T02:49:41.584Z*
