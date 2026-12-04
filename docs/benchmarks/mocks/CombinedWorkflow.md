# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-04** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 1,315.0 ns   | 25.25 ns    | 28.06 ns    | 3.7 KB    |
| Imposter        | 910.3 ns     | 17.68 ns    | 25.35 ns    | 3.45 KB   |
| Mockolate       | 688.3 ns     | 13.71 ns    | 16.84 ns    | 1.96 KB   |
| Moq             | 438,121.8 ns | 3,861.56 ns | 3,612.11 ns | 36.25 KB  |
| NSubstitute     | 18,825.0 ns  | 160.22 ns   | 142.03 ns   | 26.51 KB  |
| FakeItEasy      | 17,948.5 ns  | 165.63 ns   | 146.83 ns   | 24.91 KB  |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-04T02:23:58.320Z*
