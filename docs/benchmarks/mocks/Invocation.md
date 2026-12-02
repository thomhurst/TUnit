# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-02** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev   | Allocated |
| --------------- | --------- | ---------- | -------- | --------- |
| **TUnit.Mocks** | 47.68 ns  | 20.039 ns  | 1.098 ns | 101 B     |
| Imposter        | 12.11 ns  | 1.646 ns   | 0.090 ns | 48 B      |
| Mockolate       | 17.58 ns  | 70.532 ns  | 3.866 ns | 56 B      |
| Moq             | 153.32 ns | 8.358 ns   | 0.458 ns | 396 B     |
| NSubstitute     | 134.50 ns | 9.269 ns   | 0.508 ns | 365 B     |
| FakeItEasy      | 458.06 ns | 166.341 ns | 9.118 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error      | StdDev   | Allocated |
| --------------- | --------- | ---------- | -------- | --------- |
| **TUnit.Mocks** | 55.48 ns  | 3.847 ns   | 0.211 ns | 108 B     |
| Imposter        | 12.38 ns  | 1.460 ns   | 0.080 ns | 48 B      |
| Mockolate       | 19.69 ns  | 64.732 ns  | 3.548 ns | 56 B      |
| Moq             | 152.82 ns | 142.999 ns | 7.838 ns | 392 B     |
| NSubstitute     | 135.04 ns | 17.066 ns  | 0.935 ns | 376 B     |
| FakeItEasy      | 186.36 ns | 38.821 ns  | 2.128 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 39.16 ns  | 10.077 ns | 0.552 ns | 98 B      |
| Imposter        | 11.85 ns  | 10.027 ns | 0.550 ns | 48 B      |
| Mockolate       | 22.49 ns  | 2.768 ns  | 0.152 ns | 56 B      |
| Moq             | 74.57 ns  | 6.016 ns  | 0.330 ns | 312 B     |
| NSubstitute     | 104.57 ns | 47.480 ns | 2.603 ns | 288 B     |
| FakeItEasy      | 151.39 ns | 33.944 ns | 1.861 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-02T02:27:12.716Z*
