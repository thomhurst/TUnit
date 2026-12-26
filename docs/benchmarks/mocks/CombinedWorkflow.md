# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-26** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 1,250.9 ns   | 20.38 ns    | 18.07 ns    | 3.7 KB    |
| Imposter        | 935.9 ns     | 13.88 ns    | 11.59 ns    | 3.45 KB   |
| Mockolate       | 697.1 ns     | 12.63 ns    | 11.82 ns    | 1.99 KB   |
| Moq             | 272,252.0 ns | 2,384.81 ns | 2,230.75 ns | 36.17 KB  |
| NSubstitute     | 19,676.7 ns  | 339.98 ns   | 333.91 ns   | 26.62 KB  |
| FakeItEasy      | 18,099.5 ns  | 160.08 ns   | 149.74 ns   | 24.8 KB   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-26T02:20:13.965Z*
