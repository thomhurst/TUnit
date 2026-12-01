# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-01** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 219.3 ns     | 4.26 ns     | 6.89 ns     | 1264 B    |
| Imposter        | 275.3 ns     | 5.20 ns     | 4.61 ns     | 1360 B    |
| Mockolate       | 127.0 ns     | 0.85 ns     | 0.75 ns     | 608 B     |
| Moq             | 259,497.2 ns | 1,494.27 ns | 1,324.63 ns | 29209 B   |
| NSubstitute     | 4,667.0 ns   | 92.51 ns    | 110.12 ns   | 9184 B    |
| FakeItEasy      | 5,443.9 ns   | 104.71 ns   | 107.53 ns   | 10386 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 362.5 ns    | 6.58 ns   | 7.04 ns   | 2032 B    |
| Imposter        | 466.0 ns    | 3.78 ns   | 3.54 ns   | 2536 B    |
| Mockolate       | 224.1 ns    | 2.65 ns   | 2.48 ns   | 1032 B    |
| Moq             | 69,289.2 ns | 389.71 ns | 364.54 ns | 16271 B   |
| NSubstitute     | 8,683.6 ns  | 171.90 ns | 183.93 ns | 20652 B   |
| FakeItEasy      | 5,758.2 ns  | 45.82 ns  | 40.62 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-01T02:25:53.443Z*
