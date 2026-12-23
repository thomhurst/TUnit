# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-23** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 213.6 ns     | 3.58 ns     | 3.35 ns     | 1264 B    |
| Imposter        | 271.4 ns     | 4.02 ns     | 3.76 ns     | 1360 B    |
| Mockolate       | 137.7 ns     | 2.70 ns     | 3.00 ns     | 608 B     |
| Moq             | 117,977.4 ns | 2,135.09 ns | 1,997.17 ns | 29225 B   |
| NSubstitute     | 4,798.2 ns   | 61.68 ns    | 57.69 ns    | 9184 B    |
| FakeItEasy      | 5,746.8 ns   | 47.61 ns    | 42.20 ns    | 10386 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 417.0 ns    | 4.60 ns   | 4.30 ns   | 2032 B    |
| Imposter        | 504.2 ns    | 3.95 ns   | 3.50 ns   | 2536 B    |
| Mockolate       | 239.9 ns    | 4.18 ns   | 3.91 ns   | 1032 B    |
| Moq             | 35,606.0 ns | 259.49 ns | 230.03 ns | 16273 B   |
| NSubstitute     | 9,209.6 ns  | 140.85 ns | 131.75 ns | 20652 B   |
| FakeItEasy      | 5,624.1 ns  | 75.48 ns  | 70.61 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-23T02:21:15.608Z*
