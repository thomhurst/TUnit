# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-26** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 50.84 ns  | 26.108 ns  | 1.431 ns  | 101 B     |
| Imposter        | 18.41 ns  | 9.991 ns   | 0.548 ns  | 48 B      |
| Mockolate       | 13.37 ns  | 2.018 ns   | 0.111 ns  | 56 B      |
| Moq             | 164.15 ns | 59.894 ns  | 3.283 ns  | 396 B     |
| NSubstitute     | 203.07 ns | 915.711 ns | 50.193 ns | 365 B     |
| FakeItEasy      | 518.93 ns | 342.883 ns | 18.795 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 51.66 ns  | 63.060 ns | 3.457 ns | 108 B     |
| Imposter        | 13.35 ns  | 12.496 ns | 0.685 ns | 48 B      |
| Mockolate       | 14.52 ns  | 10.117 ns | 0.555 ns | 56 B      |
| Moq             | 163.46 ns | 54.942 ns | 3.012 ns | 392 B     |
| NSubstitute     | 160.17 ns | 9.312 ns  | 0.510 ns | 376 B     |
| FakeItEasy      | 211.10 ns | 63.125 ns | 3.460 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error      | StdDev   | Allocated |
| --------------- | --------- | ---------- | -------- | --------- |
| **TUnit.Mocks** | 42.21 ns  | 6.271 ns   | 0.344 ns | 98 B      |
| Imposter        | 18.53 ns  | 11.976 ns  | 0.656 ns | 48 B      |
| Mockolate       | 15.78 ns  | 10.674 ns  | 0.585 ns | 56 B      |
| Moq             | 115.07 ns | 152.852 ns | 8.378 ns | 312 B     |
| NSubstitute     | 125.74 ns | 57.193 ns  | 3.135 ns | 288 B     |
| FakeItEasy      | 164.10 ns | 16.149 ns  | 0.885 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-26T02:20:13.965Z*
