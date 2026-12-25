# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-25** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 365.8 ns     | 2.58 ns   | 2.29 ns   | 1216 B    |
| Imposter        | 244.4 ns     | 1.26 ns   | 1.18 ns   | 848 B     |
| Mockolate       | 234.1 ns     | 1.64 ns   | 1.53 ns   | 848 B     |
| Moq             | 121,783.1 ns | 790.39 ns | 700.66 ns | 13573 B   |
| NSubstitute     | 4,715.8 ns   | 23.04 ns  | 20.43 ns  | 8008 B    |
| FakeItEasy      | 4,669.8 ns   | 22.59 ns  | 18.86 ns  | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 494.8 ns     | 5.82 ns     | 5.44 ns     | 1400 B    |
| Imposter        | 276.0 ns     | 1.27 ns     | 0.99 ns     | 896 B     |
| Mockolate       | 270.3 ns     | 2.72 ns     | 2.54 ns     | 912 B     |
| Moq             | 128,357.6 ns | 1,366.28 ns | 1,211.17 ns | 13987 B   |
| NSubstitute     | 5,509.6 ns   | 32.28 ns    | 26.95 ns    | 8584 B    |
| FakeItEasy      | 5,889.8 ns   | 25.95 ns    | 24.27 ns    | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-25T02:19:46.868Z*
