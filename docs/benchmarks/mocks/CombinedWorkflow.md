# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-31** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean        | Error       | StdDev      | Allocated |
| --------------- | ----------- | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 1,065.2 ns  | 14.83 ns    | 12.39 ns    | 3.7 KB    |
| Imposter        | 776.4 ns    | 10.65 ns    | 8.89 ns     | 3.45 KB   |
| Mockolate       | 572.5 ns    | 8.32 ns     | 7.79 ns     | 1.99 KB   |
| Moq             | 94,289.4 ns | 1,108.59 ns | 1,036.98 ns | 36.17 KB  |
| NSubstitute     | 14,459.5 ns | 124.99 ns   | 110.80 ns   | 26.51 KB  |
| FakeItEasy      | 10,941.8 ns | 142.40 ns   | 133.20 ns   | 24.9 KB   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-31T02:20:01.515Z*
