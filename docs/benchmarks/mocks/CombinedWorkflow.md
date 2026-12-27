# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-27** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 1,118.8 ns  | 5.95 ns   | 4.97 ns   | 3.7 KB    |
| Imposter        | 869.6 ns    | 7.41 ns   | 6.93 ns   | 3.45 KB   |
| Mockolate       | 595.3 ns    | 3.93 ns   | 3.68 ns   | 1.99 KB   |
| Moq             | 84,760.9 ns | 557.36 ns | 521.35 ns | 36.76 KB  |
| NSubstitute     | 14,389.8 ns | 55.03 ns  | 51.48 ns  | 26.51 KB  |
| FakeItEasy      | 11,078.1 ns | 43.67 ns  | 40.85 ns  | 24.79 KB  |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-27T02:20:40.935Z*
