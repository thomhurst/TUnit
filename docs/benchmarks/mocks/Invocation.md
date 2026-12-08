# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-08** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 43.34 ns  | 2.760 ns   | 0.151 ns  | 101 B     |
| Imposter        | 15.81 ns  | 3.074 ns   | 0.168 ns  | 48 B      |
| Mockolate       | 17.89 ns  | 6.410 ns   | 0.351 ns  | 56 B      |
| Moq             | 258.11 ns | 38.428 ns  | 2.106 ns  | 396 B     |
| NSubstitute     | 177.29 ns | 39.602 ns  | 2.171 ns  | 309 B     |
| FakeItEasy      | 724.86 ns | 393.405 ns | 21.564 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 44.63 ns  | 15.843 ns | 0.868 ns | 108 B     |
| Imposter        | 17.70 ns  | 13.228 ns | 0.725 ns | 48 B      |
| Mockolate       | 17.95 ns  | 1.677 ns  | 0.092 ns | 56 B      |
| Moq             | 254.43 ns | 29.891 ns | 1.638 ns | 392 B     |
| NSubstitute     | 188.76 ns | 47.914 ns | 2.626 ns | 320 B     |
| FakeItEasy      | 262.54 ns | 77.769 ns | 4.263 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 39.35 ns  | 13.004 ns  | 0.713 ns  | 98 B      |
| Imposter        | 15.55 ns  | 8.753 ns   | 0.480 ns  | 48 B      |
| Mockolate       | 21.14 ns  | 8.876 ns   | 0.487 ns  | 56 B      |
| Moq             | 100.61 ns | 20.518 ns  | 1.125 ns  | 312 B     |
| NSubstitute     | 162.47 ns | 12.447 ns  | 0.682 ns  | 288 B     |
| FakeItEasy      | 226.40 ns | 667.876 ns | 36.609 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-08T02:23:40.724Z*
