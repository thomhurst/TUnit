# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-11-30** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error      | StdDev   | Allocated |
| --------------- | --------- | ---------- | -------- | --------- |
| **TUnit.Mocks** | 51.66 ns  | 7.748 ns   | 0.425 ns | 101 B     |
| Imposter        | 13.18 ns  | 4.743 ns   | 0.260 ns | 48 B      |
| Mockolate       | 20.66 ns  | 7.935 ns   | 0.435 ns | 56 B      |
| Moq             | 169.31 ns | 30.665 ns  | 1.681 ns | 396 B     |
| NSubstitute     | 154.51 ns | 54.821 ns  | 3.005 ns | 365 B     |
| FakeItEasy      | 597.48 ns | 176.866 ns | 9.695 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 50.12 ns  | 15.446 ns | 0.847 ns | 108 B     |
| Imposter        | 13.25 ns  | 1.805 ns  | 0.099 ns | 48 B      |
| Mockolate       | 14.86 ns  | 5.916 ns  | 0.324 ns | 56 B      |
| Moq             | 155.95 ns | 87.011 ns | 4.769 ns | 392 B     |
| NSubstitute     | 204.26 ns | 37.940 ns | 2.080 ns | 320 B     |
| FakeItEasy      | 193.57 ns | 55.836 ns | 3.061 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error      | StdDev    | Allocated |
| --------------- | --------- | ---------- | --------- | --------- |
| **TUnit.Mocks** | 42.37 ns  | 13.862 ns  | 0.760 ns  | 98 B      |
| Imposter        | 15.87 ns  | 60.228 ns  | 3.301 ns  | 48 B      |
| Mockolate       | 24.41 ns  | 7.772 ns   | 0.426 ns  | 56 B      |
| Moq             | 80.52 ns  | 12.371 ns  | 0.678 ns  | 312 B     |
| NSubstitute     | 116.57 ns | 105.221 ns | 5.768 ns  | 288 B     |
| FakeItEasy      | 169.34 ns | 183.412 ns | 10.053 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-11-30T02:22:51.412Z*
