# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-20** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 699.9 ns    | 11.93 ns  | 10.57 ns  | 3.7 KB    |
| Imposter        | 524.7 ns    | 5.10 ns   | 4.77 ns   | 3.45 KB   |
| Mockolate       | 365.0 ns    | 7.07 ns   | 6.61 ns   | 1.99 KB   |
| Moq             | 50,860.1 ns | 637.51 ns | 532.35 ns | 36.47 KB  |
| NSubstitute     | 8,696.4 ns  | 33.81 ns  | 28.23 ns  | 26.51 KB  |
| FakeItEasy      | 7,991.4 ns  | 49.73 ns  | 46.51 ns  | 24.8 KB   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-20T02:49:41.584Z*
