# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-08** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 696.2 ns     | 13.38 ns    | 11.86 ns    | 3.7 KB    |
| Imposter        | 489.2 ns     | 8.79 ns     | 7.79 ns     | 3.45 KB   |
| Mockolate       | 369.9 ns     | 3.80 ns     | 3.56 ns     | 1.99 KB   |
| Moq             | 118,949.8 ns | 1,744.70 ns | 1,362.14 ns | 36.29 KB  |
| NSubstitute     | 8,730.1 ns   | 67.35 ns    | 56.24 ns    | 26.51 KB  |
| FakeItEasy      | 7,811.2 ns   | 150.11 ns   | 125.35 ns   | 24.8 KB   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-08T02:23:40.724Z*
