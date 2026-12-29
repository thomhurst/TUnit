# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-29** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 55.65 ns  | 18.309 ns | 1.004 ns | 101 B     |
| Imposter        | 15.47 ns  | 14.000 ns | 0.767 ns | 48 B      |
| Mockolate       | 16.20 ns  | 0.663 ns  | 0.036 ns | 56 B      |
| Moq             | 308.25 ns | 26.669 ns | 1.462 ns | 396 B     |
| NSubstitute     | 161.15 ns | 17.408 ns | 0.954 ns | 365 B     |
| FakeItEasy      | 235.75 ns | 53.065 ns | 2.909 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error      | StdDev   | Allocated |
| --------------- | --------- | ---------- | -------- | --------- |
| **TUnit.Mocks** | 72.31 ns  | 34.768 ns  | 1.906 ns | 108 B     |
| Imposter        | 21.45 ns  | 0.821 ns   | 0.045 ns | 48 B      |
| Mockolate       | 17.46 ns  | 14.587 ns  | 0.800 ns | 56 B      |
| Moq             | 198.11 ns | 50.491 ns  | 2.768 ns | 392 B     |
| NSubstitute     | 149.34 ns | 20.082 ns  | 1.101 ns | 320 B     |
| FakeItEasy      | 239.36 ns | 104.380 ns | 5.721 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 46.79 ns  | 12.433 ns | 0.682 ns | 98 B      |
| Imposter        | 20.51 ns  | 5.491 ns  | 0.301 ns | 48 B      |
| Mockolate       | 18.50 ns  | 6.128 ns  | 0.336 ns | 56 B      |
| Moq             | 95.06 ns  | 46.773 ns | 2.564 ns | 312 B     |
| NSubstitute     | 139.49 ns | 33.903 ns | 1.858 ns | 344 B     |
| FakeItEasy      | 198.08 ns | 59.082 ns | 3.239 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-29T02:26:01.462Z*
