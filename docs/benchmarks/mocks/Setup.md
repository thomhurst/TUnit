# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-08** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean          | Error        | StdDev       | Allocated |
| --------------- | ------------- | ------------ | ------------ | --------- |
| **TUnit.Mocks** | 159.34 ns     | 2.519 ns     | 2.104 ns     | 1264 B    |
| Imposter        | 176.34 ns     | 1.047 ns     | 0.979 ns     | 1360 B    |
| Mockolate       | 99.71 ns      | 0.197 ns     | 0.164 ns     | 608 B     |
| Moq             | 131,905.01 ns | 1,370.306 ns | 1,214.741 ns | 29225 B   |
| NSubstitute     | 2,998.70 ns   | 17.801 ns    | 16.651 ns    | 9240 B    |
| FakeItEasy      | 3,491.08 ns   | 23.391 ns    | 20.735 ns    | 10538 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean         | Error      | StdDev     | Allocated |
| --------------- | ------------ | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 256.05 ns    | 0.507 ns   | 0.449 ns   | 2032 B    |
| Imposter        | 319.46 ns    | 2.512 ns   | 2.349 ns   | 2536 B    |
| Mockolate       | 173.95 ns    | 0.595 ns   | 0.528 ns   | 1032 B    |
| Moq             | 30,299.83 ns | 172.986 ns | 153.347 ns | 16273 B   |
| NSubstitute     | 5,696.35 ns  | 20.178 ns  | 17.887 ns  | 20652 B   |
| FakeItEasy      | 3,409.09 ns  | 20.010 ns  | 16.709 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-08T02:23:40.724Z*
