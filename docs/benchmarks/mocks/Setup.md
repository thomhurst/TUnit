# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-10** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 240.3 ns     | 4.39 ns     | 4.11 ns     | 1264 B    |
| Imposter        | 306.3 ns     | 3.07 ns     | 2.87 ns     | 1360 B    |
| Mockolate       | 161.4 ns     | 1.38 ns     | 1.29 ns     | 608 B     |
| Moq             | 261,904.9 ns | 1,953.11 ns | 1,826.94 ns | 29328 B   |
| NSubstitute     | 6,386.3 ns   | 65.24 ns    | 61.02 ns    | 9184 B    |
| FakeItEasy      | 7,664.9 ns   | 121.37 ns   | 119.20 ns   | 10386 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 429.1 ns    | 4.46 ns   | 3.72 ns   | 2032 B    |
| Imposter        | 573.5 ns    | 11.39 ns  | 17.73 ns  | 2536 B    |
| Mockolate       | 283.7 ns    | 3.04 ns   | 2.38 ns   | 1032 B    |
| Moq             | 70,756.1 ns | 558.84 ns | 522.74 ns | 16271 B   |
| NSubstitute     | 12,135.0 ns | 108.10 ns | 90.26 ns  | 20818 B   |
| FakeItEasy      | 7,165.4 ns  | 100.60 ns | 89.18 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-10T02:24:46.224Z*
