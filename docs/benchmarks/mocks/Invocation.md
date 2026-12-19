# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-19** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 81.18 ns  | 6.377 ns  | 0.350 ns | 101 B     |
| Imposter        | 23.84 ns  | 99.261 ns | 5.441 ns | 48 B      |
| Mockolate       | 23.56 ns  | 11.038 ns | 0.605 ns | 56 B      |
| Moq             | 283.17 ns | 32.020 ns | 1.755 ns | 396 B     |
| NSubstitute     | 217.13 ns | 25.967 ns | 1.423 ns | 309 B     |
| FakeItEasy      | 358.58 ns | 53.601 ns | 2.938 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error        | StdDev    | Allocated |
| --------------- | --------- | ------------ | --------- | --------- |
| **TUnit.Mocks** | 83.20 ns  | 10.917 ns    | 0.598 ns  | 108 B     |
| Imposter        | 21.39 ns  | 21.317 ns    | 1.168 ns  | 48 B      |
| Mockolate       | 23.78 ns  | 8.028 ns     | 0.440 ns  | 56 B      |
| Moq             | 274.27 ns | 129.066 ns   | 7.075 ns  | 392 B     |
| NSubstitute     | 234.52 ns | 11.581 ns    | 0.635 ns  | 376 B     |
| FakeItEasy      | 395.63 ns | 1,809.582 ns | 99.189 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 69.05 ns  | 5.207 ns  | 0.285 ns | 98 B      |
| Imposter        | 30.33 ns  | 11.015 ns | 0.604 ns | 48 B      |
| Mockolate       | 40.43 ns  | 26.560 ns | 1.456 ns | 56 B      |
| Moq             | 131.06 ns | 41.376 ns | 2.268 ns | 312 B     |
| NSubstitute     | 181.42 ns | 24.424 ns | 1.339 ns | 288 B     |
| FakeItEasy      | 272.47 ns | 43.585 ns | 2.389 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-19T02:23:47.089Z*
