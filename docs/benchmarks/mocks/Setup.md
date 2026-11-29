# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-11-29** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 152.9 ns     | 2.66 ns     | 2.36 ns     | 1264 B    |
| Imposter        | 191.4 ns     | 2.67 ns     | 2.50 ns     | 1360 B    |
| Mockolate       | 103.2 ns     | 1.61 ns     | 1.43 ns     | 608 B     |
| Moq             | 135,554.5 ns | 2,596.59 ns | 2,428.86 ns | 29337 B   |
| NSubstitute     | 3,065.2 ns   | 60.54 ns    | 59.46 ns    | 9184 B    |
| FakeItEasy      | 3,611.1 ns   | 71.15 ns    | 87.38 ns    | 10386 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 264.7 ns    | 4.48 ns   | 5.33 ns   | 2032 B    |
| Imposter        | 337.5 ns    | 3.50 ns   | 3.10 ns   | 2536 B    |
| Mockolate       | 185.4 ns    | 3.20 ns   | 2.84 ns   | 1032 B    |
| Moq             | 31,896.1 ns | 586.02 ns | 489.35 ns | 16385 B   |
| NSubstitute     | 5,904.1 ns  | 114.54 ns | 136.36 ns | 20652 B   |
| FakeItEasy      | 3,865.0 ns  | 76.73 ns  | 91.35 ns  | 11861 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-11-29T02:20:26.215Z*
