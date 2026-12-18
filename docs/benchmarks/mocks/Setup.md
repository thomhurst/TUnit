# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-18** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 258.8 ns    | 5.17 ns   | 8.64 ns   | 1264 B    |
| Imposter        | 327.7 ns    | 4.22 ns   | 3.95 ns   | 1360 B    |
| Mockolate       | 161.9 ns    | 1.53 ns   | 1.43 ns   | 608 B     |
| Moq             | 77,654.0 ns | 633.96 ns | 561.99 ns | 29333 B   |
| NSubstitute     | 4,887.4 ns  | 21.56 ns  | 20.17 ns  | 9240 B    |
| FakeItEasy      | 4,456.7 ns  | 87.44 ns  | 97.19 ns  | 10381 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 392.8 ns    | 7.84 ns   | 10.99 ns  | 2032 B    |
| Imposter        | 510.4 ns    | 4.19 ns   | 3.71 ns   | 2536 B    |
| Mockolate       | 265.7 ns    | 5.19 ns   | 7.28 ns   | 1032 B    |
| Moq             | 25,434.5 ns | 194.07 ns | 181.53 ns | 16271 B   |
| NSubstitute     | 8,178.4 ns  | 115.51 ns | 108.05 ns | 20649 B   |
| FakeItEasy      | 4,875.3 ns  | 26.83 ns  | 23.78 ns  | 11632 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-18T02:21:10.858Z*
