# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-16** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev   | Allocated |
| --------------- | --------- | ---------- | -------- | --------- |
| **TUnit.Mocks** | 63.51 ns  | 128.922 ns | 7.067 ns | 101 B     |
| Imposter        | 21.20 ns  | 9.547 ns   | 0.523 ns | 48 B      |
| Mockolate       | 16.78 ns  | 4.981 ns   | 0.273 ns | 56 B      |
| Moq             | 205.54 ns | 25.903 ns  | 1.420 ns | 396 B     |
| NSubstitute     | 153.59 ns | 27.061 ns  | 1.483 ns | 309 B     |
| FakeItEasy      | 246.97 ns | 52.964 ns  | 2.903 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error      | StdDev   | Allocated |
| --------------- | --------- | ---------- | -------- | --------- |
| **TUnit.Mocks** | 57.07 ns  | 9.082 ns   | 0.498 ns | 108 B     |
| Imposter        | 15.21 ns  | 12.377 ns  | 0.678 ns | 48 B      |
| Mockolate       | 17.86 ns  | 9.588 ns   | 0.526 ns | 56 B      |
| Moq             | 200.92 ns | 33.986 ns  | 1.863 ns | 392 B     |
| NSubstitute     | 153.34 ns | 14.079 ns  | 0.772 ns | 320 B     |
| FakeItEasy      | 349.87 ns | 127.118 ns | 6.968 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 48.44 ns  | 11.567 ns | 0.634 ns | 98 B      |
| Imposter        | 20.56 ns  | 17.563 ns | 0.963 ns | 48 B      |
| Mockolate       | 18.34 ns  | 16.659 ns | 0.913 ns | 56 B      |
| Moq             | 101.70 ns | 62.191 ns | 3.409 ns | 312 B     |
| NSubstitute     | 152.46 ns | 20.651 ns | 1.132 ns | 344 B     |
| FakeItEasy      | 206.84 ns | 12.074 ns | 0.662 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-16T02:20:13.572Z*
