# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-18** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error        | StdDev    | Allocated |
| --------------- | --------- | ------------ | --------- | --------- |
| **TUnit.Mocks** | 87.51 ns  | 13.988 ns    | 0.767 ns  | 101 B     |
| Imposter        | 19.38 ns  | 10.824 ns    | 0.593 ns  | 48 B      |
| Mockolate       | 25.33 ns  | 53.339 ns    | 2.924 ns  | 56 B      |
| Moq             | 370.10 ns | 1,604.770 ns | 87.963 ns | 396 B     |
| NSubstitute     | 219.32 ns | 43.605 ns    | 2.390 ns  | 309 B     |
| FakeItEasy      | 886.77 ns | 1,500.835 ns | 82.266 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 92.42 ns  | 7.767 ns  | 0.426 ns | 108 B     |
| Imposter        | 20.45 ns  | 15.907 ns | 0.872 ns | 48 B      |
| Mockolate       | 24.14 ns  | 15.833 ns | 0.868 ns | 56 B      |
| Moq             | 325.14 ns | 18.442 ns | 1.011 ns | 392 B     |
| NSubstitute     | 266.10 ns | 43.751 ns | 2.398 ns | 376 B     |
| FakeItEasy      | 334.17 ns | 6.371 ns  | 0.349 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error        | StdDev    | Allocated |
| --------------- | --------- | ------------ | --------- | --------- |
| **TUnit.Mocks** | 53.53 ns  | 23.739 ns    | 1.301 ns  | 98 B      |
| Imposter        | 19.10 ns  | 16.742 ns    | 0.918 ns  | 48 B      |
| Mockolate       | 53.58 ns  | 24.887 ns    | 1.364 ns  | 56 B      |
| Moq             | 225.16 ns | 29.229 ns    | 1.602 ns  | 312 B     |
| NSubstitute     | 253.36 ns | 1,710.928 ns | 93.782 ns | 288 B     |
| FakeItEasy      | 258.95 ns | 75.377 ns    | 4.132 ns  | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-18T02:21:10.858Z*
