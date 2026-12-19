# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-19** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 298.6 ns    | 4.86 ns   | 5.78 ns   | 1216 B    |
| Imposter        | 229.4 ns    | 4.55 ns   | 6.68 ns   | 848 B     |
| Mockolate       | 199.2 ns    | 2.61 ns   | 2.44 ns   | 848 B     |
| Moq             | 35,747.3 ns | 257.39 ns | 240.77 ns | 13564 B   |
| NSubstitute     | 3,568.0 ns  | 60.31 ns  | 56.42 ns  | 8008 B    |
| FakeItEasy      | 3,096.6 ns  | 51.16 ns  | 47.86 ns  | 7542 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 414.5 ns    | 3.58 ns   | 3.34 ns   | 1400 B    |
| Imposter        | 247.9 ns    | 3.76 ns   | 3.52 ns   | 896 B     |
| Mockolate       | 224.0 ns    | 4.18 ns   | 3.91 ns   | 912 B     |
| Moq             | 38,021.9 ns | 136.08 ns | 120.63 ns | 13980 B   |
| NSubstitute     | 3,831.0 ns  | 59.48 ns  | 55.64 ns  | 8584 B    |
| FakeItEasy      | 4,079.2 ns  | 65.30 ns  | 61.08 ns  | 9758 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-19T02:23:47.089Z*
