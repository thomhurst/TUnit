# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-15** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 57.38 ns  | 8.972 ns  | 0.492 ns | 101 B     |
| Imposter        | 15.02 ns  | 7.363 ns  | 0.404 ns | 48 B      |
| Mockolate       | 18.05 ns  | 10.874 ns | 0.596 ns | 56 B      |
| Moq             | 201.17 ns | 28.532 ns | 1.564 ns | 396 B     |
| NSubstitute     | 151.73 ns | 34.041 ns | 1.866 ns | 309 B     |
| FakeItEasy      | 264.07 ns | 51.022 ns | 2.797 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 57.82 ns  | 15.701 ns | 0.861 ns | 108 B     |
| Imposter        | 15.49 ns  | 12.915 ns | 0.708 ns | 48 B      |
| Mockolate       | 20.21 ns  | 47.884 ns | 2.625 ns | 56 B      |
| Moq             | 209.13 ns | 6.180 ns  | 0.339 ns | 392 B     |
| NSubstitute     | 156.69 ns | 43.980 ns | 2.411 ns | 320 B     |
| FakeItEasy      | 251.72 ns | 72.938 ns | 3.998 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error      | StdDev   | Allocated |
| --------------- | --------- | ---------- | -------- | --------- |
| **TUnit.Mocks** | 49.33 ns  | 18.571 ns  | 1.018 ns | 98 B      |
| Imposter        | 14.75 ns  | 14.670 ns  | 0.804 ns | 48 B      |
| Mockolate       | 27.28 ns  | 14.925 ns  | 0.818 ns | 56 B      |
| Moq             | 101.95 ns | 99.258 ns  | 5.441 ns | 312 B     |
| NSubstitute     | 136.00 ns | 55.791 ns  | 3.058 ns | 288 B     |
| FakeItEasy      | 214.03 ns | 123.184 ns | 6.752 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-15T02:25:29.588Z*
