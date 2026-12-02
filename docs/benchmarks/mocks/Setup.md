# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-02** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 333.4 ns     | 2.21 ns     | 2.07 ns     | 1264 B    |
| Imposter        | 383.7 ns     | 1.25 ns     | 1.16 ns     | 1360 B    |
| Mockolate       | 209.8 ns     | 0.86 ns     | 0.76 ns     | 608 B     |
| Moq             | 228,544.3 ns | 1,906.76 ns | 1,592.23 ns | 29189 B   |
| NSubstitute     | 6,226.8 ns   | 31.27 ns    | 27.72 ns    | 9184 B    |
| FakeItEasy      | 6,063.9 ns   | 28.63 ns    | 25.38 ns    | 10381 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 569.4 ns    | 4.73 ns   | 4.19 ns   | 2032 B    |
| Imposter        | 701.6 ns    | 2.53 ns   | 2.37 ns   | 2536 B    |
| Mockolate       | 363.6 ns    | 2.08 ns   | 1.84 ns   | 1032 B    |
| Moq             | 58,037.9 ns | 350.26 ns | 327.64 ns | 16271 B   |
| NSubstitute     | 10,324.4 ns | 34.62 ns  | 32.38 ns  | 20649 B   |
| FakeItEasy      | 6,035.1 ns  | 27.34 ns  | 24.23 ns  | 11632 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-02T02:27:12.716Z*
