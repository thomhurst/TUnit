# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-29** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean        | Error       | StdDev      | Allocated |
| --------------- | ----------- | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 758.1 ns    | 15.11 ns    | 20.17 ns    | 3.7 KB    |
| Imposter        | 544.4 ns    | 9.25 ns     | 9.09 ns     | 3.45 KB   |
| Mockolate       | 386.8 ns    | 7.11 ns     | 10.64 ns    | 1.99 KB   |
| Moq             | 56,276.0 ns | 1,045.04 ns | 1,962.83 ns | 36.58 KB  |
| NSubstitute     | 9,666.5 ns  | 193.29 ns   | 535.60 ns   | 26.51 KB  |
| FakeItEasy      | 8,528.0 ns  | 73.53 ns    | 65.18 ns    | 24.8 KB   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-29T02:26:01.462Z*
