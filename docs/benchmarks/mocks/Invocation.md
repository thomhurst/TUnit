# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-11-29** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 51.19 ns  | 84.076 ns | 4.608 ns | 101 B     |
| Imposter        | 12.29 ns  | 4.943 ns  | 0.271 ns | 48 B      |
| Mockolate       | 13.33 ns  | 5.166 ns  | 0.283 ns | 56 B      |
| Moq             | 264.04 ns | 83.366 ns | 4.570 ns | 396 B     |
| NSubstitute     | 191.01 ns | 9.169 ns  | 0.503 ns | 309 B     |
| FakeItEasy      | 469.39 ns | 81.963 ns | 4.493 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 49.18 ns  | 14.744 ns | 0.808 ns | 108 B     |
| Imposter        | 17.48 ns  | 5.220 ns  | 0.286 ns | 48 B      |
| Mockolate       | 21.90 ns  | 5.608 ns  | 0.307 ns | 56 B      |
| Moq             | 155.04 ns | 53.878 ns | 2.953 ns | 392 B     |
| NSubstitute     | 148.83 ns | 14.622 ns | 0.801 ns | 376 B     |
| FakeItEasy      | 287.05 ns | 48.960 ns | 2.684 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 49.62 ns  | 3.927 ns  | 0.215 ns | 98 B      |
| Imposter        | 16.64 ns  | 1.195 ns  | 0.066 ns | 48 B      |
| Mockolate       | 15.29 ns  | 25.008 ns | 1.371 ns | 56 B      |
| Moq             | 72.83 ns  | 9.086 ns  | 0.498 ns | 312 B     |
| NSubstitute     | 166.16 ns | 88.796 ns | 4.867 ns | 288 B     |
| FakeItEasy      | 149.85 ns | 58.832 ns | 3.225 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-11-29T02:20:26.215Z*
