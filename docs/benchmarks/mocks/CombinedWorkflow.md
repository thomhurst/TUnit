# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2027-01-02** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean        | Error       | StdDev      | Allocated |
| --------------- | ----------- | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 846.6 ns    | 13.29 ns    | 11.10 ns    | 3.7 KB    |
| Imposter        | 633.7 ns    | 11.99 ns    | 12.83 ns    | 3.45 KB   |
| Mockolate       | 435.9 ns    | 8.49 ns     | 14.19 ns    | 1.99 KB   |
| Moq             | 63,161.2 ns | 1,248.94 ns | 1,791.19 ns | 36.52 KB  |
| NSubstitute     | 10,911.6 ns | 172.66 ns   | 153.06 ns   | 26.68 KB  |
| FakeItEasy      | 10,073.7 ns | 174.03 ns   | 145.32 ns   | 24.8 KB   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2027-01-02T02:20:32.413Z*
