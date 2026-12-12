# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-12** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 1,359.0 ns   | 18.87 ns  | 17.65 ns  | 3.7 KB    |
| Imposter        | 1,046.1 ns   | 20.83 ns  | 34.79 ns  | 3.45 KB   |
| Mockolate       | 753.6 ns     | 6.26 ns   | 5.55 ns   | 1.99 KB   |
| Moq             | 109,664.8 ns | 962.49 ns | 853.23 ns | 36.17 KB  |
| NSubstitute     | 18,643.3 ns  | 78.36 ns  | 73.30 ns  | 26.67 KB  |
| FakeItEasy      | 14,081.3 ns  | 79.76 ns  | 62.27 ns  | 24.79 KB  |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-12T02:21:56.578Z*
