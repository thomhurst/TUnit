# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-10** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 699.4 ns    | 5.05 ns   | 4.72 ns   | 3.7 KB    |
| Imposter        | 516.1 ns    | 5.14 ns   | 4.56 ns   | 3.45 KB   |
| Mockolate       | 376.7 ns    | 5.13 ns   | 4.55 ns   | 1.99 KB   |
| Moq             | 50,597.5 ns | 575.58 ns | 538.40 ns | 36.47 KB  |
| NSubstitute     | 8,978.9 ns  | 123.22 ns | 102.90 ns | 26.62 KB  |
| FakeItEasy      | 7,820.3 ns  | 37.92 ns  | 31.67 ns  | 24.94 KB  |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-10T02:24:46.224Z*
