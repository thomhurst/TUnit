# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-21** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev   | Allocated |
| --------------- | --------- | ---------- | -------- | --------- |
| **TUnit.Mocks** | 54.30 ns  | 58.079 ns  | 3.183 ns | 101 B     |
| Imposter        | 13.15 ns  | 13.605 ns  | 0.746 ns | 48 B      |
| Mockolate       | 13.59 ns  | 8.792 ns   | 0.482 ns | 56 B      |
| Moq             | 155.09 ns | 25.636 ns  | 1.405 ns | 396 B     |
| NSubstitute     | 122.71 ns | 27.654 ns  | 1.516 ns | 309 B     |
| FakeItEasy      | 482.21 ns | 116.788 ns | 6.402 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 51.33 ns  | 4.704 ns  | 0.258 ns | 108 B     |
| Imposter        | 13.09 ns  | 2.285 ns  | 0.125 ns | 48 B      |
| Mockolate       | 19.04 ns  | 88.500 ns | 4.851 ns | 56 B      |
| Moq             | 160.23 ns | 57.602 ns | 3.157 ns | 392 B     |
| NSubstitute     | 206.81 ns | 33.886 ns | 1.857 ns | 320 B     |
| FakeItEasy      | 187.79 ns | 74.759 ns | 4.098 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 40.31 ns  | 13.332 ns | 0.731 ns | 98 B      |
| Imposter        | 15.81 ns  | 66.453 ns | 3.643 ns | 48 B      |
| Mockolate       | 14.76 ns  | 0.648 ns  | 0.036 ns | 56 B      |
| Moq             | 76.03 ns  | 20.382 ns | 1.117 ns | 312 B     |
| NSubstitute     | 127.01 ns | 23.901 ns | 1.310 ns | 344 B     |
| FakeItEasy      | 147.18 ns | 34.223 ns | 1.876 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-21T02:21:43.398Z*
