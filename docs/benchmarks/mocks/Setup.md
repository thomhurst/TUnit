# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2027-01-02** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 336.2 ns     | 1.69 ns   | 1.41 ns   | 1264 B    |
| Imposter        | 391.4 ns     | 3.15 ns   | 2.95 ns   | 1360 B    |
| Mockolate       | 210.3 ns     | 1.31 ns   | 1.23 ns   | 608 B     |
| Moq             | 106,415.4 ns | 931.36 ns | 825.63 ns | 29189 B   |
| NSubstitute     | 6,225.6 ns   | 19.26 ns  | 16.09 ns  | 9184 B    |
| FakeItEasy      | 5,982.8 ns   | 20.53 ns  | 19.20 ns  | 10381 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 572.0 ns    | 3.34 ns   | 2.96 ns   | 2032 B    |
| Imposter        | 712.1 ns    | 3.17 ns   | 2.81 ns   | 2536 B    |
| Mockolate       | 370.3 ns    | 1.65 ns   | 1.55 ns   | 1032 B    |
| Moq             | 34,354.6 ns | 302.09 ns | 282.57 ns | 16271 B   |
| NSubstitute     | 10,731.5 ns | 45.01 ns  | 42.10 ns  | 20649 B   |
| FakeItEasy      | 6,198.0 ns  | 30.80 ns  | 25.72 ns  | 11632 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2027-01-02T02:20:32.413Z*
