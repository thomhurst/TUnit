# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-02** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 989.8 ns     | 15.94 ns    | 14.91 ns    | 3.7 KB    |
| Imposter        | 748.9 ns     | 10.20 ns    | 8.52 ns     | 3.45 KB   |
| Mockolate       | 509.5 ns     | 9.14 ns     | 8.55 ns     | 1.96 KB   |
| Moq             | 282,976.3 ns | 3,241.25 ns | 3,031.87 ns | 36.55 KB  |
| NSubstitute     | 13,906.7 ns  | 264.21 ns   | 247.14 ns   | 26.51 KB  |
| FakeItEasy      | 12,401.8 ns  | 241.78 ns   | 346.76 ns   | 24.8 KB   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-02T02:27:12.716Z*
