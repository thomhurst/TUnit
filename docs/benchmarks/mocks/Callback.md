# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2027-01-01** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 256.3 ns    | 5.11 ns   | 7.95 ns   | 1216 B    |
| Imposter        | 195.3 ns    | 3.76 ns   | 3.52 ns   | 848 B     |
| Mockolate       | 168.8 ns    | 3.26 ns   | 4.00 ns   | 848 B     |
| Moq             | 30,982.3 ns | 613.98 ns | 730.89 ns | 13624 B   |
| NSubstitute     | 3,101.8 ns  | 61.32 ns  | 70.61 ns  | 8008 B    |
| FakeItEasy      | 3,272.0 ns  | 26.10 ns  | 24.41 ns  | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 371.4 ns    | 6.71 ns   | 5.95 ns   | 1400 B    |
| Imposter        | 227.1 ns    | 4.32 ns   | 4.44 ns   | 896 B     |
| Mockolate       | 202.1 ns    | 3.59 ns   | 3.36 ns   | 912 B     |
| Moq             | 33,672.5 ns | 600.50 ns | 561.71 ns | 13992 B   |
| NSubstitute     | 3,229.1 ns  | 31.04 ns  | 27.52 ns  | 8584 B    |
| FakeItEasy      | 3,888.2 ns  | 77.44 ns  | 82.86 ns  | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2027-01-01T02:20:00.380Z*
