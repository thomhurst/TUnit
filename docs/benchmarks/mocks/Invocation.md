# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-22** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error       | StdDev    | Allocated |
| --------------- | --------- | ----------- | --------- | --------- |
| **TUnit.Mocks** | 79.55 ns  | 24.04 ns    | 1.318 ns  | 101 B     |
| Imposter        | 20.45 ns  | 18.87 ns    | 1.034 ns  | 48 B      |
| Mockolate       | 21.97 ns  | 14.05 ns    | 0.770 ns  | 56 B      |
| Moq             | 255.46 ns | 23.20 ns    | 1.272 ns  | 396 B     |
| NSubstitute     | 274.19 ns | 1,351.98 ns | 74.107 ns | 309 B     |
| FakeItEasy      | 313.05 ns | 50.10 ns    | 2.746 ns  | 981 B     |

<!-- -->

***

| Library         | Mean      | Error    | StdDev   | Allocated |
| --------------- | --------- | -------- | -------- | --------- |
| **TUnit.Mocks** | 80.80 ns  | 24.41 ns | 1.338 ns | 108 B     |
| Imposter        | 20.83 ns  | 19.13 ns | 1.048 ns | 48 B      |
| Mockolate       | 36.22 ns  | 21.75 ns | 1.192 ns | 56 B      |
| Moq             | 258.49 ns | 14.81 ns | 0.812 ns | 392 B     |
| NSubstitute     | 201.56 ns | 27.66 ns | 1.516 ns | 320 B     |
| FakeItEasy      | 320.36 ns | 50.13 ns | 2.748 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error    | StdDev   | Allocated |
| --------------- | --------- | -------- | -------- | --------- |
| **TUnit.Mocks** | 66.80 ns  | 18.84 ns | 1.033 ns | 98 B      |
| Imposter        | 19.86 ns  | 18.88 ns | 1.035 ns | 48 B      |
| Mockolate       | 23.94 ns  | 10.71 ns | 0.587 ns | 56 B      |
| Moq             | 175.74 ns | 35.80 ns | 1.962 ns | 312 B     |
| NSubstitute     | 174.27 ns | 31.39 ns | 1.721 ns | 288 B     |
| FakeItEasy      | 265.31 ns | 55.54 ns | 3.044 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-22T02:21:23.867Z*
