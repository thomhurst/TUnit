# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-24** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 161.6 ns    | 3.23 ns   | 5.73 ns   | 1264 B    |
| Imposter        | 202.7 ns    | 4.01 ns   | 6.25 ns   | 1360 B    |
| Mockolate       | 120.0 ns    | 1.25 ns   | 1.04 ns   | 608 B     |
| Moq             | 59,844.8 ns | 925.03 ns | 772.44 ns | 29384 B   |
| NSubstitute     | 3,289.6 ns  | 44.71 ns  | 37.33 ns  | 9184 B    |
| FakeItEasy      | 3,768.5 ns  | 70.54 ns  | 62.53 ns  | 10386 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 270.5 ns    | 4.97 ns   | 7.12 ns   | 2032 B    |
| Imposter        | 357.9 ns    | 4.85 ns   | 4.05 ns   | 2536 B    |
| Mockolate       | 190.2 ns    | 3.59 ns   | 3.69 ns   | 1032 B    |
| Moq             | 15,050.9 ns | 291.56 ns | 358.06 ns | 16273 B   |
| NSubstitute     | 6,065.4 ns  | 55.98 ns  | 49.62 ns  | 20652 B   |
| FakeItEasy      | 3,877.0 ns  | 69.02 ns  | 57.63 ns  | 11749 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-24T02:20:00.069Z*
