# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-14** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 1,262.3 ns   | 19.72 ns    | 18.45 ns    | 3.7 KB    |
| Imposter        | 913.9 ns     | 7.00 ns     | 6.20 ns     | 3.45 KB   |
| Mockolate       | 701.2 ns     | 8.41 ns     | 7.87 ns     | 1.99 KB   |
| Moq             | 271,260.1 ns | 2,455.06 ns | 2,050.09 ns | 36.28 KB  |
| NSubstitute     | 18,724.9 ns  | 230.59 ns   | 215.69 ns   | 26.51 KB  |
| FakeItEasy      | 17,270.5 ns  | 153.51 ns   | 143.60 ns   | 24.91 KB  |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-14T02:24:27.783Z*
