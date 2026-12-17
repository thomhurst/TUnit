# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-17** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 56.43 ns  | 3.307 ns   | 0.181 ns  | 101 B     |
| Imposter        | 15.50 ns  | 15.446 ns  | 0.847 ns  | 48 B      |
| Mockolate       | 17.75 ns  | 10.633 ns  | 0.583 ns  | 56 B      |
| Moq             | 198.61 ns | 23.067 ns  | 1.264 ns  | 396 B     |
| NSubstitute     | 234.02 ns | 19.456 ns  | 1.066 ns  | 309 B     |
| FakeItEasy      | 305.33 ns | 999.425 ns | 54.782 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 56.50 ns  | 12.349 ns | 0.677 ns | 108 B     |
| Imposter        | 14.94 ns  | 1.411 ns  | 0.077 ns | 48 B      |
| Mockolate       | 17.56 ns  | 11.628 ns | 0.637 ns | 56 B      |
| Moq             | 194.35 ns | 16.119 ns | 0.884 ns | 392 B     |
| NSubstitute     | 269.44 ns | 95.963 ns | 5.260 ns | 376 B     |
| FakeItEasy      | 244.26 ns | 61.561 ns | 3.374 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 48.49 ns  | 13.033 ns | 0.714 ns | 98 B      |
| Imposter        | 20.40 ns  | 17.893 ns | 0.981 ns | 48 B      |
| Mockolate       | 18.35 ns  | 14.758 ns | 0.809 ns | 56 B      |
| Moq             | 100.34 ns | 14.065 ns | 0.771 ns | 312 B     |
| NSubstitute     | 147.05 ns | 48.944 ns | 2.683 ns | 344 B     |
| FakeItEasy      | 203.73 ns | 14.655 ns | 0.803 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-17T02:19:17.479Z*
