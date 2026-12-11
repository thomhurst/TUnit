# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-11** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean        | Error       | StdDev    | Allocated |
| --------------- | ----------- | ----------- | --------- | --------- |
| **TUnit.Mocks** | 245.8 ns    | 2.59 ns     | 2.29 ns   | 1264 B    |
| Imposter        | 296.6 ns    | 4.28 ns     | 4.01 ns   | 1360 B    |
| Mockolate       | 167.2 ns    | 2.90 ns     | 2.57 ns   | 608 B     |
| Moq             | 92,584.2 ns | 1,044.72 ns | 977.23 ns | 29189 B   |
| NSubstitute     | 5,322.8 ns  | 56.91 ns    | 53.24 ns  | 9184 B    |
| FakeItEasy      | 5,016.3 ns  | 93.08 ns    | 87.06 ns  | 10381 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 432.0 ns    | 5.05 ns   | 4.72 ns   | 2032 B    |
| Imposter        | 532.8 ns    | 5.62 ns   | 5.26 ns   | 2536 B    |
| Mockolate       | 284.0 ns    | 3.59 ns   | 3.18 ns   | 1032 B    |
| Moq             | 28,897.9 ns | 296.10 ns | 276.97 ns | 16271 B   |
| NSubstitute     | 8,532.9 ns  | 165.15 ns | 154.48 ns | 20617 B   |
| FakeItEasy      | 4,910.8 ns  | 87.16 ns  | 81.53 ns  | 11632 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-11T02:22:39.513Z*
