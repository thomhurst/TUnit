# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-12** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 59.19 ns  | 17.032 ns  | 0.934 ns  | 101 B     |
| Imposter        | 19.82 ns  | 6.725 ns   | 0.369 ns  | 48 B      |
| Mockolate       | 22.80 ns  | 9.028 ns   | 0.495 ns  | 56 B      |
| Moq             | 325.10 ns | 22.744 ns  | 1.247 ns  | 396 B     |
| NSubstitute     | 231.50 ns | 16.905 ns  | 0.927 ns  | 309 B     |
| FakeItEasy      | 919.92 ns | 711.900 ns | 39.022 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 89.65 ns  | 22.052 ns  | 1.209 ns  | 108 B     |
| Imposter        | 34.71 ns  | 19.642 ns  | 1.077 ns  | 48 B      |
| Mockolate       | 25.57 ns  | 40.163 ns  | 2.201 ns  | 56 B      |
| Moq             | 342.12 ns | 93.445 ns  | 5.122 ns  | 392 B     |
| NSubstitute     | 307.40 ns | 41.343 ns  | 2.266 ns  | 376 B     |
| FakeItEasy      | 375.48 ns | 248.155 ns | 13.602 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 54.29 ns  | 5.193 ns  | 0.285 ns | 98 B      |
| Imposter        | 20.51 ns  | 10.444 ns | 0.572 ns | 48 B      |
| Mockolate       | 48.13 ns  | 18.872 ns | 1.034 ns | 56 B      |
| Moq             | 135.80 ns | 27.524 ns | 1.509 ns | 312 B     |
| NSubstitute     | 214.10 ns | 27.165 ns | 1.489 ns | 288 B     |
| FakeItEasy      | 273.30 ns | 78.141 ns | 4.283 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-12T02:21:56.578Z*
