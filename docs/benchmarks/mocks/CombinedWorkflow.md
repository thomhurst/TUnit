# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-15** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 1,055.6 ns  | 20.86 ns  | 26.38 ns  | 3.7 KB    |
| Imposter        | 835.1 ns    | 16.25 ns  | 17.39 ns  | 3.45 KB   |
| Mockolate       | 572.3 ns    | 3.83 ns   | 3.58 ns   | 1.99 KB   |
| Moq             | 84,435.4 ns | 716.14 ns | 669.87 ns | 36.31 KB  |
| NSubstitute     | 14,014.3 ns | 106.64 ns | 99.75 ns  | 26.51 KB  |
| FakeItEasy      | 10,296.1 ns | 198.35 ns | 243.59 ns | 24.79 KB  |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-15T02:25:29.588Z*
