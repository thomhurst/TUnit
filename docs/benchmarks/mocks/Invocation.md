# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-14** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 74.02 ns  | 247.328 ns | 13.557 ns | 101 B     |
| Imposter        | 32.37 ns  | 9.639 ns   | 0.528 ns  | 48 B      |
| Mockolate       | 41.21 ns  | 26.579 ns  | 1.457 ns  | 56 B      |
| Moq             | 317.97 ns | 50.304 ns  | 2.757 ns  | 396 B     |
| NSubstitute     | 225.49 ns | 19.659 ns  | 1.078 ns  | 309 B     |
| FakeItEasy      | 861.00 ns | 218.878 ns | 11.997 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 58.51 ns  | 8.248 ns  | 0.452 ns | 108 B     |
| Imposter        | 19.70 ns  | 4.132 ns  | 0.227 ns | 48 B      |
| Mockolate       | 27.78 ns  | 15.763 ns | 0.864 ns | 56 B      |
| Moq             | 318.73 ns | 49.573 ns | 2.717 ns | 392 B     |
| NSubstitute     | 234.72 ns | 18.835 ns | 1.032 ns | 320 B     |
| FakeItEasy      | 349.67 ns | 84.911 ns | 4.654 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 53.41 ns  | 7.565 ns   | 0.415 ns  | 98 B      |
| Imposter        | 18.45 ns  | 5.358 ns   | 0.294 ns  | 48 B      |
| Mockolate       | 26.22 ns  | 5.888 ns   | 0.323 ns  | 56 B      |
| Moq             | 130.95 ns | 128.090 ns | 7.021 ns  | 312 B     |
| NSubstitute     | 253.42 ns | 9.633 ns   | 0.528 ns  | 344 B     |
| FakeItEasy      | 268.45 ns | 197.850 ns | 10.845 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-14T02:24:27.783Z*
