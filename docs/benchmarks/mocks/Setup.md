# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-26** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error      | StdDev     | Allocated |
| --------------- | ------------ | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 151.38 ns    | 0.775 ns   | 0.725 ns   | 1264 B    |
| Imposter        | 189.01 ns    | 2.850 ns   | 2.526 ns   | 1360 B    |
| Mockolate       | 99.95 ns     | 0.521 ns   | 0.462 ns   | 608 B     |
| Moq             | 51,787.42 ns | 864.375 ns | 766.246 ns | 29344 B   |
| NSubstitute     | 3,028.68 ns  | 21.142 ns  | 17.655 ns  | 9184 B    |
| FakeItEasy      | 3,503.18 ns  | 12.123 ns  | 11.340 ns  | 10466 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean         | Error      | StdDev     | Allocated |
| --------------- | ------------ | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 264.99 ns    | 1.617 ns   | 1.350 ns   | 2032 B    |
| Imposter        | 341.76 ns    | 1.743 ns   | 1.361 ns   | 2536 B    |
| Mockolate       | 178.15 ns    | 1.767 ns   | 1.566 ns   | 1032 B    |
| Moq             | 13,841.77 ns | 179.178 ns | 158.836 ns | 16384 B   |
| NSubstitute     | 5,753.00 ns  | 19.500 ns  | 16.284 ns  | 20652 B   |
| FakeItEasy      | 3,481.62 ns  | 10.762 ns  | 10.067 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-26T02:20:13.965Z*
