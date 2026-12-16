# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-16** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock verification workflows, including creation, setup and invocation where applicable:

| Library         | Mean          | Error      | StdDev     | Allocated |
| --------------- | ------------- | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 433.80 ns     | 5.622 ns   | 5.259 ns   | 1512 B    |
| Imposter        | 270.75 ns     | 4.360 ns   | 4.078 ns   | 1096 B    |
| Mockolate       | 204.65 ns     | 3.869 ns   | 3.619 ns   | 728 B     |
| Moq             | 206,147.66 ns | 894.636 ns | 836.843 ns | 24316 B   |
| NSubstitute     | 6,932.76 ns   | 31.365 ns  | 29.338 ns  | 10024 B   |
| FakeItEasy      | 7,198.37 ns   | 65.905 ns  | 61.648 ns  | 10506 B   |

<!-- -->

***

### Never[​](#never "Direct link to Never")

| Library         | Mean         | Error      | StdDev     | Allocated |
| --------------- | ------------ | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 53.21 ns     | 1.046 ns   | 1.162 ns   | 360 B     |
| Imposter        | 131.17 ns    | 2.103 ns   | 1.864 ns   | 616 B     |
| Mockolate       | 69.83 ns     | 0.839 ns   | 0.744 ns   | 384 B     |
| Moq             | 54,558.15 ns | 590.148 ns | 552.025 ns | 6917 B    |
| NSubstitute     | 3,779.01 ns  | 74.900 ns  | 70.061 ns  | 7056 B    |
| FakeItEasy      | 3,520.18 ns  | 49.689 ns  | 46.479 ns  | 5105 B    |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean          | Error        | StdDev       | Allocated |
| --------------- | ------------- | ------------ | ------------ | --------- |
| **TUnit.Mocks** | 815.03 ns     | 9.778 ns     | 9.146 ns     | 2528 B    |
| Imposter        | 563.51 ns     | 6.906 ns     | 5.767 ns     | 2288 B    |
| Mockolate       | 464.94 ns     | 2.606 ns     | 2.438 ns     | 1376 B    |
| Moq             | 303,187.00 ns | 1,757.408 ns | 1,557.897 ns | 35225 B   |
| NSubstitute     | 13,116.03 ns  | 86.600 ns    | 81.005 ns    | 16745 B   |
| FakeItEasy      | 12,839.07 ns  | 144.559 ns   | 135.221 ns   | 18703 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-16T02:20:13.572Z*
