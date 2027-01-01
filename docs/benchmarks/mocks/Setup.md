# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2027-01-01** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 230.2 ns    | 3.34 ns   | 2.96 ns   | 1264 B    |
| Imposter        | 284.2 ns    | 5.64 ns   | 8.26 ns   | 1360 B    |
| Mockolate       | 147.1 ns    | 1.46 ns   | 1.29 ns   | 608 B     |
| Moq             | 77,363.5 ns | 491.15 ns | 459.43 ns | 29301 B   |
| NSubstitute     | 4,638.4 ns  | 28.56 ns  | 26.71 ns  | 9240 B    |
| FakeItEasy      | 4,547.7 ns  | 26.05 ns  | 21.75 ns  | 10381 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 377.8 ns    | 7.22 ns   | 8.87 ns   | 2032 B    |
| Imposter        | 456.1 ns    | 4.40 ns   | 3.90 ns   | 2536 B    |
| Mockolate       | 256.9 ns    | 3.45 ns   | 3.23 ns   | 1032 B    |
| Moq             | 24,665.9 ns | 233.69 ns | 218.59 ns | 16271 B   |
| NSubstitute     | 7,654.5 ns  | 99.20 ns  | 92.79 ns  | 20649 B   |
| FakeItEasy      | 4,562.8 ns  | 64.29 ns  | 60.14 ns  | 11632 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2027-01-01T02:20:00.380Z*
