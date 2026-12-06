# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-06** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 59.53 ns  | 71.882 ns | 3.940 ns | 101 B     |
| Imposter        | 15.42 ns  | 17.397 ns | 0.954 ns | 48 B      |
| Mockolate       | 18.03 ns  | 4.988 ns  | 0.273 ns | 56 B      |
| Moq             | 309.59 ns | 35.714 ns | 1.958 ns | 396 B     |
| NSubstitute     | 146.69 ns | 14.006 ns | 0.768 ns | 309 B     |
| FakeItEasy      | 237.45 ns | 36.055 ns | 1.976 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 56.48 ns  | 10.923 ns | 0.599 ns | 108 B     |
| Imposter        | 21.40 ns  | 22.412 ns | 1.228 ns | 48 B      |
| Mockolate       | 17.52 ns  | 12.004 ns | 0.658 ns | 56 B      |
| Moq             | 194.39 ns | 62.395 ns | 3.420 ns | 392 B     |
| NSubstitute     | 152.86 ns | 24.045 ns | 1.318 ns | 320 B     |
| FakeItEasy      | 236.14 ns | 25.119 ns | 1.377 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 48.26 ns  | 0.859 ns  | 0.047 ns | 98 B      |
| Imposter        | 14.18 ns  | 5.129 ns  | 0.281 ns | 48 B      |
| Mockolate       | 18.16 ns  | 1.888 ns  | 0.103 ns | 56 B      |
| Moq             | 98.47 ns  | 22.881 ns | 1.254 ns | 312 B     |
| NSubstitute     | 125.95 ns | 12.219 ns | 0.670 ns | 288 B     |
| FakeItEasy      | 200.40 ns | 13.925 ns | 0.763 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-06T02:21:14.180Z*
