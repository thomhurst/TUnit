# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-11-29** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 1,353.5 ns   | 8.92 ns     | 8.34 ns     | 3.7 KB    |
| Imposter        | 1,018.1 ns   | 11.81 ns    | 9.86 ns     | 3.45 KB   |
| Mockolate       | 729.8 ns     | 6.27 ns     | 5.86 ns     | 1.96 KB   |
| Moq             | 203,079.1 ns | 1,305.57 ns | 1,221.23 ns | 36.15 KB  |
| NSubstitute     | 17,945.5 ns  | 185.75 ns   | 164.66 ns   | 26.51 KB  |
| FakeItEasy      | 13,632.6 ns  | 80.03 ns    | 70.94 ns    | 24.79 KB  |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-11-29T02:20:26.215Z*
