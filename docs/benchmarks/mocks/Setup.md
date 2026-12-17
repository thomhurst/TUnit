# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-17** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 275.0 ns     | 4.85 ns     | 4.53 ns     | 1264 B    |
| Imposter        | 342.6 ns     | 2.49 ns     | 2.33 ns     | 1360 B    |
| Mockolate       | 185.0 ns     | 2.95 ns     | 2.76 ns     | 608 B     |
| Moq             | 268,127.1 ns | 2,317.24 ns | 2,167.55 ns | 29328 B   |
| NSubstitute     | 6,272.9 ns   | 56.38 ns    | 52.74 ns    | 9184 B    |
| FakeItEasy      | 7,873.7 ns   | 99.84 ns    | 93.39 ns    | 10386 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 443.7 ns    | 8.42 ns   | 9.36 ns   | 2032 B    |
| Imposter        | 615.1 ns    | 12.24 ns  | 11.45 ns  | 2536 B    |
| Mockolate       | 304.6 ns    | 4.31 ns   | 3.82 ns   | 1032 B    |
| Moq             | 74,074.3 ns | 476.10 ns | 445.34 ns | 16271 B   |
| NSubstitute     | 13,009.5 ns | 51.37 ns  | 48.06 ns  | 20652 B   |
| FakeItEasy      | 7,839.0 ns  | 71.47 ns  | 63.35 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-17T02:19:17.479Z*
