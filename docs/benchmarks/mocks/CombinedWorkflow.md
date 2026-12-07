# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-07** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 973.1 ns     | 10.80 ns    | 9.57 ns     | 3.7 KB    |
| Imposter        | 719.2 ns     | 7.43 ns     | 6.95 ns     | 3.45 KB   |
| Mockolate       | 502.6 ns     | 7.44 ns     | 6.96 ns     | 1.99 KB   |
| Moq             | 263,596.9 ns | 1,281.51 ns | 1,136.02 ns | 36.17 KB  |
| NSubstitute     | 13,265.2 ns  | 139.78 ns   | 130.75 ns   | 26.51 KB  |
| FakeItEasy      | 11,610.8 ns  | 101.86 ns   | 90.30 ns    | 24.8 KB   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-07T02:22:06.601Z*
