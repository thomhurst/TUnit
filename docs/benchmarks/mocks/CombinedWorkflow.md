# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-19** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean        | Error       | StdDev      | Allocated |
| --------------- | ----------- | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 750.1 ns    | 14.94 ns    | 23.70 ns    | 3.7 KB    |
| Imposter        | 590.7 ns    | 11.28 ns    | 12.54 ns    | 3.45 KB   |
| Mockolate       | 400.8 ns    | 7.90 ns     | 9.41 ns     | 1.99 KB   |
| Moq             | 58,535.8 ns | 1,160.83 ns | 2,781.27 ns | 36.35 KB  |
| NSubstitute     | 10,470.2 ns | 202.52 ns   | 309.27 ns   | 26.62 KB  |
| FakeItEasy      | 9,071.2 ns  | 176.49 ns   | 285.00 ns   | 24.8 KB   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-19T02:23:47.089Z*
