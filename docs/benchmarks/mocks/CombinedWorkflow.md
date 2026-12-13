# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-13** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean        | Error       | StdDev      | Allocated |
| --------------- | ----------- | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 816.7 ns    | 11.35 ns    | 10.62 ns    | 3.7 KB    |
| Imposter        | 622.7 ns    | 7.33 ns     | 6.12 ns     | 3.45 KB   |
| Mockolate       | 440.4 ns    | 8.78 ns     | 12.01 ns    | 1.99 KB   |
| Moq             | 63,404.4 ns | 1,153.82 ns | 1,234.58 ns | 36.19 KB  |
| NSubstitute     | 11,121.9 ns | 177.79 ns   | 157.61 ns   | 26.51 KB  |
| FakeItEasy      | 10,029.5 ns | 199.47 ns   | 213.43 ns   | 24.8 KB   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-13T02:24:24.628Z*
