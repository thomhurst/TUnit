# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-24** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 1,220.0 ns   | 6.71 ns     | 5.95 ns     | 3.7 KB    |
| Imposter        | 905.4 ns     | 6.06 ns     | 5.37 ns     | 3.45 KB   |
| Mockolate       | 715.3 ns     | 13.49 ns    | 12.62 ns    | 1.99 KB   |
| Moq             | 271,147.6 ns | 2,376.30 ns | 2,222.79 ns | 36.17 KB  |
| NSubstitute     | 18,776.9 ns  | 153.60 ns   | 143.68 ns   | 26.51 KB  |
| FakeItEasy      | 17,585.6 ns  | 228.90 ns   | 214.12 ns   | 24.8 KB   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-24T02:20:00.069Z*
