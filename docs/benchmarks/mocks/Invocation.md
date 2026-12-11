# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-11** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error        | StdDev    | Allocated |
| --------------- | --------- | ------------ | --------- | --------- |
| **TUnit.Mocks** | 61.66 ns  | 12.467 ns    | 0.683 ns  | 101 B     |
| Imposter        | 20.90 ns  | 22.629 ns    | 1.240 ns  | 48 B      |
| Mockolate       | 37.35 ns  | 216.778 ns   | 11.882 ns | 56 B      |
| Moq             | 333.26 ns | 345.073 ns   | 18.915 ns | 396 B     |
| NSubstitute     | 231.64 ns | 17.485 ns    | 0.958 ns  | 309 B     |
| FakeItEasy      | 968.51 ns | 1,817.934 ns | 99.647 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 90.21 ns  | 25.781 ns  | 1.413 ns  | 108 B     |
| Imposter        | 29.63 ns  | 156.113 ns | 8.557 ns  | 48 B      |
| Mockolate       | 25.72 ns  | 9.944 ns   | 0.545 ns  | 56 B      |
| Moq             | 356.19 ns | 684.228 ns | 37.505 ns | 392 B     |
| NSubstitute     | 264.52 ns | 7.157 ns   | 0.392 ns  | 320 B     |
| FakeItEasy      | 374.37 ns | 165.307 ns | 9.061 ns  | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 52.85 ns  | 16.885 ns | 0.926 ns | 98 B      |
| Imposter        | 18.39 ns  | 3.518 ns  | 0.193 ns | 48 B      |
| Mockolate       | 26.51 ns  | 32.537 ns | 1.783 ns | 56 B      |
| Moq             | 139.37 ns | 21.447 ns | 1.176 ns | 312 B     |
| NSubstitute     | 211.74 ns | 51.521 ns | 2.824 ns | 288 B     |
| FakeItEasy      | 282.42 ns | 67.175 ns | 3.682 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-11T02:22:39.513Z*
