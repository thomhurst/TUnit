# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-22** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 248.6 ns     | 3.08 ns     | 2.40 ns     | 1264 B    |
| Imposter        | 313.4 ns     | 3.73 ns     | 3.31 ns     | 1360 B    |
| Mockolate       | 179.8 ns     | 2.00 ns     | 1.87 ns     | 608 B     |
| Moq             | 259,749.0 ns | 1,144.60 ns | 1,014.66 ns | 29209 B   |
| NSubstitute     | 6,458.4 ns   | 40.50 ns    | 35.91 ns    | 9240 B    |
| FakeItEasy      | 7,578.1 ns   | 38.38 ns    | 34.02 ns    | 10386 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 444.0 ns    | 5.01 ns   | 4.44 ns   | 2032 B    |
| Imposter        | 570.7 ns    | 6.09 ns   | 5.09 ns   | 2536 B    |
| Mockolate       | 289.6 ns    | 4.89 ns   | 4.57 ns   | 1032 B    |
| Moq             | 72,007.2 ns | 497.39 ns | 465.26 ns | 16271 B   |
| NSubstitute     | 12,337.7 ns | 65.49 ns  | 61.26 ns  | 20652 B   |
| FakeItEasy      | 7,355.9 ns  | 53.09 ns  | 41.45 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-22T02:21:23.867Z*
