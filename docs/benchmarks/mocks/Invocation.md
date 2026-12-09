# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-09** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev   | Allocated |
| --------------- | --------- | ---------- | -------- | --------- |
| **TUnit.Mocks** | 85.76 ns  | 17.674 ns  | 0.969 ns | 101 B     |
| Imposter        | 29.56 ns  | 139.752 ns | 7.660 ns | 48 B      |
| Mockolate       | 22.73 ns  | 10.374 ns  | 0.569 ns | 56 B      |
| Moq             | 323.14 ns | 58.897 ns  | 3.228 ns | 396 B     |
| NSubstitute     | 224.75 ns | 34.770 ns  | 1.906 ns | 309 B     |
| FakeItEasy      | 830.02 ns | 91.909 ns  | 5.038 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error        | StdDev    | Allocated |
| --------------- | --------- | ------------ | --------- | --------- |
| **TUnit.Mocks** | 91.17 ns  | 23.361 ns    | 1.281 ns  | 108 B     |
| Imposter        | 20.11 ns  | 15.899 ns    | 0.871 ns  | 48 B      |
| Mockolate       | 24.45 ns  | 8.251 ns     | 0.452 ns  | 56 B      |
| Moq             | 385.65 ns | 1,102.508 ns | 60.432 ns | 392 B     |
| NSubstitute     | 225.47 ns | 51.156 ns    | 2.804 ns  | 320 B     |
| FakeItEasy      | 345.18 ns | 25.601 ns    | 1.403 ns  | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 67.74 ns  | 277.737 ns | 15.224 ns | 98 B      |
| Imposter        | 19.56 ns  | 16.496 ns  | 0.904 ns  | 48 B      |
| Mockolate       | 48.56 ns  | 10.731 ns  | 0.588 ns  | 56 B      |
| Moq             | 228.78 ns | 44.802 ns  | 2.456 ns  | 312 B     |
| NSubstitute     | 361.07 ns | 34.616 ns  | 1.897 ns  | 288 B     |
| FakeItEasy      | 252.18 ns | 31.664 ns  | 1.736 ns  | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-09T02:28:32.293Z*
