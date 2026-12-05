# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-05** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error        | StdDev    | Allocated |
| --------------- | --------- | ------------ | --------- | --------- |
| **TUnit.Mocks** | 42.60 ns  | 6.715 ns     | 0.368 ns  | 101 B     |
| Imposter        | 16.30 ns  | 9.934 ns     | 0.545 ns  | 48 B      |
| Mockolate       | 17.52 ns  | 4.277 ns     | 0.234 ns  | 56 B      |
| Moq             | 248.39 ns | 38.122 ns    | 2.090 ns  | 396 B     |
| NSubstitute     | 177.31 ns | 22.376 ns    | 1.227 ns  | 309 B     |
| FakeItEasy      | 718.10 ns | 1,738.510 ns | 95.294 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error        | StdDev     | Allocated |
| --------------- | --------- | ------------ | ---------- | --------- |
| **TUnit.Mocks** | 44.58 ns  | 8.221 ns     | 0.451 ns   | 108 B     |
| Imposter        | 25.97 ns  | 9.583 ns     | 0.525 ns   | 48 B      |
| Mockolate       | 18.31 ns  | 4.185 ns     | 0.229 ns   | 56 B      |
| Moq             | 413.33 ns | 87.004 ns    | 4.769 ns   | 392 B     |
| NSubstitute     | 199.89 ns | 20.724 ns    | 1.136 ns   | 320 B     |
| FakeItEasy      | 364.67 ns | 2,437.145 ns | 133.588 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 59.15 ns  | 12.981 ns | 0.712 ns | 98 B      |
| Imposter        | 15.14 ns  | 10.765 ns | 0.590 ns | 48 B      |
| Mockolate       | 20.04 ns  | 10.219 ns | 0.560 ns | 56 B      |
| Moq             | 99.75 ns  | 40.482 ns | 2.219 ns | 312 B     |
| NSubstitute     | 250.72 ns | 48.114 ns | 2.637 ns | 288 B     |
| FakeItEasy      | 200.06 ns | 49.153 ns | 2.694 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-05T02:21:06.912Z*
