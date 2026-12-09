# CombinedWorkflow Benchmark

> Full workflow: create → setup → invoke → verify — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-09** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Full workflow: create → setup → invoke → verify:

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 1,187.8 ns   | 11.55 ns    | 10.80 ns    | 3.7 KB    |
| Imposter        | 927.9 ns     | 7.26 ns     | 6.79 ns     | 3.45 KB   |
| Mockolate       | 631.2 ns     | 4.12 ns     | 3.44 ns     | 1.99 KB   |
| Moq             | 168,703.4 ns | 2,514.80 ns | 2,352.35 ns | 36.33 KB  |
| NSubstitute     | 17,178.6 ns  | 328.50 ns   | 322.64 ns   | 26.51 KB  |
| FakeItEasy      | 15,692.3 ns  | 301.79 ns   | 359.26 ns   | 24.95 KB  |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for full workflow: create → setup → invoke → verify.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-09T02:28:32.293Z*
