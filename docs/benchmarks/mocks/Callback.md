# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-20** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 409.5 ns     | 3.10 ns   | 2.75 ns   | 1216 B    |
| Imposter        | 283.9 ns     | 2.94 ns   | 2.46 ns   | 848 B     |
| Mockolate       | 292.0 ns     | 1.93 ns   | 1.80 ns   | 848 B     |
| Moq             | 122,939.7 ns | 767.46 ns | 640.86 ns | 13573 B   |
| NSubstitute     | 5,101.9 ns   | 16.32 ns  | 13.63 ns  | 8008 B    |
| FakeItEasy      | 5,258.9 ns   | 64.20 ns  | 60.06 ns  | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 576.5 ns     | 4.47 ns   | 4.18 ns   | 1400 B    |
| Imposter        | 311.1 ns     | 1.66 ns   | 1.47 ns   | 896 B     |
| Mockolate       | 313.0 ns     | 3.44 ns   | 3.22 ns   | 912 B     |
| Moq             | 131,102.0 ns | 809.42 ns | 757.14 ns | 13987 B   |
| NSubstitute     | 5,923.1 ns   | 38.94 ns  | 36.43 ns  | 8584 B    |
| FakeItEasy      | 6,485.5 ns   | 58.18 ns  | 54.42 ns  | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-20T02:49:41.584Z*
