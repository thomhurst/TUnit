# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-28** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 1,014.1 ns   | 16.17 ns    | 22.13 ns    | 3.7 KB    |
| Imposter        | 756.4 ns     | 14.30 ns    | 15.90 ns    | 3.45 KB   |
| Mockolate       | 500.7 ns     | 7.92 ns     | 6.62 ns     | 1.99 KB   |
| Moq             | 132,532.9 ns | 2,537.04 ns | 2,605.35 ns | 36.47 KB  |
| NSubstitute     | 13,252.1 ns  | 153.46 ns   | 136.04 ns   | 26.51 KB  |
| FakeItEasy      | 11,693.0 ns  | 148.81 ns   | 124.26 ns   | 24.91 KB  |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-28T02:21:14.960Z*
