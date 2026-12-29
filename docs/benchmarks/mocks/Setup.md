# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-29** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean        | Error       | StdDev      | Allocated |
| --------------- | ----------- | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 160.9 ns    | 2.88 ns     | 2.55 ns     | 1264 B    |
| Imposter        | 208.2 ns    | 4.12 ns     | 6.29 ns     | 1360 B    |
| Mockolate       | 119.6 ns    | 2.38 ns     | 3.34 ns     | 608 B     |
| Moq             | 65,226.9 ns | 1,302.01 ns | 1,278.75 ns | 29345 B   |
| NSubstitute     | 3,654.7 ns  | 41.88 ns    | 39.17 ns    | 9184 B    |
| FakeItEasy      | 4,325.8 ns  | 44.40 ns    | 37.08 ns    | 10386 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 324.6 ns    | 3.01 ns   | 2.67 ns   | 2032 B    |
| Imposter        | 410.5 ns    | 5.17 ns   | 4.58 ns   | 2536 B    |
| Mockolate       | 215.4 ns    | 1.71 ns   | 1.60 ns   | 1032 B    |
| Moq             | 18,092.7 ns | 358.21 ns | 490.32 ns | 16384 B   |
| NSubstitute     | 7,276.7 ns  | 64.79 ns  | 57.44 ns  | 20818 B   |
| FakeItEasy      | 4,421.1 ns  | 47.77 ns  | 39.89 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-29T02:26:01.462Z*
