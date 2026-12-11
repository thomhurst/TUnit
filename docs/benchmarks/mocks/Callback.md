# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-11** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 285.8 ns    | 1.51 ns   | 1.34 ns   | 1216 B    |
| Imposter        | 203.3 ns    | 1.53 ns   | 1.43 ns   | 848 B     |
| Mockolate       | 186.6 ns    | 2.92 ns   | 2.73 ns   | 848 B     |
| Moq             | 54,352.8 ns | 300.37 ns | 250.83 ns | 13577 B   |
| NSubstitute     | 3,533.1 ns  | 42.92 ns  | 38.05 ns  | 8008 B    |
| FakeItEasy      | 3,631.4 ns  | 34.73 ns  | 32.49 ns  | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 414.3 ns    | 6.21 ns   | 5.81 ns   | 1400 B    |
| Imposter        | 234.7 ns    | 2.16 ns   | 1.92 ns   | 896 B     |
| Mockolate       | 217.2 ns    | 1.56 ns   | 1.46 ns   | 912 B     |
| Moq             | 60,779.1 ns | 444.80 ns | 371.43 ns | 13989 B   |
| NSubstitute     | 3,962.0 ns  | 17.23 ns  | 15.28 ns  | 8584 B    |
| FakeItEasy      | 4,495.5 ns  | 71.24 ns  | 66.64 ns  | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-11T02:22:39.513Z*
