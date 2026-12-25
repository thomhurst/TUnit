# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-25** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 225.5 ns     | 1.70 ns     | 1.42 ns     | 1264 B    |
| Imposter        | 280.2 ns     | 5.06 ns     | 4.73 ns     | 1360 B    |
| Mockolate       | 134.9 ns     | 1.88 ns     | 1.67 ns     | 608 B     |
| Moq             | 120,728.3 ns | 2,362.23 ns | 2,527.56 ns | 29377 B   |
| NSubstitute     | 4,931.9 ns   | 94.71 ns    | 101.34 ns   | 9240 B    |
| FakeItEasy      | 5,708.9 ns   | 41.60 ns    | 36.88 ns    | 10386 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 376.4 ns    | 5.30 ns   | 4.70 ns   | 2032 B    |
| Imposter        | 480.6 ns    | 4.89 ns   | 4.34 ns   | 2536 B    |
| Mockolate       | 235.9 ns    | 3.72 ns   | 3.29 ns   | 1032 B    |
| Moq             | 34,113.4 ns | 517.04 ns | 458.35 ns | 16273 B   |
| NSubstitute     | 9,356.4 ns  | 133.98 ns | 125.33 ns | 20652 B   |
| FakeItEasy      | 5,491.5 ns  | 106.65 ns | 94.54 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-25T02:19:46.868Z*
