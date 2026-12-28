# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-28** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 259.4 ns    | 5.08 ns   | 6.24 ns   | 1264 B    |
| Imposter        | 298.8 ns    | 6.21 ns   | 18.30 ns  | 1360 B    |
| Mockolate       | 144.6 ns    | 2.68 ns   | 3.19 ns   | 608 B     |
| Moq             | 76,075.9 ns | 821.32 ns | 728.08 ns | 29301 B   |
| NSubstitute     | 4,586.0 ns  | 76.52 ns  | 71.58 ns  | 9184 B    |
| FakeItEasy      | 4,419.6 ns  | 87.30 ns  | 85.74 ns  | 10381 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 367.4 ns    | 1.53 ns   | 1.28 ns   | 2032 B    |
| Imposter        | 477.4 ns    | 8.98 ns   | 8.82 ns   | 2536 B    |
| Mockolate       | 246.7 ns    | 2.76 ns   | 2.45 ns   | 1032 B    |
| Moq             | 23,991.6 ns | 175.57 ns | 164.23 ns | 16271 B   |
| NSubstitute     | 7,480.3 ns  | 146.16 ns | 179.49 ns | 20617 B   |
| FakeItEasy      | 4,492.6 ns  | 78.34 ns  | 76.95 ns  | 11712 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-28T02:21:14.960Z*
