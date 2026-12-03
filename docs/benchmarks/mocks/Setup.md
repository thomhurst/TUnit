# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-03** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 202.8 ns     | 1.62 ns   | 1.43 ns   | 1264 B    |
| Imposter        | 256.8 ns     | 2.61 ns   | 2.44 ns   | 1360 B    |
| Mockolate       | 127.6 ns     | 0.96 ns   | 0.85 ns   | 608 B     |
| Moq             | 256,356.6 ns | 600.04 ns | 468.47 ns | 29209 B   |
| NSubstitute     | 4,523.7 ns   | 89.94 ns  | 107.07 ns | 9184 B    |
| FakeItEasy      | 5,531.0 ns   | 109.90 ns | 154.06 ns | 10386 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 358.0 ns    | 5.66 ns   | 5.02 ns   | 2032 B    |
| Imposter        | 472.0 ns    | 9.03 ns   | 8.87 ns   | 2536 B    |
| Mockolate       | 225.7 ns    | 2.66 ns   | 2.49 ns   | 1032 B    |
| Moq             | 68,623.1 ns | 394.65 ns | 369.15 ns | 16271 B   |
| NSubstitute     | 9,107.3 ns  | 141.74 ns | 132.59 ns | 20652 B   |
| FakeItEasy      | 5,542.5 ns  | 78.36 ns  | 73.30 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-03T02:26:00.215Z*
