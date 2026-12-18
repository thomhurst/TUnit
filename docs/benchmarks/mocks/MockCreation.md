# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-18** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean       | Error      | StdDev     | Allocated |
| --------------- | ---------- | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 18.396 ns  | 0.4830 ns  | 1.4241 ns  | 216 B     |
| Imposter        | 47.732 ns  | 0.9515 ns  | 1.8558 ns  | 360 B     |
| Mockolate       | 10.043 ns  | 0.1961 ns  | 0.2335 ns  | 136 B     |
| Moq             | 689.270 ns | 13.0616 ns | 14.5179 ns | 2040 B    |
| NSubstitute     | 943.293 ns | 17.5162 ns | 16.3847 ns | 4984 B    |
| FakeItEasy      | 875.234 ns | 17.4676 ns | 44.1430 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean       | Error      | StdDev     | Allocated |
| --------------- | ---------- | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 17.163 ns  | 0.2579 ns  | 0.2287 ns  | 216 B     |
| Imposter        | 69.664 ns  | 0.8785 ns  | 0.8217 ns  | 568 B     |
| Mockolate       | 9.728 ns   | 0.1264 ns  | 0.1056 ns  | 136 B     |
| Moq             | 719.580 ns | 14.0772 ns | 16.2113 ns | 1904 B    |
| NSubstitute     | 937.327 ns | 13.7533 ns | 11.4846 ns | 4984 B    |
| FakeItEasy      | 847.283 ns | 16.0950 ns | 14.2678 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-18T02:21:10.858Z*
