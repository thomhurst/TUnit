# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-23** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 42.47 ns  | 6.818 ns   | 0.374 ns  | 101 B     |
| Imposter        | 16.57 ns  | 1.127 ns   | 0.062 ns  | 48 B      |
| Mockolate       | 30.43 ns  | 12.987 ns  | 0.712 ns  | 56 B      |
| Moq             | 270.58 ns | 255.465 ns | 14.003 ns | 396 B     |
| NSubstitute     | 182.53 ns | 11.074 ns  | 0.607 ns  | 309 B     |
| FakeItEasy      | 669.85 ns | 184.034 ns | 10.088 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 43.22 ns  | 1.180 ns  | 0.065 ns | 108 B     |
| Imposter        | 25.04 ns  | 11.852 ns | 0.650 ns | 48 B      |
| Mockolate       | 18.63 ns  | 11.655 ns | 0.639 ns | 56 B      |
| Moq             | 261.30 ns | 17.704 ns | 0.970 ns | 392 B     |
| NSubstitute     | 206.57 ns | 23.667 ns | 1.297 ns | 376 B     |
| FakeItEasy      | 258.70 ns | 36.739 ns | 2.014 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 38.16 ns  | 7.400 ns  | 0.406 ns | 98 B      |
| Imposter        | 16.38 ns  | 45.716 ns | 2.506 ns | 48 B      |
| Mockolate       | 20.52 ns  | 9.792 ns  | 0.537 ns | 56 B      |
| Moq             | 99.82 ns  | 10.575 ns | 0.580 ns | 312 B     |
| NSubstitute     | 160.20 ns | 31.198 ns | 1.710 ns | 288 B     |
| FakeItEasy      | 206.41 ns | 27.706 ns | 1.519 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-23T02:21:15.608Z*
