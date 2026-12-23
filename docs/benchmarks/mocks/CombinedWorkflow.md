# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-23** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 1,234.5 ns   | 14.14 ns    | 11.80 ns    | 3.7 KB    |
| Imposter        | 885.3 ns     | 10.14 ns    | 9.48 ns     | 3.45 KB   |
| Mockolate       | 707.5 ns     | 7.48 ns     | 7.00 ns     | 1.99 KB   |
| Moq             | 273,477.4 ns | 2,341.61 ns | 2,075.77 ns | 36.33 KB  |
| NSubstitute     | 19,427.5 ns  | 178.33 ns   | 166.81 ns   | 26.51 KB  |
| FakeItEasy      | 17,120.8 ns  | 180.49 ns   | 168.83 ns   | 24.8 KB   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-23T02:21:15.608Z*
