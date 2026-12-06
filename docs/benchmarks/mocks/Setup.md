# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-06** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 213.3 ns     | 2.39 ns     | 2.24 ns     | 1264 B    |
| Imposter        | 270.2 ns     | 2.90 ns     | 2.72 ns     | 1360 B    |
| Mockolate       | 139.9 ns     | 0.97 ns     | 0.86 ns     | 608 B     |
| Moq             | 274,151.6 ns | 5,087.46 ns | 5,858.72 ns | 29209 B   |
| NSubstitute     | 4,869.7 ns   | 31.25 ns    | 27.70 ns    | 9240 B    |
| FakeItEasy      | 5,809.2 ns   | 80.34 ns    | 75.15 ns    | 10386 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 394.1 ns    | 7.47 ns   | 6.99 ns   | 2032 B    |
| Imposter        | 536.0 ns    | 9.90 ns   | 9.72 ns   | 2536 B    |
| Mockolate       | 242.1 ns    | 3.14 ns   | 2.62 ns   | 1032 B    |
| Moq             | 68,068.8 ns | 657.80 ns | 583.12 ns | 16353 B   |
| NSubstitute     | 9,488.9 ns  | 122.32 ns | 114.42 ns | 20651 B   |
| FakeItEasy      | 5,719.9 ns  | 27.10 ns  | 25.35 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-06T02:21:14.180Z*
