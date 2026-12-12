# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-12** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 205.7 ns     | 2.10 ns     | 1.96 ns     | 1264 B    |
| Imposter        | 268.2 ns     | 4.56 ns     | 4.27 ns     | 1360 B    |
| Mockolate       | 132.5 ns     | 1.18 ns     | 1.04 ns     | 608 B     |
| Moq             | 113,739.1 ns | 2,230.61 ns | 2,386.73 ns | 29225 B   |
| NSubstitute     | 4,534.8 ns   | 42.10 ns    | 35.15 ns    | 9184 B    |
| FakeItEasy      | 5,563.8 ns   | 72.88 ns    | 68.17 ns    | 10506 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 364.1 ns    | 2.74 ns   | 2.43 ns   | 2032 B    |
| Imposter        | 469.4 ns    | 5.53 ns   | 4.90 ns   | 2536 B    |
| Mockolate       | 223.6 ns    | 3.98 ns   | 3.73 ns   | 1032 B    |
| Moq             | 35,227.2 ns | 388.76 ns | 344.63 ns | 16273 B   |
| NSubstitute     | 8,943.6 ns  | 164.80 ns | 146.09 ns | 20652 B   |
| FakeItEasy      | 5,409.6 ns  | 45.17 ns  | 42.26 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-12T02:21:56.578Z*
