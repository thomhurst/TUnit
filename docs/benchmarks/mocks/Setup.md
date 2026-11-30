# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-11-30** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 297.5 ns     | 5.88 ns   | 5.50 ns   | 1264 B    |
| Imposter        | 334.2 ns     | 2.24 ns   | 1.87 ns   | 1360 B    |
| Mockolate       | 190.8 ns     | 3.70 ns   | 3.46 ns   | 608 B     |
| Moq             | 223,294.1 ns | 695.09 ns | 650.18 ns | 29301 B   |
| NSubstitute     | 5,921.6 ns   | 22.90 ns  | 19.12 ns  | 9184 B    |
| FakeItEasy      | 5,645.5 ns   | 72.10 ns  | 63.92 ns  | 10381 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 508.9 ns    | 8.10 ns   | 7.58 ns   | 2032 B    |
| Imposter        | 595.5 ns    | 1.81 ns   | 1.69 ns   | 2536 B    |
| Mockolate       | 326.7 ns    | 1.32 ns   | 1.17 ns   | 1032 B    |
| Moq             | 56,006.8 ns | 577.67 ns | 540.36 ns | 16271 B   |
| NSubstitute     | 9,666.9 ns  | 71.44 ns  | 63.33 ns  | 20649 B   |
| FakeItEasy      | 5,764.7 ns  | 74.85 ns  | 70.02 ns  | 11744 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-11-30T02:22:51.412Z*
