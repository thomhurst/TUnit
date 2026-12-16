# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-16** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 1,367.2 ns   | 10.12 ns  | 9.47 ns   | 3.7 KB    |
| Imposter        | 1,032.1 ns   | 7.78 ns   | 6.90 ns   | 3.45 KB   |
| Mockolate       | 737.9 ns     | 3.72 ns   | 3.11 ns   | 1.99 KB   |
| Moq             | 108,868.3 ns | 981.42 ns | 918.03 ns | 36.17 KB  |
| NSubstitute     | 18,266.1 ns  | 98.98 ns  | 82.65 ns  | 26.51 KB  |
| FakeItEasy      | 13,975.3 ns  | 117.75 ns | 110.14 ns | 24.79 KB  |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-16T02:20:13.572Z*
