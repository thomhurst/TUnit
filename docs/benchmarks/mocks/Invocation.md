# Invocation Benchmark

> Calling methods on mock objects with bounded history; time and allocation are reported per call — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2027-01-02** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Calling methods on mock objects with bounded history; time and allocation are reported per call:

### 100 calls[​](#100-calls "Direct link to 100 calls")

| Library         | Mean      | Error        | StdDev    | Allocated |
| --------------- | --------- | ------------ | --------- | --------- |
| **TUnit.Mocks** | 46.24 ns  | 7.152 ns     | 0.392 ns  | 101 B     |
| Imposter        | 18.05 ns  | 18.989 ns    | 1.041 ns  | 48 B      |
| Mockolate       | 18.92 ns  | 11.110 ns    | 0.609 ns  | 56 B      |
| Moq             | 281.94 ns | 74.477 ns    | 4.082 ns  | 396 B     |
| NSubstitute     | 193.29 ns | 21.052 ns    | 1.154 ns  | 309 B     |
| FakeItEasy      | 799.93 ns | 1,622.900 ns | 88.957 ns | 981 B     |

<!-- -->

***

| Library         | Mean      | Error      | StdDev   | Allocated |
| --------------- | --------- | ---------- | -------- | --------- |
| **TUnit.Mocks** | 45.08 ns  | 14.934 ns  | 0.819 ns | 108 B     |
| Imposter        | 17.46 ns  | 12.652 ns  | 0.694 ns | 48 B      |
| Mockolate       | 18.67 ns  | 14.492 ns  | 0.794 ns | 56 B      |
| Moq             | 262.17 ns | 144.602 ns | 7.926 ns | 392 B     |
| NSubstitute     | 195.66 ns | 18.247 ns  | 1.000 ns | 320 B     |
| FakeItEasy      | 278.42 ns | 45.623 ns  | 2.501 ns | 992 B     |

<!-- -->

***

### String[​](#string "Direct link to String")

| Library         | Mean      | Error     | StdDev   | Allocated |
| --------------- | --------- | --------- | -------- | --------- |
| **TUnit.Mocks** | 41.68 ns  | 3.945 ns  | 0.216 ns | 98 B      |
| Imposter        | 15.35 ns  | 4.693 ns  | 0.257 ns | 48 B      |
| Mockolate       | 20.66 ns  | 9.762 ns  | 0.535 ns | 56 B      |
| Moq             | 102.26 ns | 36.112 ns | 1.979 ns | 312 B     |
| NSubstitute     | 184.17 ns | 22.343 ns | 1.225 ns | 288 B     |
| FakeItEasy      | 221.25 ns | 80.584 ns | 4.417 ns | 832 B     |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for calling methods on mock objects with bounded history; time and allocation are reported per call.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2027-01-02T02:20:32.413Z*
