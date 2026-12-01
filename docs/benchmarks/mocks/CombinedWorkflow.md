# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-01** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 1,321.8 ns   | 12.84 ns  | 11.38 ns  | 3.7 KB    |
| Imposter        | 943.7 ns     | 12.95 ns  | 12.12 ns  | 3.45 KB   |
| Mockolate       | 693.2 ns     | 8.08 ns   | 7.55 ns   | 1.96 KB   |
| Moq             | 440,307.3 ns | 939.55 ns | 878.86 ns | 36.31 KB  |
| NSubstitute     | 18,840.3 ns  | 179.64 ns | 168.04 ns | 26.51 KB  |
| FakeItEasy      | 18,324.0 ns  | 173.34 ns | 153.66 ns | 24.8 KB   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-01T02:25:53.443Z*
