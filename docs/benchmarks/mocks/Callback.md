# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-24** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 292.3 ns    | 5.62 ns   | 4.70 ns   | 1216 B    |
| Imposter        | 236.3 ns    | 4.68 ns   | 9.35 ns   | 848 B     |
| Mockolate       | 214.3 ns    | 8.95 ns   | 26.39 ns  | 848 B     |
| Moq             | 34,593.7 ns | 394.07 ns | 368.61 ns | 13564 B   |
| NSubstitute     | 3,588.2 ns  | 18.46 ns  | 15.42 ns  | 8008 B    |
| FakeItEasy      | 3,460.9 ns  | 39.31 ns  | 36.77 ns  | 7542 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 449.5 ns    | 1.73 ns   | 1.45 ns   | 1400 B    |
| Imposter        | 274.0 ns    | 1.12 ns   | 1.05 ns   | 896 B     |
| Mockolate       | 243.5 ns    | 2.28 ns   | 2.13 ns   | 912 B     |
| Moq             | 38,905.7 ns | 354.23 ns | 331.35 ns | 13980 B   |
| NSubstitute     | 4,138.7 ns  | 16.08 ns  | 15.04 ns  | 8584 B    |
| FakeItEasy      | 4,361.3 ns  | 36.50 ns  | 34.14 ns  | 9638 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-24T02:20:00.069Z*
