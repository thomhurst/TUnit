# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2027-01-02** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean         | Error       | StdDev    | Allocated |
| --------------- | ------------ | ----------- | --------- | --------- |
| **TUnit.Mocks** | 385.6 ns     | 2.94 ns     | 2.75 ns   | 1216 B    |
| Imposter        | 254.8 ns     | 3.47 ns     | 3.24 ns   | 848 B     |
| Mockolate       | 241.0 ns     | 4.11 ns     | 3.85 ns   | 848 B     |
| Moq             | 121,385.3 ns | 1,003.15 ns | 889.27 ns | 13573 B   |
| NSubstitute     | 4,926.5 ns   | 45.54 ns    | 42.60 ns  | 8008 B    |
| FakeItEasy      | 4,870.4 ns   | 62.82 ns    | 58.76 ns  | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 499.1 ns     | 8.84 ns     | 8.27 ns     | 1400 B    |
| Imposter        | 290.8 ns     | 5.52 ns     | 5.67 ns     | 896 B     |
| Mockolate       | 291.2 ns     | 2.33 ns     | 2.07 ns     | 912 B     |
| Moq             | 128,891.4 ns | 2,110.94 ns | 1,871.30 ns | 13990 B   |
| NSubstitute     | 5,524.8 ns   | 68.96 ns    | 64.50 ns    | 8584 B    |
| FakeItEasy      | 6,038.3 ns   | 78.30 ns    | 73.24 ns    | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2027-01-02T02:20:32.413Z*
