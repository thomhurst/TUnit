# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-22** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean        | Error       | StdDev      | Allocated |
| --------------- | ----------- | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 936.9 ns    | 9.68 ns     | 7.56 ns     | 3.7 KB    |
| Imposter        | 752.8 ns    | 14.88 ns    | 18.82 ns    | 3.45 KB   |
| Mockolate       | 502.2 ns    | 8.37 ns     | 6.99 ns     | 1.99 KB   |
| Moq             | 77,014.9 ns | 1,534.60 ns | 2,478.10 ns | 36.19 KB  |
| NSubstitute     | 13,383.1 ns | 240.14 ns   | 224.63 ns   | 26.51 KB  |
| FakeItEasy      | 12,427.9 ns | 229.29 ns   | 203.26 ns   | 24.8 KB   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-22T02:21:23.867Z*
