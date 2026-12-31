# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-31** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 322.7 ns     | 1.06 ns   | 0.99 ns   | 1264 B    |
| Imposter        | 387.1 ns     | 3.21 ns   | 3.00 ns   | 1360 B    |
| Mockolate       | 205.0 ns     | 0.82 ns   | 0.73 ns   | 608 B     |
| Moq             | 101,950.5 ns | 706.36 ns | 626.17 ns | 29460 B   |
| NSubstitute     | 6,146.4 ns   | 42.06 ns  | 37.29 ns  | 9184 B    |
| FakeItEasy      | 5,971.8 ns   | 32.05 ns  | 29.98 ns  | 10381 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 542.2 ns    | 9.39 ns   | 8.78 ns   | 2032 B    |
| Imposter        | 682.2 ns    | 5.55 ns   | 5.19 ns   | 2536 B    |
| Mockolate       | 357.7 ns    | 2.88 ns   | 2.69 ns   | 1032 B    |
| Moq             | 32,249.2 ns | 168.91 ns | 149.73 ns | 16271 B   |
| NSubstitute     | 10,025.6 ns | 20.05 ns  | 15.65 ns  | 20649 B   |
| FakeItEasy      | 6,033.7 ns  | 25.63 ns  | 23.98 ns  | 11632 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-31T02:20:01.515Z*
