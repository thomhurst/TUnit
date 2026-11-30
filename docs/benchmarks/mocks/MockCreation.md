# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-11-30** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean       | Error     | StdDev    | Allocated |
| --------------- | ---------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 16.197 ns  | 0.2191 ns | 0.1830 ns | 216 B     |
| Imposter        | 41.741 ns  | 0.3858 ns | 0.3420 ns | 360 B     |
| Mockolate       | 9.063 ns   | 0.1043 ns | 0.0871 ns | 136 B     |
| Moq             | 669.098 ns | 3.8466 ns | 3.4099 ns | 2040 B    |
| NSubstitute     | 871.896 ns | 7.0503 ns | 6.2499 ns | 4984 B    |
| FakeItEasy      | 768.046 ns | 6.5847 ns | 5.8371 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean       | Error     | StdDev    | Allocated |
| --------------- | ---------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 15.915 ns  | 0.1109 ns | 0.0926 ns | 216 B     |
| Imposter        | 64.041 ns  | 0.6188 ns | 0.5788 ns | 568 B     |
| Mockolate       | 9.078 ns   | 0.1073 ns | 0.1004 ns | 136 B     |
| Moq             | 668.217 ns | 7.4216 ns | 6.9422 ns | 1904 B    |
| NSubstitute     | 868.867 ns | 5.0277 ns | 4.7029 ns | 4984 B    |
| FakeItEasy      | 785.981 ns | 6.1680 ns | 5.4678 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-11-30T02:22:51.412Z*
