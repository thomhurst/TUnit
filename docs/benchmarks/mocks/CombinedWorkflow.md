# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-11-30** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 1,198.7 ns   | 9.17 ns     | 8.13 ns     | 3.7 KB    |
| Imposter        | 840.4 ns     | 6.51 ns     | 6.09 ns     | 3.45 KB   |
| Mockolate       | 659.0 ns     | 5.69 ns     | 4.75 ns     | 1.96 KB   |
| Moq             | 429,568.9 ns | 2,610.30 ns | 2,313.96 ns | 36.33 KB  |
| NSubstitute     | 18,376.5 ns  | 65.87 ns    | 61.62 ns    | 26.51 KB  |
| FakeItEasy      | 16,965.2 ns  | 65.45 ns    | 58.02 ns    | 25.09 KB  |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-11-30T02:22:51.412Z*
