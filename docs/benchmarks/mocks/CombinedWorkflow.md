# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2027-01-01** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 952.9 ns     | 11.18 ns    | 9.34 ns     | 3.7 KB    |
| Imposter        | 759.0 ns     | 14.97 ns    | 20.99 ns    | 3.45 KB   |
| Mockolate       | 571.7 ns     | 9.94 ns     | 8.30 ns     | 1.99 KB   |
| Moq             | 135,769.9 ns | 1,492.75 ns | 1,323.29 ns | 36.33 KB  |
| NSubstitute     | 13,960.1 ns  | 176.86 ns   | 165.44 ns   | 26.51 KB  |
| FakeItEasy      | 12,459.4 ns  | 246.27 ns   | 263.50 ns   | 24.8 KB   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2027-01-01T02:20:00.380Z*
