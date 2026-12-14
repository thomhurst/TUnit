# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-14** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 260.7 ns    | 4.96 ns   | 4.64 ns   | 1264 B    |
| Imposter        | 312.5 ns    | 6.23 ns   | 8.53 ns   | 1360 B    |
| Mockolate       | 157.4 ns    | 0.94 ns   | 0.88 ns   | 608 B     |
| Moq             | 78,406.4 ns | 777.79 ns | 727.54 ns | 29189 B   |
| NSubstitute     | 4,940.4 ns  | 13.90 ns  | 12.32 ns  | 9184 B    |
| FakeItEasy      | 4,809.1 ns  | 17.85 ns  | 16.70 ns  | 10381 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 433.2 ns    | 5.62 ns   | 4.98 ns   | 2032 B    |
| Imposter        | 542.4 ns    | 10.81 ns  | 13.68 ns  | 2536 B    |
| Mockolate       | 275.1 ns    | 2.06 ns   | 1.93 ns   | 1032 B    |
| Moq             | 25,269.5 ns | 176.82 ns | 156.75 ns | 16271 B   |
| NSubstitute     | 7,755.1 ns  | 84.43 ns  | 78.97 ns  | 20784 B   |
| FakeItEasy      | 4,541.5 ns  | 32.59 ns  | 27.21 ns  | 11632 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-14T02:24:27.783Z*
