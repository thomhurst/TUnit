# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-24** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev   | Allocated |
| --------------- | --------- | ---------- | -------- | --------- |
| **TUnit.Mocks** | 47.15 ns  | 12.567 ns  | 0.689 ns | 101 B     |
| Imposter        | 14.65 ns  | 33.532 ns  | 1.838 ns | 48 B      |
| Mockolate       | 15.02 ns  | 21.162 ns  | 1.160 ns | 56 B      |
| Moq             | 158.33 ns | 120.168 ns | 6.587 ns | 396 B     |
| NSubstitute     | 250.61 ns | 28.305 ns  | 1.551 ns | 309 B     |
| FakeItEasy      | 611.88 ns | 27.631 ns  | 1.515 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 49.27 ns  | 4.029 ns  | 0.221 ns | 108 B     |
| Imposter        | 18.15 ns  | 15.920 ns | 0.873 ns | 48 B      |
| Mockolate       | 15.66 ns  | 65.167 ns | 3.572 ns | 56 B      |
| Moq             | 157.86 ns | 70.744 ns | 3.878 ns | 392 B     |
| NSubstitute     | 138.81 ns | 63.613 ns | 3.487 ns | 320 B     |
| FakeItEasy      | 190.24 ns | 40.748 ns | 2.234 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 40.16 ns  | 7.137 ns  | 0.391 ns | 98 B      |
| Imposter        | 12.65 ns  | 12.652 ns | 0.693 ns | 48 B      |
| Mockolate       | 16.03 ns  | 8.258 ns  | 0.453 ns | 56 B      |
| Moq             | 87.24 ns  | 39.053 ns | 2.141 ns | 312 B     |
| NSubstitute     | 109.16 ns | 17.171 ns | 0.941 ns | 288 B     |
| FakeItEasy      | 170.48 ns | 61.608 ns | 3.377 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-24T02:20:00.069Z*
