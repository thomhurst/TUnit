# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-18** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 1,236.6 ns   | 13.22 ns    | 12.37 ns    | 3.7 KB    |
| Imposter        | 881.8 ns     | 5.59 ns     | 5.23 ns     | 3.45 KB   |
| Mockolate       | 699.3 ns     | 5.18 ns     | 4.85 ns     | 1.99 KB   |
| Moq             | 263,801.4 ns | 2,609.78 ns | 2,441.19 ns | 36.17 KB  |
| NSubstitute     | 19,175.6 ns  | 286.72 ns   | 268.20 ns   | 26.62 KB  |
| FakeItEasy      | 17,268.7 ns  | 116.38 ns   | 108.86 ns   | 24.8 KB   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-18T02:21:10.858Z*
