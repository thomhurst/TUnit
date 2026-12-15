# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-15** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 222.5 ns    | 4.38 ns   | 4.87 ns   | 1264 B    |
| Imposter        | 272.1 ns    | 5.36 ns   | 8.81 ns   | 1360 B    |
| Mockolate       | 153.1 ns    | 1.50 ns   | 1.40 ns   | 608 B     |
| Moq             | 78,196.1 ns | 839.32 ns | 785.10 ns | 29476 B   |
| NSubstitute     | 4,731.3 ns  | 68.83 ns  | 64.39 ns  | 9184 B    |
| FakeItEasy      | 4,654.0 ns  | 88.57 ns  | 90.95 ns  | 10461 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 420.3 ns    | 8.16 ns   | 13.86 ns  | 2032 B    |
| Imposter        | 557.4 ns    | 10.26 ns  | 27.56 ns  | 2536 B    |
| Mockolate       | 273.3 ns    | 5.12 ns   | 4.79 ns   | 1032 B    |
| Moq             | 25,378.5 ns | 238.53 ns | 199.19 ns | 16271 B   |
| NSubstitute     | 8,057.0 ns  | 160.43 ns | 190.98 ns | 20984 B   |
| FakeItEasy      | 4,643.2 ns  | 92.84 ns  | 103.19 ns | 11632 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-15T02:25:29.588Z*
