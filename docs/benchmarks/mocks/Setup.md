# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-13** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean        | Error       | StdDev      | Allocated |
| --------------- | ----------- | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 168.6 ns    | 3.24 ns     | 4.55 ns     | 1264 B    |
| Imposter        | 206.6 ns    | 4.04 ns     | 6.41 ns     | 1360 B    |
| Mockolate       | 111.2 ns    | 2.15 ns     | 2.21 ns     | 608 B     |
| Moq             | 62,208.1 ns | 1,223.26 ns | 2,498.80 ns | 29225 B   |
| NSubstitute     | 3,593.1 ns  | 70.12 ns    | 95.98 ns    | 9240 B    |
| FakeItEasy      | 4,146.8 ns  | 55.41 ns    | 49.12 ns    | 10386 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 299.9 ns    | 5.86 ns   | 8.58 ns   | 2032 B    |
| Imposter        | 375.6 ns    | 2.67 ns   | 2.37 ns   | 2536 B    |
| Mockolate       | 204.5 ns    | 3.96 ns   | 5.15 ns   | 1032 B    |
| Moq             | 17,088.3 ns | 332.68 ns | 546.61 ns | 16418 B   |
| NSubstitute     | 6,609.8 ns  | 129.74 ns | 173.20 ns | 20652 B   |
| FakeItEasy      | 3,961.3 ns  | 67.28 ns  | 59.64 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-13T02:24:24.628Z*
