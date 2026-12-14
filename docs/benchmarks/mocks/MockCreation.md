# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-14** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean       | Error      | StdDev     | Allocated |
| --------------- | ---------- | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 17.003 ns  | 0.2566 ns  | 0.2275 ns  | 216 B     |
| Imposter        | 44.737 ns  | 0.6791 ns  | 0.6353 ns  | 360 B     |
| Mockolate       | 9.926 ns   | 0.1115 ns  | 0.0931 ns  | 136 B     |
| Moq             | 692.329 ns | 13.5862 ns | 15.6459 ns | 2040 B    |
| NSubstitute     | 925.762 ns | 10.1254 ns | 8.9759 ns  | 4984 B    |
| FakeItEasy      | 816.161 ns | 15.9317 ns | 15.6470 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean       | Error      | StdDev     | Allocated |
| --------------- | ---------- | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 17.096 ns  | 0.3061 ns  | 0.2556 ns  | 216 B     |
| Imposter        | 68.977 ns  | 1.2900 ns  | 1.1435 ns  | 568 B     |
| Mockolate       | 10.247 ns  | 0.1873 ns  | 0.2687 ns  | 136 B     |
| Moq             | 724.979 ns | 14.0715 ns | 13.1625 ns | 1904 B    |
| NSubstitute     | 992.133 ns | 15.1322 ns | 13.4143 ns | 4984 B    |
| FakeItEasy      | 853.396 ns | 17.0489 ns | 20.2955 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-14T02:24:27.783Z*
