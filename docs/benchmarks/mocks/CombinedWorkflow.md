# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-21** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 682.7 ns    | 2.95 ns   | 2.76 ns   | 3.7 KB    |
| Imposter        | 516.6 ns    | 5.32 ns   | 4.72 ns   | 3.45 KB   |
| Mockolate       | 358.9 ns    | 3.98 ns   | 3.72 ns   | 1.99 KB   |
| Moq             | 50,993.3 ns | 699.10 ns | 583.78 ns | 36.19 KB  |
| NSubstitute     | 8,739.9 ns  | 48.64 ns  | 40.62 ns  | 26.51 KB  |
| FakeItEasy      | 7,901.8 ns  | 49.54 ns  | 43.91 ns  | 24.91 KB  |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-21T02:21:43.398Z*
