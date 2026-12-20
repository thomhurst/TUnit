# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-20** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 56.54 ns  | 7.707 ns  | 0.422 ns | 101 B     |
| Imposter        | 20.50 ns  | 4.043 ns  | 0.222 ns | 48 B      |
| Mockolate       | 25.60 ns  | 5.278 ns  | 0.289 ns | 56 B      |
| Moq             | 191.94 ns | 2.850 ns  | 0.156 ns | 396 B     |
| NSubstitute     | 143.54 ns | 6.362 ns  | 0.349 ns | 309 B     |
| FakeItEasy      | 238.60 ns | 46.136 ns | 2.529 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 56.93 ns  | 6.837 ns   | 0.375 ns  | 108 B     |
| Imposter        | 14.77 ns  | 1.524 ns   | 0.084 ns  | 48 B      |
| Mockolate       | 17.09 ns  | 0.738 ns   | 0.040 ns  | 56 B      |
| Moq             | 200.96 ns | 44.849 ns  | 2.458 ns  | 392 B     |
| NSubstitute     | 180.74 ns | 693.329 ns | 38.004 ns | 320 B     |
| FakeItEasy      | 246.93 ns | 66.599 ns  | 3.651 ns  | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 48.00 ns  | 6.443 ns  | 0.353 ns | 98 B      |
| Imposter        | 21.00 ns  | 5.568 ns  | 0.305 ns | 48 B      |
| Mockolate       | 19.61 ns  | 10.223 ns | 0.560 ns | 56 B      |
| Moq             | 102.07 ns | 5.036 ns  | 0.276 ns | 312 B     |
| NSubstitute     | 211.08 ns | 10.652 ns | 0.584 ns | 288 B     |
| FakeItEasy      | 197.45 ns | 38.747 ns | 2.124 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-20T02:49:41.584Z*
