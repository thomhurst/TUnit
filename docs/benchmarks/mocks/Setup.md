# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-16** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 232.4 ns    | 2.69 ns   | 2.38 ns   | 1264 B    |
| Imposter        | 273.3 ns    | 3.93 ns   | 4.04 ns   | 1360 B    |
| Mockolate       | 147.4 ns    | 1.12 ns   | 1.05 ns   | 608 B     |
| Moq             | 78,102.5 ns | 429.46 ns | 380.71 ns | 29309 B   |
| NSubstitute     | 4,814.7 ns  | 31.35 ns  | 27.79 ns  | 9184 B    |
| FakeItEasy      | 4,774.8 ns  | 14.66 ns  | 12.24 ns  | 10461 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 437.9 ns    | 6.31 ns   | 5.90 ns   | 2032 B    |
| Imposter        | 588.4 ns    | 4.50 ns   | 4.21 ns   | 2536 B    |
| Mockolate       | 279.6 ns    | 2.53 ns   | 2.37 ns   | 1032 B    |
| Moq             | 25,337.3 ns | 261.51 ns | 244.62 ns | 16271 B   |
| NSubstitute     | 8,259.3 ns  | 72.77 ns  | 68.07 ns  | 20649 B   |
| FakeItEasy      | 4,761.9 ns  | 29.25 ns  | 27.36 ns  | 11632 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-16T02:20:13.572Z*
