# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-13** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 90.01 ns  | 273.412 ns | 14.987 ns | 101 B     |
| Imposter        | 21.11 ns  | 16.023 ns  | 0.878 ns  | 48 B      |
| Mockolate       | 23.46 ns  | 11.104 ns  | 0.609 ns  | 56 B      |
| Moq             | 282.98 ns | 51.107 ns  | 2.801 ns  | 396 B     |
| NSubstitute     | 366.61 ns | 77.307 ns  | 4.237 ns  | 309 B     |
| FakeItEasy      | 368.86 ns | 17.562 ns  | 0.963 ns  | 981 B     |

<!-- -->

***

| Library         | Mean      | Error      | StdDev   | Allocated |
| --------------- | --------- | ---------- | -------- | --------- |
| **TUnit.Mocks** | 83.98 ns  | 30.754 ns  | 1.686 ns | 108 B     |
| Imposter        | 21.55 ns  | 24.069 ns  | 1.319 ns | 48 B      |
| Mockolate       | 32.02 ns  | 134.829 ns | 7.390 ns | 56 B      |
| Moq             | 281.14 ns | 80.381 ns  | 4.406 ns | 392 B     |
| NSubstitute     | 224.47 ns | 70.937 ns  | 3.888 ns | 320 B     |
| FakeItEasy      | 367.39 ns | 76.394 ns  | 4.187 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error      | StdDev   | Allocated |
| --------------- | --------- | ---------- | -------- | --------- |
| **TUnit.Mocks** | 68.74 ns  | 13.491 ns  | 0.740 ns | 98 B      |
| Imposter        | 19.99 ns  | 9.026 ns   | 0.495 ns | 48 B      |
| Mockolate       | 25.92 ns  | 23.436 ns  | 1.285 ns | 56 B      |
| Moq             | 139.32 ns | 101.144 ns | 5.544 ns | 312 B     |
| NSubstitute     | 186.38 ns | 38.620 ns  | 2.117 ns | 288 B     |
| FakeItEasy      | 294.56 ns | 9.059 ns   | 0.497 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-13T02:24:24.628Z*
