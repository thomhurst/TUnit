# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-09** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 250.5 ns     | 3.57 ns     | 3.17 ns     | 1264 B    |
| Imposter        | 301.6 ns     | 3.37 ns     | 3.15 ns     | 1360 B    |
| Mockolate       | 164.0 ns     | 1.38 ns     | 1.29 ns     | 608 B     |
| Moq             | 262,654.0 ns | 2,299.86 ns | 2,038.77 ns | 29209 B   |
| NSubstitute     | 6,042.6 ns   | 52.43 ns    | 46.48 ns    | 9184 B    |
| FakeItEasy      | 7,614.6 ns   | 50.30 ns    | 44.59 ns    | 10386 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 447.4 ns    | 8.65 ns   | 10.94 ns  | 2032 B    |
| Imposter        | 563.9 ns    | 10.40 ns  | 9.73 ns   | 2536 B    |
| Mockolate       | 284.2 ns    | 2.63 ns   | 2.33 ns   | 1032 B    |
| Moq             | 73,073.1 ns | 585.52 ns | 547.70 ns | 16271 B   |
| NSubstitute     | 12,544.9 ns | 148.27 ns | 138.69 ns | 20652 B   |
| FakeItEasy      | 7,509.6 ns  | 104.59 ns | 92.72 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-09T02:28:32.293Z*
