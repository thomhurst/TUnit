# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-04** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 268.8 ns     | 5.33 ns     | 6.93 ns     | 1264 B    |
| Imposter        | 317.3 ns     | 6.31 ns     | 9.63 ns     | 1360 B    |
| Mockolate       | 171.8 ns     | 3.31 ns     | 4.95 ns     | 608 B     |
| Moq             | 469,607.3 ns | 4,768.03 ns | 4,460.02 ns | 29209 B   |
| NSubstitute     | 6,210.5 ns   | 83.87 ns    | 78.45 ns    | 9240 B    |
| FakeItEasy      | 7,851.6 ns   | 62.12 ns    | 55.07 ns    | 10386 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 436.4 ns     | 8.48 ns   | 11.32 ns  | 2032 B    |
| Imposter        | 530.8 ns     | 9.57 ns   | 8.95 ns   | 2536 B    |
| Mockolate       | 276.0 ns     | 3.58 ns   | 3.35 ns   | 1032 B    |
| Moq             | 113,024.6 ns | 465.38 ns | 435.32 ns | 16271 B   |
| NSubstitute     | 11,791.7 ns  | 102.18 ns | 95.58 ns  | 20818 B   |
| FakeItEasy      | 7,225.2 ns   | 101.46 ns | 94.91 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-04T02:23:58.320Z*
