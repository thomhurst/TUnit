# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-03** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 47.00 ns  | 2.956 ns   | 0.162 ns  | 101 B     |
| Imposter        | 12.14 ns  | 3.113 ns   | 0.171 ns  | 48 B      |
| Mockolate       | 21.05 ns  | 19.955 ns  | 1.094 ns  | 56 B      |
| Moq             | 154.16 ns | 35.442 ns  | 1.943 ns  | 396 B     |
| NSubstitute     | 122.06 ns | 11.821 ns  | 0.648 ns  | 309 B     |
| FakeItEasy      | 553.06 ns | 362.104 ns | 19.848 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 48.91 ns  | 13.685 ns | 0.750 ns | 108 B     |
| Imposter        | 12.42 ns  | 1.019 ns  | 0.056 ns | 48 B      |
| Mockolate       | 23.14 ns  | 12.833 ns | 0.703 ns | 56 B      |
| Moq             | 269.07 ns | 37.054 ns | 2.031 ns | 392 B     |
| NSubstitute     | 126.84 ns | 4.491 ns  | 0.246 ns | 320 B     |
| FakeItEasy      | 195.62 ns | 74.059 ns | 4.059 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 40.68 ns  | 11.322 ns | 0.621 ns | 98 B      |
| Imposter        | 11.39 ns  | 1.362 ns  | 0.075 ns | 48 B      |
| Mockolate       | 22.70 ns  | 5.696 ns  | 0.312 ns | 56 B      |
| Moq             | 77.48 ns  | 2.203 ns  | 0.121 ns | 312 B     |
| NSubstitute     | 106.72 ns | 14.171 ns | 0.777 ns | 288 B     |
| FakeItEasy      | 158.24 ns | 29.429 ns | 1.613 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-03T02:26:00.215Z*
