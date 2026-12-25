# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-25** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean        | Error       | StdDev      | Allocated |
| --------------- | ----------- | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 1,122.7 ns  | 20.49 ns    | 19.16 ns    | 3.7 KB    |
| Imposter        | 838.5 ns    | 15.72 ns    | 20.44 ns    | 3.45 KB   |
| Mockolate       | 621.7 ns    | 11.83 ns    | 14.08 ns    | 1.99 KB   |
| Moq             | 97,171.6 ns | 1,747.50 ns | 1,634.62 ns | 36.33 KB  |
| NSubstitute     | 15,631.2 ns | 304.82 ns   | 285.13 ns   | 26.51 KB  |
| FakeItEasy      | 11,809.5 ns | 225.74 ns   | 241.54 ns   | 24.79 KB  |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-25T02:19:46.868Z*
