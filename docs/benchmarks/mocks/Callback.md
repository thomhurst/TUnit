# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-10** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 360.5 ns     | 2.74 ns     | 2.56 ns     | 1216 B    |
| Imposter        | 247.0 ns     | 2.75 ns     | 2.43 ns     | 848 B     |
| Mockolate       | 233.4 ns     | 1.35 ns     | 1.19 ns     | 848 B     |
| Moq             | 117,352.1 ns | 1,121.02 ns | 1,048.61 ns | 13573 B   |
| NSubstitute     | 4,769.1 ns   | 19.56 ns    | 15.27 ns    | 8008 B    |
| FakeItEasy      | 4,614.8 ns   | 36.05 ns    | 33.72 ns    | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 485.2 ns     | 5.04 ns   | 4.71 ns   | 1400 B    |
| Imposter        | 278.3 ns     | 2.60 ns   | 2.43 ns   | 896 B     |
| Mockolate       | 276.8 ns     | 2.14 ns   | 2.00 ns   | 912 B     |
| Moq             | 125,579.1 ns | 828.04 ns | 734.04 ns | 13987 B   |
| NSubstitute     | 5,388.8 ns   | 41.13 ns  | 38.47 ns  | 8584 B    |
| FakeItEasy      | 5,884.4 ns   | 72.44 ns  | 67.76 ns  | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-10T02:24:46.224Z*
