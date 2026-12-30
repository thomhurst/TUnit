# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-30** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 53.22 ns  | 16.420 ns  | 0.900 ns  | 101 B     |
| Imposter        | 12.73 ns  | 1.259 ns   | 0.069 ns  | 48 B      |
| Mockolate       | 14.25 ns  | 11.298 ns  | 0.619 ns  | 56 B      |
| Moq             | 165.07 ns | 19.367 ns  | 1.062 ns  | 396 B     |
| NSubstitute     | 130.72 ns | 7.098 ns   | 0.389 ns  | 309 B     |
| FakeItEasy      | 521.77 ns | 337.824 ns | 18.517 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 53.05 ns  | 7.376 ns  | 0.404 ns | 108 B     |
| Imposter        | 15.16 ns  | 53.782 ns | 2.948 ns | 48 B      |
| Mockolate       | 14.69 ns  | 10.075 ns | 0.552 ns | 56 B      |
| Moq             | 167.54 ns | 15.220 ns | 0.834 ns | 392 B     |
| NSubstitute     | 132.17 ns | 85.765 ns | 4.701 ns | 320 B     |
| FakeItEasy      | 229.77 ns | 48.623 ns | 2.665 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 52.22 ns  | 30.294 ns  | 1.661 ns  | 98 B      |
| Imposter        | 17.60 ns  | 4.318 ns   | 0.237 ns  | 48 B      |
| Mockolate       | 15.47 ns  | 14.067 ns  | 0.771 ns  | 56 B      |
| Moq             | 79.33 ns  | 41.230 ns  | 2.260 ns  | 312 B     |
| NSubstitute     | 116.68 ns | 26.638 ns  | 1.460 ns  | 288 B     |
| FakeItEasy      | 174.34 ns | 453.128 ns | 24.837 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-30T02:19:23.348Z*
