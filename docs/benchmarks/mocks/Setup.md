# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-30** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 241.9 ns     | 4.34 ns     | 3.85 ns     | 1264 B    |
| Imposter        | 303.2 ns     | 5.06 ns     | 4.74 ns     | 1360 B    |
| Mockolate       | 159.2 ns     | 1.32 ns     | 1.24 ns     | 608 B     |
| Moq             | 263,293.5 ns | 1,475.67 ns | 1,232.25 ns | 29288 B   |
| NSubstitute     | 6,182.8 ns   | 32.41 ns    | 27.06 ns    | 9184 B    |
| FakeItEasy      | 7,625.9 ns   | 42.14 ns    | 39.42 ns    | 10386 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 421.1 ns    | 4.02 ns   | 3.57 ns   | 2032 B    |
| Imposter        | 555.2 ns    | 6.13 ns   | 5.73 ns   | 2536 B    |
| Mockolate       | 290.4 ns    | 3.30 ns   | 2.93 ns   | 1032 B    |
| Moq             | 70,467.2 ns | 519.22 ns | 460.27 ns | 16271 B   |
| NSubstitute     | 12,228.1 ns | 81.01 ns  | 71.81 ns  | 20652 B   |
| FakeItEasy      | 7,457.9 ns  | 52.67 ns  | 49.27 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-30T02:19:23.348Z*
