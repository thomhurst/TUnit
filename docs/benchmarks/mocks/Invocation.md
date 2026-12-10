# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-10** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 59.64 ns  | 20.086 ns | 1.101 ns | 101 B     |
| Imposter        | 12.64 ns  | 1.149 ns  | 0.063 ns | 48 B      |
| Mockolate       | 21.46 ns  | 3.557 ns  | 0.195 ns | 56 B      |
| Moq             | 171.78 ns | 55.399 ns | 3.037 ns | 396 B     |
| NSubstitute     | 133.97 ns | 50.121 ns | 2.747 ns | 309 B     |
| FakeItEasy      | 655.69 ns | 72.138 ns | 3.954 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 50.42 ns  | 3.879 ns   | 0.213 ns  | 108 B     |
| Imposter        | 14.79 ns  | 17.321 ns  | 0.949 ns  | 48 B      |
| Mockolate       | 16.02 ns  | 14.933 ns  | 0.819 ns  | 56 B      |
| Moq             | 172.71 ns | 68.698 ns  | 3.766 ns  | 392 B     |
| NSubstitute     | 163.36 ns | 43.505 ns  | 2.385 ns  | 376 B     |
| FakeItEasy      | 216.90 ns | 189.241 ns | 10.373 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 45.05 ns  | 21.034 ns | 1.153 ns | 98 B      |
| Imposter        | 12.88 ns  | 13.357 ns | 0.732 ns | 48 B      |
| Mockolate       | 17.22 ns  | 28.357 ns | 1.554 ns | 56 B      |
| Moq             | 82.62 ns  | 16.181 ns | 0.887 ns | 312 B     |
| NSubstitute     | 193.03 ns | 72.080 ns | 3.951 ns | 288 B     |
| FakeItEasy      | 269.64 ns | 63.076 ns | 3.457 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-10T02:24:46.224Z*
