# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-17** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean        | Error       | StdDev      | Allocated |
| --------------- | ----------- | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 1,086.6 ns  | 21.26 ns    | 39.94 ns    | 3.7 KB    |
| Imposter        | 812.2 ns    | 15.96 ns    | 20.75 ns    | 3.45 KB   |
| Mockolate       | 567.3 ns    | 10.48 ns    | 13.25 ns    | 1.99 KB   |
| Moq             | 87,791.8 ns | 1,711.32 ns | 2,714.33 ns | 36.62 KB  |
| NSubstitute     | 14,209.3 ns | 275.69 ns   | 386.48 ns   | 26.51 KB  |
| FakeItEasy      | 10,964.6 ns | 217.96 ns   | 319.49 ns   | 24.79 KB  |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-17T02:19:17.479Z*
