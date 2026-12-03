# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-03** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 1,222.3 ns   | 9.19 ns     | 8.59 ns     | 3.7 KB    |
| Imposter        | 870.1 ns     | 8.25 ns     | 7.32 ns     | 3.45 KB   |
| Mockolate       | 664.2 ns     | 5.48 ns     | 4.86 ns     | 1.96 KB   |
| Moq             | 434,608.7 ns | 1,439.53 ns | 1,346.53 ns | 36.47 KB  |
| NSubstitute     | 18,492.8 ns  | 85.09 ns    | 79.59 ns    | 26.51 KB  |
| FakeItEasy      | 16,421.0 ns  | 127.53 ns   | 113.05 ns   | 24.94 KB  |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-03T02:26:00.215Z*
