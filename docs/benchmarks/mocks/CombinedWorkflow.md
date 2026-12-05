# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-05** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 1,362.9 ns   | 24.58 ns    | 22.99 ns    | 3.7 KB    |
| Imposter        | 914.8 ns     | 10.88 ns    | 9.65 ns     | 3.45 KB   |
| Mockolate       | 690.8 ns     | 7.07 ns     | 6.27 ns     | 1.96 KB   |
| Moq             | 437,354.1 ns | 2,501.52 ns | 2,339.92 ns | 36.28 KB  |
| NSubstitute     | 19,021.1 ns  | 197.30 ns   | 174.90 ns   | 26.51 KB  |
| FakeItEasy      | 17,588.4 ns  | 202.42 ns   | 189.35 ns   | 24.8 KB   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-05T02:21:06.912Z*
