# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-28** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 58.08 ns  | 11.475 ns  | 0.629 ns  | 101 B     |
| Imposter        | 19.91 ns  | 8.232 ns   | 0.451 ns  | 48 B      |
| Mockolate       | 43.73 ns  | 8.682 ns   | 0.476 ns  | 56 B      |
| Moq             | 352.61 ns | 100.036 ns | 5.483 ns  | 396 B     |
| NSubstitute     | 427.92 ns | 47.717 ns  | 2.616 ns  | 309 B     |
| FakeItEasy      | 897.85 ns | 193.010 ns | 10.580 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 76.85 ns  | 249.266 ns | 13.663 ns | 108 B     |
| Imposter        | 37.07 ns  | 38.405 ns  | 2.105 ns  | 48 B      |
| Mockolate       | 25.09 ns  | 51.498 ns  | 2.823 ns  | 56 B      |
| Moq             | 402.42 ns | 23.244 ns  | 1.274 ns  | 392 B     |
| NSubstitute     | 243.30 ns | 66.661 ns  | 3.654 ns  | 320 B     |
| FakeItEasy      | 346.89 ns | 49.477 ns  | 2.712 ns  | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 53.39 ns  | 6.871 ns  | 0.377 ns | 98 B      |
| Imposter        | 19.65 ns  | 2.076 ns  | 0.114 ns | 48 B      |
| Mockolate       | 26.92 ns  | 21.299 ns | 1.167 ns | 56 B      |
| Moq             | 135.76 ns | 39.213 ns | 2.149 ns | 312 B     |
| NSubstitute     | 210.52 ns | 22.656 ns | 1.242 ns | 288 B     |
| FakeItEasy      | 496.05 ns | 15.584 ns | 0.854 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-28T02:21:14.960Z*
