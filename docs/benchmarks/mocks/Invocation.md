# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-07** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 50.44 ns  | 6.346 ns   | 0.348 ns  | 101 B     |
| Imposter        | 12.92 ns  | 7.481 ns   | 0.410 ns  | 48 B      |
| Mockolate       | 24.86 ns  | 122.835 ns | 6.733 ns  | 56 B      |
| Moq             | 164.90 ns | 64.690 ns  | 3.546 ns  | 396 B     |
| NSubstitute     | 205.01 ns | 102.639 ns | 5.626 ns  | 309 B     |
| FakeItEasy      | 665.62 ns | 627.089 ns | 34.373 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 56.72 ns  | 109.422 ns | 5.998 ns  | 108 B     |
| Imposter        | 20.97 ns  | 11.631 ns  | 0.638 ns  | 48 B      |
| Mockolate       | 23.89 ns  | 3.900 ns   | 0.214 ns  | 56 B      |
| Moq             | 174.12 ns | 74.158 ns  | 4.065 ns  | 392 B     |
| NSubstitute     | 134.90 ns | 83.047 ns  | 4.552 ns  | 320 B     |
| FakeItEasy      | 196.37 ns | 236.486 ns | 12.963 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error      | StdDev   | Allocated |
| --------------- | --------- | ---------- | -------- | --------- |
| **TUnit.Mocks** | 40.40 ns  | 11.807 ns  | 0.647 ns | 98 B      |
| Imposter        | 12.51 ns  | 13.555 ns  | 0.743 ns | 48 B      |
| Mockolate       | 17.89 ns  | 48.979 ns  | 2.685 ns | 56 B      |
| Moq             | 130.25 ns | 47.012 ns  | 2.577 ns | 312 B     |
| NSubstitute     | 121.94 ns | 79.670 ns  | 4.367 ns | 288 B     |
| FakeItEasy      | 168.70 ns | 156.662 ns | 8.587 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-07T02:22:06.601Z*
