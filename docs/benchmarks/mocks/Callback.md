# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-31** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 369.5 ns     | 2.90 ns   | 2.71 ns   | 1216 B    |
| Imposter        | 252.3 ns     | 3.07 ns   | 2.56 ns   | 848 B     |
| Mockolate       | 229.6 ns     | 3.20 ns   | 3.00 ns   | 848 B     |
| Moq             | 118,924.4 ns | 566.15 ns | 529.57 ns | 13573 B   |
| NSubstitute     | 4,723.1 ns   | 72.27 ns  | 67.61 ns  | 8008 B    |
| FakeItEasy      | 4,732.4 ns   | 64.62 ns  | 60.44 ns  | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 521.8 ns     | 6.21 ns     | 5.81 ns     | 1400 B    |
| Imposter        | 270.8 ns     | 2.63 ns     | 2.33 ns     | 896 B     |
| Mockolate       | 278.6 ns     | 4.31 ns     | 3.82 ns     | 912 B     |
| Moq             | 126,380.5 ns | 1,283.37 ns | 1,200.46 ns | 13990 B   |
| NSubstitute     | 5,496.4 ns   | 45.61 ns    | 42.67 ns    | 8584 B    |
| FakeItEasy      | 6,031.1 ns   | 80.55 ns    | 71.41 ns    | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-31T02:20:01.515Z*
