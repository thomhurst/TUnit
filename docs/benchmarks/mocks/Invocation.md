# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-01** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error        | StdDev    | Allocated |
| --------------- | --------- | ------------ | --------- | --------- |
| **TUnit.Mocks** | 54.28 ns  | 248.615 ns   | 13.627 ns | 101 B     |
| Imposter        | 16.92 ns  | 3.810 ns     | 0.209 ns  | 48 B      |
| Mockolate       | 28.77 ns  | 8.989 ns     | 0.493 ns  | 56 B      |
| Moq             | 259.67 ns | 37.399 ns    | 2.050 ns  | 396 B     |
| NSubstitute     | 206.25 ns | 73.879 ns    | 4.050 ns  | 365 B     |
| FakeItEasy      | 821.16 ns | 1,319.459 ns | 72.324 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error      | StdDev   | Allocated |
| --------------- | --------- | ---------- | -------- | --------- |
| **TUnit.Mocks** | 44.77 ns  | 7.260 ns   | 0.398 ns | 108 B     |
| Imposter        | 16.93 ns  | 15.845 ns  | 0.869 ns | 48 B      |
| Mockolate       | 18.65 ns  | 19.399 ns  | 1.063 ns | 56 B      |
| Moq             | 247.06 ns | 109.266 ns | 5.989 ns | 392 B     |
| NSubstitute     | 191.03 ns | 24.720 ns  | 1.355 ns | 320 B     |
| FakeItEasy      | 264.82 ns | 38.329 ns  | 2.101 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 39.80 ns  | 14.654 ns | 0.803 ns | 98 B      |
| Imposter        | 15.00 ns  | 10.160 ns | 0.557 ns | 48 B      |
| Mockolate       | 21.37 ns  | 22.103 ns | 1.212 ns | 56 B      |
| Moq             | 165.43 ns | 17.953 ns | 0.984 ns | 312 B     |
| NSubstitute     | 163.40 ns | 26.297 ns | 1.441 ns | 288 B     |
| FakeItEasy      | 213.95 ns | 43.947 ns | 2.409 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-01T02:25:53.443Z*
