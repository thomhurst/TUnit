# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-31** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 55.73 ns  | 8.236 ns   | 0.451 ns  | 101 B     |
| Imposter        | 14.94 ns  | 6.376 ns   | 0.349 ns  | 48 B      |
| Mockolate       | 24.63 ns  | 19.317 ns  | 1.059 ns  | 56 B      |
| Moq             | 221.54 ns | 815.606 ns | 44.706 ns | 396 B     |
| NSubstitute     | 148.66 ns | 11.834 ns  | 0.649 ns  | 309 B     |
| FakeItEasy      | 234.33 ns | 5.489 ns   | 0.301 ns  | 981 B     |

<!-- -->

***

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 56.88 ns  | 9.159 ns  | 0.502 ns | 108 B     |
| Imposter        | 14.75 ns  | 1.674 ns  | 0.092 ns | 48 B      |
| Mockolate       | 17.67 ns  | 12.242 ns | 0.671 ns | 56 B      |
| Moq             | 202.90 ns | 81.827 ns | 4.485 ns | 392 B     |
| NSubstitute     | 266.89 ns | 37.841 ns | 2.074 ns | 376 B     |
| FakeItEasy      | 236.64 ns | 25.315 ns | 1.388 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 61.12 ns  | 48.259 ns | 2.645 ns | 98 B      |
| Imposter        | 13.83 ns  | 1.100 ns  | 0.060 ns | 48 B      |
| Mockolate       | 18.07 ns  | 5.201 ns  | 0.285 ns | 56 B      |
| Moq             | 93.00 ns  | 33.836 ns | 1.855 ns | 312 B     |
| NSubstitute     | 127.20 ns | 15.928 ns | 0.873 ns | 288 B     |
| FakeItEasy      | 199.56 ns | 21.561 ns | 1.182 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-31T02:20:01.515Z*
