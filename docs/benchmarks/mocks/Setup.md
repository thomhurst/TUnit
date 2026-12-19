# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-19** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 224.0 ns     | 2.40 ns     | 2.25 ns     | 1264 B    |
| Imposter        | 272.2 ns     | 2.10 ns     | 1.75 ns     | 1360 B    |
| Mockolate       | 139.3 ns     | 1.43 ns     | 1.27 ns     | 608 B     |
| Moq             | 115,315.9 ns | 1,696.80 ns | 1,587.19 ns | 29448 B   |
| NSubstitute     | 4,774.2 ns   | 56.24 ns    | 49.85 ns    | 9184 B    |
| FakeItEasy      | 5,687.7 ns   | 50.46 ns    | 47.20 ns    | 10386 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 398.8 ns    | 7.45 ns   | 6.97 ns   | 2032 B    |
| Imposter        | 509.3 ns    | 5.47 ns   | 4.85 ns   | 2536 B    |
| Mockolate       | 236.1 ns    | 1.60 ns   | 1.42 ns   | 1032 B    |
| Moq             | 35,083.3 ns | 330.21 ns | 308.88 ns | 16273 B   |
| NSubstitute     | 9,442.1 ns  | 75.12 ns  | 58.65 ns  | 20652 B   |
| FakeItEasy      | 5,556.5 ns  | 23.19 ns  | 19.36 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-19T02:23:47.089Z*
