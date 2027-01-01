# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2027-01-01** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 43.78 ns  | 5.042 ns   | 0.276 ns  | 101 B     |
| Imposter        | 17.56 ns  | 12.594 ns  | 0.690 ns  | 48 B      |
| Mockolate       | 17.58 ns  | 2.941 ns   | 0.161 ns  | 56 B      |
| Moq             | 248.48 ns | 46.699 ns  | 2.560 ns  | 396 B     |
| NSubstitute     | 200.83 ns | 425.570 ns | 23.327 ns | 309 B     |
| FakeItEasy      | 725.41 ns | 41.436 ns  | 2.271 ns  | 981 B     |

<!-- -->

***

| Library         | Mean      | Error      | StdDev   | Allocated |
| --------------- | --------- | ---------- | -------- | --------- |
| **TUnit.Mocks** | 44.60 ns  | 9.233 ns   | 0.506 ns | 108 B     |
| Imposter        | 18.27 ns  | 40.035 ns  | 2.194 ns | 48 B      |
| Mockolate       | 18.37 ns  | 12.067 ns  | 0.661 ns | 56 B      |
| Moq             | 261.80 ns | 128.362 ns | 7.036 ns | 392 B     |
| NSubstitute     | 340.43 ns | 34.634 ns  | 1.898 ns | 376 B     |
| FakeItEasy      | 267.07 ns | 24.864 ns  | 1.363 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 39.41 ns  | 15.018 ns | 0.823 ns | 98 B      |
| Imposter        | 14.74 ns  | 4.387 ns  | 0.240 ns | 48 B      |
| Mockolate       | 19.71 ns  | 0.822 ns  | 0.045 ns | 56 B      |
| Moq             | 100.23 ns | 10.879 ns | 0.596 ns | 312 B     |
| NSubstitute     | 182.06 ns | 18.882 ns | 1.035 ns | 344 B     |
| FakeItEasy      | 214.54 ns | 24.638 ns | 1.350 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2027-01-01T02:20:00.380Z*
