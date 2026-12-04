# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-04** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 47.64 ns  | 21.995 ns  | 1.206 ns  | 101 B     |
| Imposter        | 17.67 ns  | 5.362 ns   | 0.294 ns  | 48 B      |
| Mockolate       | 20.12 ns  | 15.989 ns  | 0.876 ns  | 56 B      |
| Moq             | 168.88 ns | 77.282 ns  | 4.236 ns  | 396 B     |
| NSubstitute     | 118.71 ns | 25.140 ns  | 1.378 ns  | 309 B     |
| FakeItEasy      | 518.74 ns | 947.822 ns | 51.953 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error        | StdDev    | Allocated |
| --------------- | --------- | ------------ | --------- | --------- |
| **TUnit.Mocks** | 49.40 ns  | 3.026 ns     | 0.166 ns  | 108 B     |
| Imposter        | 12.59 ns  | 0.271 ns     | 0.015 ns  | 48 B      |
| Mockolate       | 18.80 ns  | 84.603 ns    | 4.637 ns  | 56 B      |
| Moq             | 166.20 ns | 46.287 ns    | 2.537 ns  | 392 B     |
| NSubstitute     | 203.80 ns | 35.472 ns    | 1.944 ns  | 320 B     |
| FakeItEasy      | 267.75 ns | 1,240.721 ns | 68.008 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 39.46 ns  | 7.818 ns   | 0.429 ns  | 98 B      |
| Imposter        | 23.21 ns  | 200.071 ns | 10.967 ns | 48 B      |
| Mockolate       | 14.42 ns  | 5.670 ns   | 0.311 ns  | 56 B      |
| Moq             | 74.58 ns  | 29.638 ns  | 1.625 ns  | 312 B     |
| NSubstitute     | 121.52 ns | 35.160 ns  | 1.927 ns  | 344 B     |
| FakeItEasy      | 210.74 ns | 898.390 ns | 49.244 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-04T02:23:58.320Z*
