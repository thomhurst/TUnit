# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-30** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean        | Error       | StdDev    | Allocated |
| --------------- | ----------- | ----------- | --------- | --------- |
| **TUnit.Mocks** | 1,079.6 ns  | 21.17 ns    | 22.65 ns  | 3.7 KB    |
| Imposter        | 821.1 ns    | 11.53 ns    | 10.79 ns  | 3.45 KB   |
| Mockolate       | 574.5 ns    | 6.13 ns     | 5.73 ns   | 1.99 KB   |
| Moq             | 94,632.4 ns | 1,035.47 ns | 917.92 ns | 36.33 KB  |
| NSubstitute     | 15,111.5 ns | 150.27 ns   | 133.21 ns | 26.51 KB  |
| FakeItEasy      | 11,444.1 ns | 222.24 ns   | 318.73 ns | 24.91 KB  |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-30T02:19:23.348Z*
